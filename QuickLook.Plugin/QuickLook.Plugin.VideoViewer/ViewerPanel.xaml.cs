// Copyright © 2017-2026 QL-Win Contributors
//
// This file is part of QuickLook program.
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

using Microsoft.Win32;
using QuickLook.Common.Annotations;
using QuickLook.Common.Helpers;
using QuickLook.Common.Plugin;
using QuickLook.MediaInfo;
using QuickLook.MediaInfo.Core;
using QuickLook.Plugin.VideoViewer.AudioTrack;
using QuickLook.Plugin.VideoViewer.LyricTrack;
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UtfUnknown;
using WPFMediaKit.DirectShow.Controls;
using WPFMediaKit.DirectShow.MediaPlayers;

namespace QuickLook.Plugin.VideoViewer;

public partial class ViewerPanel : UserControl, IDisposable, INotifyPropertyChanged
{
    private readonly ContextObject _context;

    /// <summary>Exposes the shared context so XAML can bind to it (e.g. IsFullScreen).</summary>
    public ContextObject Context => _context;

    private BitmapSource _coverArt;
    private DispatcherTimer _lyricTimer;
    private LrcLine[] _lyricLines;
    private MidiPlayer _midiPlayer;

    private bool _hasVideo;
    private bool _isPlaying;
    private bool _shouldLoop;
    private bool _useHardwareAcceleration;

