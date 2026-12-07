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

using QuickLook.Common.ExtensionMethods;
using QuickLook.Common.Helpers;
using QuickLook.Common.NativeMethods;
using QuickLook.Common.Plugin;
using QuickLook.Helpers;
using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using Wpf.Ui.Violeta.Controls;
using static QuickLook.Common.NativeMethods.Dwmapi;
using Brush = System.Windows.Media.Brush;
using Color = System.Windows.Media.Color;
using FontFamily = System.Windows.Media.FontFamily;
using Size = System.Windows.Size;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;

namespace QuickLook;

public partial class ViewerWindow : Window
{
    private Size _customWindowSize = Size.Empty;
    private bool _ignoreNextWindowSizeChange;
    private string _path = string.Empty;
    private FileSystemWatcher _autoReloadWatcher;
    private readonly bool _autoReload;

    internal ViewerWindow()
    {
        // this object should be initialized before loading UI components, because many of which are binding to it.
        ContextObject = new ContextObject() { Source = this };

        ContextObject.PropertyChanged += ContextObject_PropertyChanged;

        InitializeComponent();

        _autoReload = SettingHelper.Get("AutoReload", false);

        Icon = (App.IsWin10 ? Properties.Resources.app_white_png : Properties.Resources.app_png).ToBitmapSource();

        // Apple-like typeface: Helvetica Neue / Helvetica, falling back to Arial then Segoe UI.
        FontFamily = new FontFamily("Helvetica Neue, Helvetica, Arial, Segoe UI");

        SizeChanged += SaveWindowSizeOnSizeChanged;

        // Round the inner content to match the window corners, for every viewer. A geometric
        // Clip is used (not an OpacityMask) because the mask is ignored by hardware-composited
        // content such as the video's D3DImage surface, which otherwise kept square corners.
        contentClip.SizeChanged += (_, _) => UpdateContentClip();
        contentClip.Loaded += (_, _) => UpdateContentClip();

        StateChanged += (_, _) => _ignoreNextWindowSizeChange = true;

        windowFrameContainer.PreviewMouseMove += ShowWindowCaptionContainer;

        // Double-clicking anywhere on the window (not just the caption strip) toggles
        // maximize/restore, mirroring the native title-bar double-click. Content with its own
        // double-click gesture (e.g. image zoom-to-fit) marks the event handled first, so it
        // is not also maximized.
        MouseDoubleClick += ViewerWindow_MouseDoubleClick;

        // Always keep the preview above other windows (the pin button has been removed), so
        // clicking another file no longer sends the preview to the back.
        Topmost = true;
        buttonTop.Tag = "Top";

        ShowInTaskbar = SettingHelper.Get("ShowInTaskbar", false);

        buttonTop.Click += (_, _) =>
        {
            Topmost = !Topmost;
            SettingHelper.Set("Topmost", Topmost);
            buttonTop.Tag = Topmost ? "Top" : "Auto";
        };

        buttonPin.Click += (_, _) =>
        {
            if (Pinned)
            {
                Toast.Information(TranslationHelper.Get("InfoPanel_CantPreventClosing"));
                return;
            }

            ViewWindowManager.GetInstance().ForgetCurrentWindow();
        };

        buttonCloseWindow.Click += (_, _) =>
        {
            Close();
        };

        // New minimal glass toolbar (replaces the old caption bar).
        tbClose.Click += (_, _) => Close();

        tbFullscreen.Click += (_, _) => ToggleFullscreen();

        buttonOpen.Click += (_, _) =>
        {
            if (Pinned)
                RunAndClose();
            else
                ViewWindowManager.GetInstance().RunAndClosePreview();
        };

        buttonReload.Click += (_, _) =>
        {
            ViewWindowManager.GetInstance().ReloadPreview();
        };

        buttonWindowStatus.Click += (_, _) => ToggleMaximizeRestore();

        buttonShare.Click += (_, _) => ShareHelper.Share(_path, this);
        buttonOpenWith.Click += (_, _) => ShareHelper.Share(_path, this, true);

        buttonReload.Visibility = SettingHelper.Get("ShowReload", false) ? Visibility.Visible : Visibility.Collapsed;

        moreItemReload.Click += (_, _) =>
        {
            ViewWindowManager.GetInstance().ReloadPreview();
        };

        moreItemCopyAsPath.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText($"\"{(_path.Length >= 260 ? @"\\?\" + _path : _path)}\"");
                Toast.Success(TranslationHelper.Get("InfoPanelMoreItem_CopySucc"));
            }
            catch (Exception e)
            {
                Debug.WriteLine(e);
            }
        };

        moreItemOpenSettings.Click += (_, _) =>
        {
            Toast.Warning("Coming soon...");
        };

        // Set UI translations
        buttonTop.ToolTip = TranslationHelper.Get("MW_StayTop");
        buttonPin.ToolTip = TranslationHelper.Get("MW_PreventClosing");
        buttonOpenWith.ToolTip = TranslationHelper.Get("MW_OpenWithMenu");
        buttonShare.ToolTip = TranslationHelper.Get("MW_Share");
        buttonReload.ToolTip = TranslationHelper.Get("MW_Reload", failsafe: "Reload");
        buttonMore.ToolTip = TranslationHelper.Get("MW_More", failsafe: "More");
        moreItemReload.Header = TranslationHelper.Get("MW_Reload");
        moreItemCopyAsPath.Header = TranslationHelper.Get("InfoPanelMoreItem_CopyAsPath");
    }

    private void ViewerWindow_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left)
            return;

        // Skip double-clicks on interactive controls (toolbar buttons, the play/volume
        // sliders, menus) — those have their own behaviour.
        if (IsInteractiveOrigin(e.OriginalSource as DependencyObject))
            return;

        ToggleMaximizeRestore();
        e.Handled = true;
    }

    private static bool IsInteractiveOrigin(DependencyObject origin)
    {
        while (origin != null)
        {
            if (origin is System.Windows.Controls.Primitives.ButtonBase
                || origin is System.Windows.Controls.Primitives.Thumb
                || origin is System.Windows.Controls.Slider
                || origin is System.Windows.Controls.MenuItem
                || origin is System.Windows.Controls.ContextMenu)
                return true;

            origin = VisualTreeHelper.GetParent(origin)
                     ?? LogicalTreeHelper.GetParent(origin);
        }

        return false;
    }

    public new void Close()
    {
        // Workaround to prevent DPI jump animation when closing window in .NET Framework 4.6.2
        // Safe to remove this line if QuickLook no longer targets .NET Framework 4.6.2
        Hide();

        base.Close();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        WindowHelper.RemoveWindowControls(this);

        // Keep the window rendered as "active" so the acrylic glass doesn't drop to a
        // solid grey when it loses focus. We have no native title bar, so there is no
        // visual downside to always appearing active.
        (PresentationSource.FromVisual(this) as HwndSource)?.AddHook(KeepActiveHook);

        ApplyWindowBackgroundEffects();
    }

    private static IntPtr KeepActiveHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_NCACTIVATE = 0x0086;
        if (msg == WM_NCACTIVATE)
        {
            handled = true;
            return new IntPtr(1); // TRUE: treat as active
        }
        return IntPtr.Zero;
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);

        ApplyWindowBackgroundEffects();
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);

        if (_isFullscreen)
        {
            Dispatcher.BeginInvoke(new Action(() => this.BringToFront(Topmost)), DispatcherPriority.Render);
        }
    }

    private void ApplyWindowBackgroundEffects()
    {
        var useTransparency = SettingHelper.Get("UseTransparency", true)
            && SystemParameters.IsGlassEnabled
            && !App.IsGPUInBlacklist;
        var backdrop = GetBackdropOption();

        if (useTransparency)
        {
            ApplyBackdrop(backdrop);
        }
        else
        {
            WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
            WindowHelper.DisableDwmBlur(this); // Fix white flash in dark mode
            Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
        }

        var customColor = SettingHelper.Get("WindowBackgroundColor", string.Empty, "QuickLook");
        if (!string.IsNullOrEmpty(customColor))
        {
            try
            {
                Background = (Brush)new BrushConverter().ConvertFromString(customColor);
            }
            catch (Exception ex) when (ex is FormatException || ex is NotSupportedException)
            {
                // Ignore invalid color
            }
        }
    }

    private void ApplyBackdrop(SystembackdropType backdrop)
    {
        switch (backdrop)
        {
            case SystembackdropType.None:
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.DisableDwmBlur(this); // Fix white flash in dark mode
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }
                break;

            case SystembackdropType.Auto:
                // This fork defaults to macOS-style frosted glass (Acrylic) rather than Mica,
                // giving a blurred, theme-tinted translucent window. Mica is still reachable
                // by explicitly setting the WindowBackdrop option to "Mica".
                goto case SystembackdropType.Acrylic;

            case SystembackdropType.Mica:
            default:
                if (App.IsWin11)
                {
                    if (Environment.OSVersion.Version >= new Version(10, 0, 22523))
                    {
                        WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                        WindowHelper.EnableBackdropMicaBlur(this, CurrentTheme == Themes.Dark);
                        Background = Brushes.Transparent;
                    }
                    else
                    {
                        WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                        WindowHelper.EnableMicaBlur(this, CurrentTheme == Themes.Dark);
                        Background = Brushes.Transparent;
                    }
                }
                else if (App.IsWin10)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBlur(this);
                    Background = (Brush)FindResource("MainWindowBackground");
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;

            case SystembackdropType.Acrylic:
                if (App.IsWin10 || App.IsWin11)
                {
                    // Use the Win10-style accent acrylic rather than the Win11 DWM backdrop.
                    // The DWM backdrop falls back to a solid grey when the window is inactive;
                    // accent acrylic keeps our own (dark, theme-aware) tint instead. Clearing
                    // the DWM backdrop first restores rounded corners on Windows 11.
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(0d);
                    WindowHelper.DisableDwmBlur(this);
                    // Accent acrylic: stable on Win11 (unlike blur-behind, which renders black and
                    // flickers on move). Blur radius is OS-fixed, so we lean on a thinner tint for
                    // a glassier, more see-through look.
                    WindowHelper.EnableAcrylicBlur(this, GetGlassTintColor(), CurrentTheme == Themes.Dark, GetGlassTintOpacity());
                    Background = Brushes.Transparent;
                    ApplyWindowBevel();
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;

            case SystembackdropType.Acrylic10:
                if (App.IsWin10 || App.IsWin11)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(0d);
                    WindowHelper.DisableDwmBlur(this); // Restore rounded corners on Windows 11
                    WindowHelper.EnableAcrylicBlur(this, GetAcrylic10TintColor(), CurrentTheme == Themes.Dark, GetAcrylic10TintOpacity());
                    Background = GetAcrylic10TintLuminosityOpacityBackground(CurrentTheme == Themes.Dark);
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;

            case SystembackdropType.Acrylic11:
                if (App.IsWin11 && Environment.OSVersion.Version >= new Version(10, 0, 22523))
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBackdropAcrylicBlur(this, CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else if (App.IsWin11)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(0d);
                    WindowHelper.DisableDwmBlur(this); // Restore rounded corners on Windows 11
                    WindowHelper.EnableAcrylicBlur(this, GetAcrylicTintColor(), CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else if (App.IsWin10)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(0d);
                    WindowHelper.EnableAcrylicBlur(this, GetAcrylicTintColor(), CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;

            case SystembackdropType.Tabbed:
                if (App.IsWin11 && Environment.OSVersion.Version >= new Version(10, 0, 22523))
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBackdropTabbedBlur(this, CurrentTheme == Themes.Dark);
                    Background = Brushes.Transparent;
                }
                else if (App.IsWin10)
                {
                    WindowChrome.GetWindowChrome(this)?.GlassFrameThickness = new Thickness(1d);
                    WindowHelper.EnableBlur(this);
                    Background = (Brush)FindResource("MainWindowBackground");
                }
                else
                {
                    Background = (Brush)FindResource("MainWindowBackgroundNoTransparent");
                }

                break;
        }
    }

    // Theme-aware frosted-glass tint for the accent acrylic. Darker/less bright than the
    // old DWM backdrop, and used as the inactive fallback so the window never turns grey.
    /// <summary>
    /// Rounds the window ourselves (region rounding via WindowChrome.CornerRadius) using the
    /// single "WindowOuterRadius" resource, and turns off DWM's ~8px rounding so it doesn't fight
    /// the larger bevel. The inset image corner follows this value through ConcentricRadiusConverter.
    /// </summary>
    private void ApplyWindowBevel()
    {
        // Region rounding (WindowChrome.CornerRadius) and an HWND region both fail to clip the
        // HWND-level acrylic backdrop: the accent blur composites on the full square rectangle, so
        // a larger radius just leaves square dark glass corners poking past the curve. Fall back to
        // Windows' smooth DWM rounding (~8px). A larger bevel would need a custom transparent window.
        var chrome = WindowChrome.GetWindowChrome(this);
        if (chrome != null)
            chrome.CornerRadius = new CornerRadius(0d);

        WindowHelper.SetWindowCorner(this, QuickLook.Common.NativeMethods.Dwmapi.WindowCornerStyle.Round);
    }

    private Color GetGlassTintColor()
    {
        var customColor = SettingHelper.Get("WindowBackgroundColor", string.Empty, "QuickLook");
        if (!string.IsNullOrEmpty(customColor))
        {
            try
            {
                return ((SolidColorBrush)new BrushConverter().ConvertFromString(customColor)).Color;
            }
            catch (Exception ex) when (ex is FormatException || ex is NotSupportedException)
            {
                // Ignore invalid color
            }
        }

        return CurrentTheme == Themes.Dark
            ? Color.FromRgb(0x10, 0x10, 0x10)
            : Color.FromRgb(0xEA, 0xEA, 0xEA);
    }

    // Lower opacity lets more of the blurred background show through, for a glassier, less
    // "frosted" look while keeping the dark tint. (Acrylic's blur radius itself is OS-fixed.)
    private double GetGlassTintOpacity()
    {
        return CurrentTheme == Themes.Dark ? 0.28d : 0.30d;
    }

    private Color GetAcrylicTintColor()
    {
        var customColor = SettingHelper.Get("WindowBackgroundColor", string.Empty, "QuickLook");

        if (!string.IsNullOrEmpty(customColor))
        {
            try
            {
                return ((SolidColorBrush)new BrushConverter().ConvertFromString(customColor)).Color;
            }
            catch (Exception ex) when (ex is FormatException || ex is NotSupportedException)
            {
                // Ignore invalid color
            }
        }

        return ((SolidColorBrush)FindResource("MainWindowBackground")).Color;
    }

    private Color GetAcrylic10TintColor()
    {
        var customColor = SettingHelper.Get("WindowBackgroundColor", string.Empty, "QuickLook");

        if (!string.IsNullOrEmpty(customColor))
        {
            try
            {
                return ((SolidColorBrush)new BrushConverter().ConvertFromString(customColor)).Color;
            }
            catch (Exception ex) when (ex is FormatException || ex is NotSupportedException)
            {
                // Ignore invalid color
            }
        }

        return CurrentTheme == Themes.Dark
            ? Color.FromRgb(0x17, 0x17, 0x17)
            : Color.FromRgb(0xF2, 0xF2, 0xF2);
    }

    private static double GetAcrylic10TintOpacity()
    {
        var acrylicTintOpacity = 0.7d;
        return acrylicTintOpacity;
    }

    private static Brush GetAcrylic10TintLuminosityOpacityBackground(bool isDarkTheme)
    {
        var acrylicTintLuminosityOpacity = 0.44d;
        var t = acrylicTintLuminosityOpacity * (isDarkTheme ? 0.6d : 1.25d);
        var v = isDarkTheme ? (byte)0x22 : (byte)0xE1;
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(t * 255d * 0.6d), v, v, v));
        brush.Freeze();
        return brush;
    }

    private static SystembackdropType GetBackdropOption()
    {
        var option = SettingHelper.Get("WindowBackdrop", nameof(SystembackdropType.Auto), "QuickLook")?.Trim();

        if (string.IsNullOrEmpty(option))
            return SystembackdropType.Auto;

        if (string.Equals(option, nameof(SystembackdropType.Acrylic), StringComparison.OrdinalIgnoreCase))
            return SystembackdropType.Acrylic;

        if (string.Equals(option, nameof(SystembackdropType.Tabbed), StringComparison.OrdinalIgnoreCase))
            return SystembackdropType.Tabbed;

        return Enum.TryParse(option, true, out SystembackdropType parsed)
            ? parsed
            : SystembackdropType.Auto;
    }

    private void SaveWindowSizeOnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // first shown?
        if (e.PreviousSize == new Size(0, 0))
            return;
        // resize when switching preview?
        if (_ignoreNextWindowSizeChange)
        {
            _ignoreNextWindowSizeChange = false;
            return;
        }

        // by user?
        _customWindowSize = new Size(Width, Height);
    }

    private void UpdateContentClip()
    {
        // Keep the inner radius concentric with the window (inner = outer − inset), matching the
        // 3px inset in contentClip's Margin and the ConcentricRadiusConverter used in XAML.
        var outer = FindResource("WindowOuterRadius") as double? ?? 8d;
        // Square, edge-to-edge content in fullscreen; concentric rounded corners otherwise.
        var r = _isFullscreen ? 0d : Math.Max(0d, outer - 3d);

        var w = contentClip.ActualWidth;
        var h = contentClip.ActualHeight;
        if (w <= 0d || h <= 0d)
        {
            contentClip.Clip = null;
            return;
        }

        contentClip.Clip = new RectangleGeometry(new Rect(0d, 0d, w, h), r, r);
    }

    private void ShowWindowCaptionContainer(object sender, MouseEventArgs e)
    {
        var show = (Storyboard)windowCaptionContainer.FindResource("ShowCaptionContainerStoryboard");

        if (windowCaptionContainer.Opacity == 0 || windowCaptionContainer.Opacity == 1)
            show.Begin();

        // In fullscreen the top toolbar (close/fullscreen) auto-fades like the video playbar:
        // mouse movement reveals it, then it fades out again.
        if (_isFullscreen)
            ShowToolBar();
    }

    /// <summary>
    /// Applies (or reverts) the fullscreen presentation: a black window backdrop so transparent
    /// image areas and letterboxing read as black, edge-to-edge content with no insets or inner
    /// rounding, and an auto-fading top toolbar. Reverting restores the windowed insets, inner
    /// corner rounding, acrylic background and an always-visible toolbar.
    /// </summary>
    private void ApplyFullscreenLayout(bool fullscreen)
    {
        if (fullscreen)
        {
            _preFullscreenBackground = Background;
            _preFullscreenBorderThickness = BorderThickness;

            Background = System.Windows.Media.Brushes.Black;
            BorderThickness = new Thickness(0d);
            windowFrameContainer.Margin = new Thickness(0d);
            contentClip.Margin = new Thickness(0d);

            ShowToolBar(); // visible now, then fades out on its own
        }
        else
        {
            if (_preFullscreenBackground != null)
                Background = _preFullscreenBackground;
            BorderThickness = _preFullscreenBorderThickness;

            // Restore the binding that insets the frame by the resize border when not maximized.
            var marginBinding = new Binding(nameof(WindowState))
            {
                Source = this,
                Converter = (IValueConverter)FindResource("WindowStateMaximizedToThicknessConverter"),
                ConverterParameter = FindResource("MainWindowResizeThickness"),
            };
            windowFrameContainer.SetBinding(MarginProperty, marginBinding);

            // 3px inset on the sides/bottom, 24px on top for the overlay toolbar.
            contentClip.Margin = new Thickness(3d, 24d, 3d, 3d);

            // Release the fade animation and keep the toolbar permanently visible in windowed mode.
            toolBar.BeginAnimation(OpacityProperty, null);
            toolBar.Opacity = 1d;
        }

        UpdateContentClip();
    }

    /// <summary>
    /// Smoothly scales the content from <paramref name="fromScale"/> up/down to 1.0 to give a zoom
    /// transition when entering or leaving fullscreen. Uses a RenderTransform (GPU-composited) on
    /// the content rather than animating the native window bounds, which is far smoother.
    /// </summary>
    private void AnimateFullscreenZoom(double fromScale)
    {
        if (double.IsNaN(fromScale) || double.IsInfinity(fromScale) || fromScale <= 0d
            || Math.Abs(fromScale - 1d) < 0.02d)
        {
            viewerRootContainer.RenderTransform = null;
            return;
        }

        var transform = new ScaleTransform(fromScale, fromScale);
        viewerRootContainer.RenderTransformOrigin = new Point(0.5d, 0.5d);
        viewerRootContainer.RenderTransform = transform;

        var anim = new DoubleAnimation(fromScale, 1d, new Duration(TimeSpan.FromMilliseconds(220)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        // Drop the transform when done so normal layout and hit-testing resume unscaled.
        anim.Completed += (_, _) => viewerRootContainer.RenderTransform = null;

        transform.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        transform.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
    }

    private void ShowToolBar()
    {
        var show = (Storyboard)toolBar.FindResource("ShowToolBarStoryboard");

        if (toolBar.Opacity == 0 || toolBar.Opacity == 1)
            show.Begin();
    }

    private void AutoHideToolBar(object sender, EventArgs e)
    {
        if (!_isFullscreen)
            return;

        if (toolBar.IsMouseOver)
            return;

        var hide = (Storyboard)toolBar.FindResource("HideToolBarStoryboard");

        hide.Begin();
    }

    private void AutoHideCaptionContainer(object sender, EventArgs e)
    {
        if (!ContextObject.TitlebarAutoHide)
            return;

        if (!ContextObject.TitlebarOverlap)
            return;

        if (windowCaptionContainer.IsMouseOver)
            return;

        var hide = (Storyboard)windowCaptionContainer.FindResource("HideCaptionContainerStoryboard");

        hide.Begin();
    }
}