    public ViewerPanel(ContextObject context)
    {
        // Assign the context BEFORE InitializeComponent so XAML bindings that walk through the
        // Context property (e.g. the volume pill's Margin bound to Context.IsFullScreen) resolve
        // against a non-null source. If assigned afterwards, the binding sticks on a null Context
        // and never picks up fullscreen changes.
        _context = context;

        InitializeComponent();

        // The control bar sits on its own dark pill, so the full-width frosted-glass
        // backdrop (GlassLayer) is not inserted: it rendered as a blurred rectangular
        // box of the video behind the playbar. See LoadAndInsertGlassLayer().

        // apply global theme
        Resources.MergedDictionaries[0].MergedDictionaries.Clear();

        mediaElement.MediaUriPlayer.LAVFilterDirectory =
            IntPtr.Size == 8 ? @"LAVFilters-x64\" : @"LAVFilters-x86\";

        //ShowViedoControlContainer(null, null);
        viewerPanel.PreviewMouseMove += ShowViedoControlContainer;

        mediaElement.MediaUriPlayer.PlayerStateChanged += PlayerStateChanged;
        mediaElement.MediaOpened += MediaOpened;
        mediaElement.MediaEnded += MediaEnded;
        mediaElement.MediaFailed += MediaFailed;

        // Loop always starts OFF for each preview (no longer restored from the saved setting).
        ShouldLoop = false;
        UseHardwareAcceleration = SettingHelper.Get("UseHardwareAcceleration", false, "QuickLook.Plugin.VideoViewer");

        // Apply persisted HW/SW mode to the underlying player if supported.
        HardwareAccelerationModeChanged(UseHardwareAcceleration);

        // Tooltips removed: they rendered as empty boxes (missing glyphs for the localized
        // strings) and add nothing over the self-explanatory icons.

        buttonPlayPause.Click += TogglePlayPause;
        buttonLoop.Click += ToggleShouldLoop;
        buttonSkipBack.Click += (_, _) => SkipBy(-SkipSeconds);
        buttonSkipForward.Click += (_, _) => SkipBy(SkipSeconds);
        // Right-side time toggles between total duration and remaining ("t-minus").
        buttonTotalTime.Click += (_, _) => buttonTotalTime.Tag = (string)buttonTotalTime.Tag == "Length" ? "Remaining" : "Length";
        buttonMute.Click += (_, _) => ToggleMute();

        // Unified click-and-hold scrubbing for both pill sliders (progress + volume).
        // These templates make the whole bar clickable but disable WPF's own thumb drag,
        // so we drive Value from the cursor ourselves. handledEventsToo guarantees our
        // handler runs even if the Slider's class handler marked the press handled, and
        // mouse capture keeps the drag alive when the cursor leaves the bar.
        foreach (var scrubber in new[] { sliderProgress, sliderVolume })
        {
            scrubber.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(Scrubber_MouseLeftButtonDown), handledEventsToo: true);
            scrubber.AddHandler(PreviewMouseMoveEvent, new MouseEventHandler(Scrubber_MouseMove), handledEventsToo: true);
            scrubber.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler(Scrubber_MouseLeftButtonUp), handledEventsToo: true);
            scrubber.AddHandler(LostMouseCaptureEvent, new MouseEventHandler(Scrubber_LostMouseCapture), handledEventsToo: true);
        }

        PreviewMouseWheel += (_, e) => ChangeVolume(e.Delta / 120d * 0.04d);
    }

    // --- Click-and-hold scrubbing (progress + volume) ---------------------------------
    // Both pill sliders hide the thumb and make the Track non-hit-testable, so WPF's own
    // thumb drag and move-to-point never run — the whole bar is just a clickable surface.
    // We drive Value ourselves: a press jumps to the cursor and begins a capture, holding
    // scrubs live as the cursor moves (even off the bar), and release commits. The slider's
    // two-way Value binding carries the result on — progress -> MediaPosition (seek),
    // volume -> LinearVolume. Works whether the media is paused or playing.
    private Slider _activeScrubSlider;
    private bool _resumeAfterScrub;

    // Where the left button went down on the video surface, for deferred window dragging.
    private Point? _panelDragStart;

    // One frame, in ticks, derived from the stream's frame rate (for , / . frame stepping).
    private long _frameTicks;

    private void Scrubber_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var slider = (Slider)sender;

        // Seeking is smoothest against a paused frame; remember the play state so release
        // can resume it. The volume bar has no such state.
        if (slider == sliderProgress)
        {
            _resumeAfterScrub = mediaElement?.IsPlaying ?? false;
            mediaElement?.Pause();
        }

        _activeScrubSlider = slider;
        slider.CaptureMouse();
        SetSliderValueFromMouse(slider, e.GetPosition(slider));
        e.Handled = true;
    }

    private void Scrubber_MouseMove(object sender, MouseEventArgs e)
    {
        var slider = (Slider)sender;
        if (!ReferenceEquals(_activeScrubSlider, slider) || e.LeftButton != MouseButtonState.Pressed)
            return;

        SetSliderValueFromMouse(slider, e.GetPosition(slider));
    }

    private void Scrubber_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var slider = (Slider)sender;
        if (!ReferenceEquals(_activeScrubSlider, slider))
            return;

        SetSliderValueFromMouse(slider, e.GetPosition(slider));
        slider.ReleaseMouseCapture();
        _activeScrubSlider = null;

        if (slider == sliderProgress && _resumeAfterScrub)
            mediaElement?.Play();

        e.Handled = true;
    }

    // If capture is lost mid-drag (another control grabs it, the window deactivates), end the
    // scrub cleanly so we never get stuck mid-gesture with the media left paused.
    private void Scrubber_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (!ReferenceEquals(_activeScrubSlider, sender))
            return;

        var wasProgress = ReferenceEquals(sender, sliderProgress);
        _activeScrubSlider = null;

        if (wasProgress && _resumeAfterScrub)
            mediaElement?.Play();
    }

    // Map the cursor's X linearly across the slider's full width (the fill is linear and the
    // thumb is 1px wide, so there is no inset offset) and write it straight to Value.
    private static void SetSliderValueFromMouse(Slider slider, Point p)
    {
        var w = slider.ActualWidth;
        if (w <= 0d)
            return;

        var ratio = Math.Max(0d, Math.Min(1d, p.X / w));
        slider.Value = slider.Minimum + ratio * (slider.Maximum - slider.Minimum);
    }

    private partial void LoadAndInsertGlassLayer();

    public bool HasVideo
    {
        get => _hasVideo;
        private set
        {
            if (value == _hasVideo) return;
            _hasVideo = value;
            OnPropertyChanged();
        }
    }

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (value == _isPlaying) return;
            _isPlaying = value;
            OnPropertyChanged();
        }
    }

    public bool ShouldLoop
    {
        get => _shouldLoop;
        private set
        {
            if (value == _shouldLoop) return;
            _shouldLoop = value;
            OnPropertyChanged();
        }
    }

    public bool UseHardwareAcceleration
    {
        get => _useHardwareAcceleration;
        private set
        {
            if (value == _useHardwareAcceleration) return;
            _useHardwareAcceleration = value;
            OnPropertyChanged();
        }
    }

    public BitmapSource CoverArt
    {
        get => _coverArt;
        private set
        {
            if (ReferenceEquals(value, _coverArt)) return;
            if (value == null) return;
            _coverArt = value;
            OnPropertyChanged();
        }
    }

    public void Dispose()
    {
        // old plugin use an int-typed "Volume" config key ranged from 0 to 100. Let's use a new one here.
        SettingHelper.Set("VolumeDouble", LinearVolume, "QuickLook.Plugin.VideoViewer");
        // Loop is intentionally not persisted — it always defaults to off on the next preview.
        SettingHelper.Set("UseHardwareAcceleration", UseHardwareAcceleration, "QuickLook.Plugin.VideoViewer");

        try
        {
            mediaElement?.Close();

            Task.Run(() =>
            {
                mediaElement?.MediaUriPlayer.Dispose();
                mediaElement = null;
            });
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }

        _lyricTimer?.Stop();
        _lyricTimer = null;
        _lyricLines = null;
        _midiPlayer?.Dispose();
        _midiPlayer = null;
    }

    private void Panel_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Let a double-click bubble up to the window (which toggles maximize); starting a
        // DragMove here on the first click would swallow it.
        if (e.ClickCount >= 2)
        {
            _panelDragStart = null;
            return;
        }

        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        var wnd = Window.GetWindow(this);
        // Do not allow dragging when window is borderless (e.g. fullscreen)
        if (wnd?.WindowStyle == WindowStyle.None)
            return;

        // Defer the actual DragMove until the pointer moves past the system drag threshold,
        // so a plain click or double-click is never captured by the drag's modal loop.
        _panelDragStart = e.GetPosition(this);
    }

    private void Panel_MouseMove(object sender, MouseEventArgs e)
    {
        if (_panelDragStart == null || e.LeftButton != MouseButtonState.Pressed)
        {
            _panelDragStart = null;
            return;
        }

        var delta = _panelDragStart.Value - e.GetPosition(this);
        if (Math.Abs(delta.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(delta.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        _panelDragStart = null;

        var wnd = Window.GetWindow(this);
        if (wnd != null && wnd.WindowState == WindowState.Normal && wnd.WindowStyle != WindowStyle.None)
        {
            try { wnd.DragMove(); }
            catch { /* DragMove throws if the button was already released */ }
        }
    }

    private void Panel_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _panelDragStart = null;
    }

    public event PropertyChangedEventHandler PropertyChanged;

    private void MediaOpened(object o, RoutedEventArgs args)
    {
        if (mediaElement == null)
            return;

        HasVideo = mediaElement.HasVideo;

        _context.IsBusy = false;
    }

    private void MediaFailed(object sender, MediaFailedEventArgs e)
    {
        ((MediaUriElement)sender).Dispatcher.BeginInvoke(new Action(() =>
        {
            _context.ViewerContent = new TextBlock()
            {
                Text = e.Exception.ToString(),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center,
            };
            _context.IsBusy = false;
        }));
    }

    private void MediaEnded(object sender, RoutedEventArgs e)
    {
        if (mediaElement == null)
            return;

        mediaElement.MediaPosition = 0L;
        if (ShouldLoop)
        {
            IsPlaying = true;

            mediaElement.Play();
        }
        else
        {
            IsPlaying = false;

            mediaElement.Pause();
        }
    }

    private void ShowViedoControlContainer(object sender, MouseEventArgs e)
    {
        var show = (Storyboard)videoControlContainer.FindResource("ShowControlStoryboard");
        if (videoControlContainer.Opacity == 0d || videoControlContainer.Opacity == 1d)
            show.Begin();
    }

    private void AutoHideViedoControlContainer(object sender, EventArgs e)
    {
        if (!HasVideo)
            return;

        if (videoControlContainer.IsMouseOver)
            return;

        var hide = (Storyboard)videoControlContainer.FindResource("HideControlStoryboard");

        hide.Begin();
    }

    private void PlayerStateChanged(PlayerState oldState, PlayerState newState)
    {
        switch (newState)
        {
            case PlayerState.Playing:
                IsPlaying = true;
                break;

            case PlayerState.Paused:
            case PlayerState.Stopped:
            case PlayerState.Closed:
                IsPlaying = false;
                break;
        }
    }

    private void UpdateMeta(string path, MediaInfoNative info)
    {
        if (HasVideo)
            return;

        try
        {
            if (info == null)
                throw new NullReferenceException();

            var title = info.Get(StreamKind.General, 0, "Title");
            var artist = info.Get(StreamKind.General, 0, "Performer");
            var album = info.Get(StreamKind.General, 0, "Album");

            metaTitle.Text = !string.IsNullOrWhiteSpace(title) ? title : Path.GetFileName(path);
            metaArtists.Text = artist;
            metaAlbum.Text = album;

            // Extract cover art
            var coverData = info.Get(StreamKind.General, 0, "Cover_Data");
            var coverBytes = CoverDataExtractor.Extract(coverData);
            CoverArt = CoverDataExtractor.Extract(coverBytes);
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
            metaTitle.Text = Path.GetFileName(path);
            metaArtists.Text = metaAlbum.Text = string.Empty;
        }

        metaArtists.Visibility = string.IsNullOrEmpty(metaArtists.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;
        metaAlbum.Visibility = string.IsNullOrEmpty(metaAlbum.Text)
            ? Visibility.Collapsed
            : Visibility.Visible;

        var lyricPath = Path.ChangeExtension(path, ".lrc");

        // Stop previous timer if any.
        _lyricTimer?.Stop();
        _lyricTimer = null;
        _lyricLines = null;

        if (File.Exists(lyricPath))
        {
            var buffer = File.ReadAllBytes(lyricPath);
            var encoding = CharsetDetector.DetectFromBytes(buffer).Detected?.Encoding ?? Encoding.Default;

            _lyricLines = [.. LrcHelper.ParseText(encoding.GetString(buffer))];
        }
        else
        {
            // Use embedded lyrics from MediaInfo if present.
            // Common tag: General/Lyrics (may contain LRC formatted content).
            var embeddedLyrics = info?.Get(StreamKind.General, 0, "Lyrics");

            // Only check whether the tag of lyrics is present by MediaInfo
            if (!string.IsNullOrWhiteSpace(embeddedLyrics))
            {
                var file = TagLib.File.Create(path);
                embeddedLyrics = file.Tag.Lyrics;

                // Check whether the tag of lyrics is present by TagLib#
                if (!string.IsNullOrWhiteSpace(embeddedLyrics))
                {
                    _lyricLines = [.. LrcHelper.ParseText(embeddedLyrics)];
                }
            }
        }

        if (_lyricLines != null && _lyricLines.Length != 0)
        {
            _lyricTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            _lyricTimer.Tick += (sender, e) =>
            {
                if (_lyricLines != null && _lyricLines.Length != 0)
                {
                    var lyric = LrcHelper.GetNearestLrc(_lyricLines, new TimeSpan(mediaElement.MediaPosition));
                    metaLyric.Text = lyric?.LrcText?.Trim();
                }
                else
                {
                    metaLyric.Text = null;
                    metaLyric.Visibility = Visibility.Collapsed;
                }
            };
            _lyricTimer.Start();

            metaLyric.Visibility = Visibility.Visible;
        }
        else
        {
            metaLyric.Visibility = Visibility.Collapsed;
        }
    }

    public double LinearVolume
    {
        get => mediaElement.Volume;
        set
        {
            mediaElement.Volume = value;
            OnPropertyChanged();
        }
    }

    private void ChangeVolume(double delta)
    {
        LinearVolume = Math.Max(0d, Math.Min(1d, LinearVolume + delta));
    }

    private const long SkipSeconds = 15L;
    private double _preMuteVolume = 1d;

    /// <summary>
    /// Seeks the media forward/backward by the given number of seconds, clamped to [0, duration].
    /// </summary>
    private void SkipBy(long seconds)
    {
        if (mediaElement == null)
            return;

        var pos = mediaElement.MediaPosition + seconds * TimeSpan.TicksPerSecond;
        pos = Math.Max(0L, Math.Min(pos, mediaElement.MediaDuration));
        mediaElement.MediaPosition = pos;
    }

    /// <summary>
    /// Steps a single frame backward (direction &lt; 0) or forward (direction &gt; 0), pausing
    /// first so the frame shows as a still — like YouTube's , and . keys. The step size comes
    /// from the stream's frame rate; audio-only media (no frames) is ignored.
    /// </summary>
    public void StepFrame(int direction)
    {
        if (mediaElement == null || !HasVideo || direction == 0)
            return;

        if (mediaElement.IsPlaying)
            mediaElement.Pause();

        var step = _frameTicks > 0L ? _frameTicks : TimeSpan.TicksPerSecond / 30L;
        var pos = mediaElement.MediaPosition + Math.Sign(direction) * step;
        pos = Math.Max(0L, Math.Min(pos, mediaElement.MediaDuration));
        mediaElement.MediaPosition = pos;
    }

    private void ToggleMute()
    {
        if (LinearVolume > 0.0001d)
        {
            _preMuteVolume = LinearVolume;
            LinearVolume = 0d;
        }
        else
        {
            LinearVolume = _preMuteVolume > 0.0001d ? _preMuteVolume : 1d;
        }
    }

    private void TogglePlayPause(object sender, EventArgs e)
    {
        if (mediaElement.IsPlaying)
            mediaElement.Pause();
        else
            mediaElement.Play();
    }

    private void ToggleShouldLoop(object sender, EventArgs e)
    {
        ShouldLoop = !ShouldLoop;
    }

    // --- Right-click context menu (video previews only) --------------------------------
    private const string Domain = "QuickLook.Plugin.VideoViewer";

    private void RootGrid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // The menu is for video previews only; audio / cover-art previews show nothing.
        if (!HasVideo)
            e.Handled = true;
    }

    private void VideoContextMenu_Opened(object sender, RoutedEventArgs e)
    {
        // Localized labels, resolved from the plugin's own Translations.config (English fallback).
        menuLoop.Header = TranslationHelper.Get("BTN_Loop", domain: Domain, failsafe: "Loop");
        menuMute.Header = TranslationHelper.Get("BTN_Mute", domain: Domain, failsafe: "Mute");
        menuCopyFrame.Header = TranslationHelper.Get("BTN_CopyFrame", domain: Domain, failsafe: "Copy Frame to Clipboard");
        menuSaveFrame.Header = TranslationHelper.Get("BTN_SaveFrameAs", domain: Domain, failsafe: "Save Frame As…");

        // The fullscreen entry flips its label with the current window state.
        var fullscreen = _context?.IsFullScreen ?? false;
        menuFullscreen.Header = fullscreen
            ? TranslationHelper.Get("BTN_ExitFullscreen", domain: Domain, failsafe: "Exit Full Screen")
            : TranslationHelper.Get("BTN_EnterFullscreen", domain: Domain, failsafe: "Enter Full Screen");

        // Reflect live state on the checkable items.
        menuLoop.IsChecked = ShouldLoop;
        menuMute.IsChecked = LinearVolume <= 0.0001d;

        // Give the popup the same frosted-glass blur + rounded corners as the main window, so the
        // menu's translucent background actually blurs the video behind it instead of just tinting.
        try
        {
            if (PresentationSource.FromVisual(videoContextMenu) is HwndSource hwndSource)
            {
                var isDark = _context?.Theme == Themes.Dark;
                var tint = isDark ? Color.FromRgb(0x2B, 0x2B, 0x2B) : Color.FromRgb(0xFA, 0xFA, 0xFA);
                WindowHelper.EnableAcrylicBlur(hwndSource.Handle, tint, isDark, 0.6d);
                WindowHelper.SetWindowCorner(hwndSource.Handle, QuickLook.Common.NativeMethods.Dwmapi.WindowCornerStyle.Round);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void MenuFullscreen_Click(object sender, RoutedEventArgs e) => ToggleWindowFullscreen();

    private void MenuLoop_Click(object sender, RoutedEventArgs e) => ShouldLoop = !ShouldLoop;

    private void MenuMute_Click(object sender, RoutedEventArgs e) => ToggleMute();

    private void MenuCopyFrame_Click(object sender, RoutedEventArgs e)
    {
        var frame = CaptureCurrentFrame();
        if (frame == null)
            return;

        try
        {
            Clipboard.SetImage(frame);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    private void MenuSaveFrame_Click(object sender, RoutedEventArgs e)
    {
        var frame = CaptureCurrentFrame();
        if (frame == null)
            return;

        var source = mediaElement?.Source?.LocalPath;
        var baseName = string.IsNullOrEmpty(source) ? "frame" : Path.GetFileNameWithoutExtension(source);

        // Derive the current frame number from the playback position and the stream's frame rate
        // (the same per-frame tick size used by , / . stepping), so the suggested name already
        // carries the exact frame and needs no manual renaming.
        var frameNumber = 0L;
        if (_frameTicks > 0L && mediaElement != null)
            frameNumber = Math.Max(0L, (long)Math.Round(mediaElement.MediaPosition / (double)_frameTicks));

        // PNG only, locked — no other formats are offered.
        var dialog = new SaveFileDialog
        {
            Filter = "PNG Image (*.png)|*.png",
            DefaultExt = ".png",
            AddExtension = true,
            FileName = $"{baseName}_frame_{frameNumber}.png",
        };

        if (dialog.ShowDialog() != true)
            return;

        try
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(frame));
            using var stream = new FileStream(dialog.FileName, FileMode.Create, FileAccess.Write);
            encoder.Save(stream);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Toggles the host ViewerWindow's fullscreen. The plugin cannot reference QuickLook, so the
    /// window's internal ToggleFullscreen() is invoked by reflection. The window keeps
    /// Context.IsFullScreen in sync, which is what drives the menu's dynamic label.
    /// </summary>
    private void ToggleWindowFullscreen()
    {
        var wnd = Window.GetWindow(this);
        if (wnd == null)
            return;

        var method = wnd.GetType().GetMethod("ToggleFullscreen",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        method?.Invoke(wnd, null);
    }

    /// <summary>
    /// Renders the current video frame to a bitmap at the video's NATIVE resolution (a 4K clip
    /// yields a 4K frame), not the on-screen window size. The renderer composites the decoded
    /// frame to an RGB D3D surface sized to the video and already in the display's colour space;
    /// capturing that surface gives a full-resolution still that still matches exactly what is on
    /// screen — no downscaling to the window, and no colourspace surprise from the decoder's
    /// YUV / limited-range output. Falls back to the on-screen visual if the surface is unavailable.
    /// </summary>
    private BitmapSource CaptureCurrentFrame()
    {
        if (mediaElement == null || !HasVideo)
            return null;

        try
        {
            // Preferred path: the native-resolution GPU surface.
            var d3dImage = GetRendererD3DImage(mediaElement);
            if (d3dImage is { PixelWidth: >= 1, PixelHeight: >= 1 })
            {
                var nativeW = d3dImage.PixelWidth;
                var nativeH = d3dImage.PixelHeight;

                var dv = new DrawingVisual();
                using (var dc = dv.RenderOpen())
                    dc.DrawImage(d3dImage, new Rect(0d, 0d, nativeW, nativeH));

                var rtb = new RenderTargetBitmap(nativeW, nativeH, 96d, 96d, PixelFormats.Pbgra32);
                rtb.Render(dv);

                return ApplyRotation(rtb);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }

        // Fallback: render the on-screen visual (display-sized, but still display colour space).
        try
        {
            var w = mediaElement.ActualWidth;
            var h = mediaElement.ActualHeight;
            if (w < 1d || h < 1d)
                return null;

            var dpi = VisualTreeHelper.GetDpi(mediaElement);
            var pxW = (int)Math.Round(w * dpi.DpiScaleX);
            var pxH = (int)Math.Round(h * dpi.DpiScaleY);
            if (pxW < 1 || pxH < 1)
                return null;

            var rtb = new RenderTargetBitmap(pxW, pxH, 96d * dpi.DpiScaleX, 96d * dpi.DpiScaleY, PixelFormats.Pbgra32);
            rtb.Render(mediaElement);
            return ApplyRotation(rtb);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return null;
        }
    }

    /// <summary>
    /// Re-applies the element's video-metadata rotation (a LayoutTransform, which neither the D3D
    /// surface nor RenderTargetBitmap bakes in) so the saved frame matches the on-screen orientation,
    /// then freezes the result for cross-thread / clipboard use.
    /// </summary>
    private BitmapSource ApplyRotation(BitmapSource source)
    {
        BitmapSource result = source;
        if (mediaElement?.LayoutTransform is RotateTransform rot && Math.Abs(rot.Angle) > 0.1d)
            result = new TransformedBitmap(source, new RotateTransform(rot.Angle));

        result.Freeze();
        return result;
    }

    /// <summary>
    /// Fetches WPFMediaKit's internal native-resolution render surface (the D3DImage on its
    /// D3DRenderer base class) by reflection — the plugin cannot see that non-public member directly.
    /// Returns null if the member or surface is not present, so the caller can fall back.
    /// </summary>
    private static D3DImage GetRendererD3DImage(DependencyObject element)
    {
        for (var t = element.GetType(); t != null; t = t.BaseType)
        {
            var prop = t.GetProperty("D3DImage",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (prop != null)
                return prop.GetValue(element) as D3DImage;
        }
        return null;
    }

    private void HardwareAccelerationModeChanged(bool enable)
    {
        try
        {
            var player = mediaElement?.MediaUriPlayer;
            if (player == null) return;

            if (mediaElement.Source == null)
            {
                // No source loaded yet – just store the flag for the next Open
                player.Dispatcher.BeginInvoke(() =>
                    player.EnableLAVHardwareAcceleration = enable);
                return;
            }

            // Dispatch to the player's own MTA thread.
            // ApplyHardwareAcceleration will call OpenSource() there, which
            // rebuilds the full graph (incl. EVR/VMR9 allocator) so that
            // NewAllocatorSurface fires and the WPF back buffer is refreshed.
            // Position + play state are restored inside ApplyHardwareAcceleration
            // via a MediaOpened callback.
            player.Dispatcher.BeginInvoke(() =>
                player.ApplyHardwareAcceleration(enable));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    /// <summary>
    /// Loads media for playback and applies video rotation from its metadata.
    /// </summary>
    public void LoadAndPlay(string path, MediaInfoNative info)
    {
        // Detect whether it is other playback formats
        if (!HasVideo)
        {
            string audioCodec = info?.Get(StreamKind.Audio, 0, "Format");

            if (audioCodec?.Equals("MIDI", StringComparison.OrdinalIgnoreCase) ?? false)
            {
                _midiPlayer = new MidiPlayer(this, _context);
                _midiPlayer.LoadAndPlay(path);
                return; // Midi player will handle the playback at all
            }
        }

        UpdateMeta(path, info);

        // detect rotation
        _ = double.TryParse(info?.Get(StreamKind.Video, 0, "Rotation"), NumberStyles.Float, CultureInfo.InvariantCulture, out var rotation);
        if (Math.Abs(rotation) > 0.1d)
            mediaElement.LayoutTransform = new RotateTransform(rotation, 0.5d, 0.5d);

        // Frame-step size from the stream's frame rate (for , / . stepping). Fall back to 30fps.
        _ = double.TryParse(info?.Get(StreamKind.Video, 0, "FrameRate"), NumberStyles.Float, CultureInfo.InvariantCulture, out var fps);
        _frameTicks = fps > 0.1d ? (long)Math.Round(TimeSpan.TicksPerSecond / fps) : TimeSpan.TicksPerSecond / 30L;

        mediaElement.Source = new Uri(path);
        // old plugin use an int-typed "Volume" config key ranged from 0 to 100. Let's use a new one here.
        LinearVolume = Math.Max(0d, Math.Min(1d, SettingHelper.Get("VolumeDouble", 1d, "QuickLook.Plugin.VideoViewer")));

        mediaElement.Play();
    }

    [NotifyPropertyChangedInvocator]
    protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
