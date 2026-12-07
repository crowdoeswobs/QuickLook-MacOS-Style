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

using QuickLook.Common.Helpers;
using QuickLook.Common.NativeMethods;
using QuickLook.Common.Plugin;
using QuickLook.Common.Plugin.MoreMenu;
using QuickLook.Helpers;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using Wpf.Ui.Controls;
using MenuItem = System.Windows.Controls.MenuItem;

namespace QuickLook;

public partial class ViewerWindow
{
    internal void Run()
    {
        if (string.IsNullOrEmpty(_path))
            return;

        try
        {
            using var _ = Process.Start(new ProcessStartInfo(_path)
            {
                WorkingDirectory = Path.GetDirectoryName(_path)
            });
        }
        catch (Exception e)
        {
            Debug.WriteLine(e.Message);
        }
    }

    internal void RunAndClose()
    {
        Run();
        Close();
    }

    internal bool IsFullscreen => _isFullscreen;

    /// <summary>
    /// Toggles between maximized and normal — the maximize button and double-clicking the
    /// window both route here. A no-op while fullscreen, or when the content can't be resized
    /// (matching when the maximize button is shown).
    /// </summary>
    internal void ToggleMaximizeRestore()
    {
        if (_isFullscreen || !(ContextObject?.CanResize ?? false))
            return;

        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    /// <summary>
    /// Forwards a frame-step request (',' / '.') to the current viewer if it supports stepping
    /// (the video viewer). A no-op for viewers that don't implement <see cref="IFrameNavigable"/>.
    /// </summary>
    internal void StepFrame(int direction)
    {
        (Plugin as IFrameNavigable)?.StepFrame(direction);
    }

    internal void ToggleFullscreen()
    {
        if (_isFullscreen)
        {
            // Exit fullscreen
            _isFullscreen = false;
            ContextObject.IsFullScreen = false;

            // Current (fullscreen) width, to compute the zoom-out ratio back to the windowed size.
            var fsWidth = ActualWidth;

            // Restore window properties
            WindowStyle = _preFullscreenWindowStyle;
            ResizeMode = _preFullscreenResizeMode;

            // Restore position and size
            Left = _preFullscreenBounds.Left;
            Top = _preFullscreenBounds.Top;
            Width = _preFullscreenBounds.Width;
            Height = _preFullscreenBounds.Height;

            // Restore window state last to avoid flicker
            WindowState = _preFullscreenWindowState;

            // Restore caption height and resize border thickness saved before fullscreen
            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome != null)
            {
                chrome.CaptionHeight = _preFullscreenCaptionHeight;
                chrome.ResizeBorderThickness = _preFullscreenResizeBorderThickness;
            }

            // Restore our own (larger) region-rounded bevel.
            ApplyWindowBevel();

            // Restore windowed chrome: inset content for the toolbar again, round the inner
            // corners, bring back the acrylic window background, and stop the toolbar fading.
            ApplyFullscreenLayout(false);

            // Zoom the content out from the fullscreen size down to the windowed size.
            var exitRatio = _preFullscreenBounds.Width > 0d ? fsWidth / _preFullscreenBounds.Width : 1d;
            AnimateFullscreenZoom(exitRatio);
        }
        else
        {
            // Enter fullscreen
            _isFullscreen = true;
            ContextObject.IsFullScreen = true;

            // Save current window properties before any changes
            _preFullscreenWindowState = WindowState;
            _preFullscreenWindowStyle = WindowStyle;
            _preFullscreenResizeMode = ResizeMode;

            // Get current bounds (account for maximized state)
            if (WindowState == WindowState.Maximized)
            {
                _preFullscreenBounds = RestoreBounds;
            }
            else
            {
                _preFullscreenBounds = new Rect(Left, Top, Width, Height);
            }

            // Get the screen bounds where the window is currently located
            var screenBounds = WindowHelper.GetMonitorBoundsFromWindowInPixel(new WindowInteropHelper(this).Handle);

            // Get DPI scale factor for proper coordinate conversion
            // scale.Horizontal and scale.Vertical contain the DPI scaling ratios (e.g., 1.5 for 150%)
            var scale = DisplayDeviceHelper.GetScaleFactorFromWindow(this);

            // Set to normal state first to allow manual positioning
            WindowState = WindowState.Normal;

            // Save and remove caption height and resize border so title area is not draggable and window is not resizable in fullscreen
            var chrome = WindowChrome.GetWindowChrome(this);
            if (chrome != null)
            {
                _preFullscreenCaptionHeight = chrome.CaptionHeight;
                _preFullscreenResizeBorderThickness = chrome.ResizeBorderThickness;
                chrome.CaptionHeight = 0d;
                chrome.ResizeBorderThickness = new Thickness(0d);
                // Square corners in fullscreen so the region rounding doesn't clip screen edges.
                chrome.CornerRadius = new CornerRadius(0d);
            }

            // Hide window chrome for true fullscreen
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;

            // Convert screen bounds from physical pixels to DIPs for WPF
            var dipWidth = screenBounds.Width / scale.Horizontal;
            var dipHeight = screenBounds.Height / scale.Vertical;

            // Use MoveWindow to set position and size with proper DPI handling
            this.MoveWindow(screenBounds.Left, screenBounds.Top, dipWidth, dipHeight);

            // Remove rounded corners on Windows 11 for true fullscreen
            WindowHelper.SetWindowCorner(this, Dwmapi.WindowCornerStyle.DoNotRound);

            // Black backdrop, edge-to-edge content (no insets or inner rounding), and auto-fading
            // close/fullscreen buttons — only while fullscreen.
            ApplyFullscreenLayout(true);

            // Zoom the content up from the old windowed size to fill the screen.
            var enterRatio = dipWidth > 0d ? _preFullscreenBounds.Width / dipWidth : 1d;
            AnimateFullscreenZoom(enterRatio);
        }
    }

    private void PositionWindow(Size size)
    {
        // If the window is now maximized, do not move it
        if (WindowState == WindowState.Maximized)
            return;

        size = new Size(Math.Max(MinWidth, size.Width), Math.Max(MinHeight, size.Height));

        var newRect = IsLoaded ? ResizeAndCentreExistingWindow(size) : ResizeAndCentreNewWindow(size);

        this.MoveWindow(newRect.Left, newRect.Top, newRect.Width, newRect.Height);
    }

    private Rect ResizeAndCentreExistingWindow(Size size)
    {
        // Align window just like in macOS ...
        //
        // |10%|    80%    |10%|
        // |---|-----------|---|---
        // |TL |     T     |TR |10%
        // |---|-----------|---|---
        // |   |           |   |
        // |L  |     C     | R |80%
        // |   |           |   |
        // |---|-----------|---|---
        // |LB |     B     |RB |10%
        // |---|-----------|---|---

        var scale = DisplayDeviceHelper.GetScaleFactorFromWindow(this);

        var limitPercentX = 0.1 * scale.Horizontal;
        var limitPercentY = 0.1 * scale.Vertical;

        // Use absolute pixels for calculation
        var pxSize = new Size(scale.Horizontal * size.Width, scale.Vertical * size.Height);
        var pxOldRect = this.GetWindowRectInPixel();

        // Scale to new size, maintain centre
        var pxNewRect = Rect.Inflate(pxOldRect,
            (pxSize.Width - pxOldRect.Width) / 2,
            (pxSize.Height - pxOldRect.Height) / 2);

        var desktopRect = WindowHelper.GetDesktopRectFromWindowInPixel(this);

        var leftLimit = desktopRect.Left + desktopRect.Width * limitPercentX;
        var rightLimit = desktopRect.Right - desktopRect.Width * limitPercentX;
        var topLimit = desktopRect.Top + desktopRect.Height * limitPercentY;
        var bottomLimit = desktopRect.Bottom - desktopRect.Height * limitPercentY;

        if (pxOldRect.Left < leftLimit && pxOldRect.Right < rightLimit) // L
            pxNewRect.Location = new Point(Math.Max(pxOldRect.Left, desktopRect.Left), pxNewRect.Top);
        else if (pxOldRect.Left > leftLimit && pxOldRect.Right > rightLimit) // R
            pxNewRect.Location = new Point(Math.Min(pxOldRect.Right, desktopRect.Right) - pxNewRect.Width, pxNewRect.Top);
        else // C, fix window boundary
            pxNewRect.Offset(
                Math.Max(0, desktopRect.Left - pxNewRect.Left) + Math.Min(0, desktopRect.Right - pxNewRect.Right), 0);

        if (pxOldRect.Top < topLimit && pxOldRect.Bottom < bottomLimit) // T
            pxNewRect.Location = new Point(pxNewRect.Left, Math.Max(pxOldRect.Top, desktopRect.Top));
        else if (pxOldRect.Top > topLimit && pxOldRect.Bottom > bottomLimit) // B
            pxNewRect.Location = new Point(pxNewRect.Left,
                Math.Min(pxOldRect.Bottom, desktopRect.Bottom) - pxNewRect.Height);
        else // C, fix window boundary
            pxNewRect.Offset(0,
                Math.Max(0, desktopRect.Top - pxNewRect.Top) + Math.Min(0, desktopRect.Bottom - pxNewRect.Bottom));

        // Return absolute location and relative size
        return new Rect(pxNewRect.Location, size);
    }

    private Rect ResizeAndCentreNewWindow(Size size)
    {
        var scale = DisplayDeviceHelper.GetCurrentScaleFactor();
        var pxSize = new Size(scale.Horizontal * size.Width, scale.Vertical * size.Height);

        // The monitor we're previewing from: the one holding the window that currently has
        // focus (the Explorer/desktop window the user triggered the preview from).
        var desktopRect = WindowHelper.GetCurrentDesktopRectInPixel();

        // Reopen where the user last left the window — but only when that spot sits on the
        // monitor we're previewing from. If they've moved to another screen, the preview
        // follows them there (centred) instead of reappearing on the old monitor.
        if (TryGetSavedWindowLocation(pxSize, out var savedLocation)
            && IsOnMonitor(savedLocation, pxSize, desktopRect))
            return new Rect(savedLocation, size);

        var pxLocation = new Point(
            desktopRect.X + (desktopRect.Width - pxSize.Width) / 2,
            desktopRect.Y + (desktopRect.Height - pxSize.Height) / 2);

        // Return absolute location and relative size
        return new Rect(pxLocation, size);
    }

    /// <summary>
    /// True when the window (given its top-left and pixel size) is centred on the supplied
    /// monitor rect — used to decide whether a remembered position belongs to the monitor
    /// the preview is being triggered from.
    /// </summary>
    private static bool IsOnMonitor(Point location, Size pxSize, Rect monitor)
    {
        var centre = new Point(location.X + pxSize.Width / 2, location.Y + pxSize.Height / 2);
        return monitor.Contains(centre);
    }

    // Keys for the remembered window position (top-left, in screen pixels).
    private const string LastWindowLeftKey = "LastWindowLeft";
    private const string LastWindowTopKey = "LastWindowTop";

    /// <summary>
    /// Persists the window's current top-left corner so the next preview opens in the
    /// same place. Skipped while fullscreen/maximized so we never store that rect.
    /// </summary>
    internal void SaveWindowPosition()
    {
        if (IsFullscreen || WindowState != WindowState.Normal)
            return;

        try
        {
            var rect = this.GetWindowRectInPixel();
            SettingHelper.Set(LastWindowLeftKey, (int)Math.Round(rect.Left), "QuickLook");
            SettingHelper.Set(LastWindowTopKey, (int)Math.Round(rect.Top), "QuickLook");
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }

    /// <summary>
    /// Returns the saved top-left (in pixels), nudged fully on-screen for the given
    /// window size. Returns false when nothing is saved or it no longer fits any monitor.
    /// </summary>
    private bool TryGetSavedWindowLocation(Size pxSize, out Point location)
    {
        location = default;

        var left = SettingHelper.Get(LastWindowLeftKey, int.MinValue, "QuickLook");
        var top = SettingHelper.Get(LastWindowTopKey, int.MinValue, "QuickLook");
        if (left == int.MinValue || top == int.MinValue)
            return false;

        var vs = System.Windows.Forms.SystemInformation.VirtualScreen;
        var candidate = new Rect(left, top, pxSize.Width, pxSize.Height);
        var overlap = Rect.Intersect(candidate, new Rect(vs.Left, vs.Top, vs.Width, vs.Height));

        // Require a meaningful overlap so a stale position (e.g. a disconnected monitor)
        // can't open the window off-screen.
        if (overlap.IsEmpty || overlap.Width < 100 || overlap.Height < 60)
            return false;

        // Clamp so the whole window is reachable on the virtual desktop.
        var x = Math.Max(vs.Left, Math.Min(left, vs.Right - (int)pxSize.Width));
        var y = Math.Max(vs.Top, Math.Min(top, vs.Bottom - (int)pxSize.Height));
        location = new Point(x, y);
        return true;
    }

    internal void UnloadPlugin()
    {
        // The focused element will not processed by GC: https://stackoverflow.com/questions/30848939/memory-leak-due-to-window-efectivevalues-retention
        FocusManager.SetFocusedElement(this, null);
        Keyboard.DefaultRestoreFocusMode =
            RestoreFocusMode.None; // WPF will put the focused item into a "_restoreFocus" list ... omg
        Keyboard.ClearFocus();

        _canOldPluginResize = ContextObject.CanResize;

        ContextObject.Reset();

        try
        {
            Plugin?.Cleanup();
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }

        if (_autoReloadWatcher != null)
        {
            _autoReloadWatcher.EnableRaisingEvents = false;
            _autoReloadWatcher.Dispose();
            _autoReloadWatcher = null;
        }

        Plugin = null;

        _path = string.Empty;
    }

    internal void BeginShow(IViewer matchedPlugin, string path,
        Action<string, ExceptionDispatchInfo> exceptionHandler)
    {
        _path = path;
        Plugin = matchedPlugin;

        ContextObject.Reset();

        // Assign monitor color profile
        ContextObject.ColorProfileName = DisplayDeviceHelper.GetMonitorColorProfileFromWindow(this);

        // Get window size before showing it
        try
        {
            Plugin.Prepare(path, ContextObject);
        }
        catch (Exception e)
        {
            exceptionHandler(path, ExceptionDispatchInfo.Capture(e));
            return;
        }

        if (ContextObject.IsBlocked)
        {
            ContextObject.ViewerContent = new System.Windows.Controls.TextBlock
            {
                Text = TranslationHelper.Get("MW_FileBlocked", failsafe: "This file type is blocked."),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                FontSize = 14,
            };
            ContextObject.IsBusy = false;
            return;
        }

        SetOpenWithButtonAndPath();

        // Revert UI changes
        ContextObject.IsBusy = true;

        // Reserve exactly the chrome that actually surrounds the plugin content: the top
        // toolbar plus the inset contentClip applies around it. The old formula reserved the
        // now-collapsed caption bar (32px) on top and nothing for the inset, so the content
        // area came out a different shape than PreferredSize and the slack piled up as extra
        // padding below the image. Reserving the real toolbar height + the clip margins makes
        // the content area equal PreferredSize, keeping the inset uniform on every side.
        var clip = contentClip.Margin;
        var topChrome = ContextObject.TitlebarOverlap ? 0 : toolBar.Height;

        var newHeight = ContextObject.PreferredSize.Height + BorderThickness.Top + BorderThickness.Bottom +
                        topChrome + clip.Top + clip.Bottom;
        var newWidth = ContextObject.PreferredSize.Width + BorderThickness.Left + BorderThickness.Right +
                       clip.Left + clip.Right;

        var newSize = new Size(newWidth, newHeight);
        // If use has adjusted the window size, keep it
        if (_customWindowSize != Size.Empty)
            newSize = _customWindowSize;
        else
            _ignoreNextWindowSizeChange = true;

        PositionWindow(newSize);

        if (!IsVisible)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                this.BringToFront(Topmost);
                if (SettingHelper.Get("FocusWindowOnOpen", false))
                    Activate();
            }), DispatcherPriority.Render);
            if (!SettingHelper.Get("ShowWindowTransition", true, "QuickLook"))
                this.ShowWithoutTransition();
            else
                Show();
        }

        if (_autoReload && File.Exists(path))
        {
            _autoReloadWatcher?.Dispose();
            _autoReloadWatcher = new FileSystemWatcher(Path.GetDirectoryName(path), Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            _autoReloadWatcher.Changed += (_, _) =>
                // Executed asynchronously to avoid deadlock
                Dispatcher.BeginInvoke(() => ViewWindowManager.GetInstance().ReloadPreview());
            _autoReloadWatcher.EnableRaisingEvents = true;
        }

        // Load plugin, do not block UI
        Dispatcher.BeginInvoke(() =>
        {
            try
            {
                // Avoid main thread scheduling lag
                if (Plugin is null) return;

                Plugin.View(path, ContextObject);

                // Initial the more menu
                ClearMoreMenuUnpin();
                foreach (var plugin in
                    PluginManager.GetInstance().LoadedPlugins
                        .GroupBy(x => x.ToString()).Select(g => g.First()) // DistinctBy plugin name
                        .OrderBy(p => p.Priority)) // OrderBy plugin priority
                {
                    if (plugin.ToString() == Plugin.ToString())
                    {
                        if (Plugin is IMoreMenu moreMenu && moreMenu.MenuItems is not null)
                        {
                            InsertMoreMenu(moreMenu.MenuItems);
                        }
                        continue;
                    }
                    else
                    {
                        if (plugin is IMoreMenuExtended moreMenu && moreMenu.MenuItems is not null)
                        {
                            InsertMoreMenu(moreMenu.MenuItems);
                        }
                    }
                }
            }
            catch (Exception e)
            {
                exceptionHandler(path, ExceptionDispatchInfo.Capture(e));
            }
        }, DispatcherPriority.Input);
    }

    private void ClearMoreMenuUnpin()
    {
        var toRemove = buttonMore.ContextMenu.Items
            .OfType<FrameworkElement>() // MenuItem and Separator
            .Where(item => item.Tag is not "PinMenu")
            .ToArray();

        foreach (var item in toRemove)
        {
            buttonMore.ContextMenu.Items.Remove(item);
        }
    }

    private void InsertMoreMenu(IEnumerable<IMenuItem> moreMenu)
    {
        int count = 0;

        foreach (IMenuItem item in moreMenu)
        {
            if (item is null) continue;

            if (!item.IsSeparator)
            {
                MenuItem menuItem = new()
                {
                    Icon = ResolveIcon(item.Icon),
                    Command = item.Command,
                };

                if (item is INotifyPropertyChanged)
                {
                    menuItem.SetBinding(MenuItem.HeaderProperty, new Binding(nameof(IMenuItem.Header))
                    {
                        Source = item,
                        Mode = BindingMode.OneWay,
                    });
                    menuItem.SetBinding(UIElement.VisibilityProperty, new Binding(nameof(IMenuItem.IsVisible))
                    {
                        Source = item,
                        Mode = BindingMode.OneWay,
                        Converter = new BooleanToVisibilityConverter(),
                    });
                }
                else
                {
                    menuItem.Header = item.Header;
                    menuItem.Visibility = item.IsVisible ? Visibility.Visible : Visibility.Collapsed;
                }

                buttonMore.ContextMenu.Items.Insert(count++, menuItem);
            }
            else
            {
                buttonMore.ContextMenu.Items.Insert(count++, new Separator());
            }
        }

        if (moreMenu.Any())
        {
            buttonMore.ContextMenu.Items.Insert(count++, new Separator());
        }
    }

    private object ResolveIcon(object icon)
    {
        if (icon is string glyph)
        {
            return new FontIcon()
            {
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                Glyph = glyph,
            };
        }
        else if (icon is UIElement)
        {
            return icon;
        }
        else
        {
            // Not supported yet
        }

        return null;
    }

    private void SetOpenWithButtonAndPath()
    {
        // Share icon
        buttonShare.Visibility = ShareHelper.IsShareSupported(_path) ? Visibility.Visible : Visibility.Collapsed;

        // Open icon
        if (Directory.Exists(_path))
        {
            buttonOpen.ToolTip = string.Format(TranslationHelper.Get("MW_BrowseFolder"), Path.GetFileName(_path));
            return;
        }

        var isExe = FileHelper.IsExecutable(_path, out var appFriendlyName);
        if (isExe)
        {
            buttonOpen.ToolTip = string.Format(TranslationHelper.Get("MW_Run"), appFriendlyName);
            return;
        }

        // Not an exe
        var found = FileHelper.GetAssocApplication(_path, out appFriendlyName);
        if (found)
        {
            buttonOpen.ToolTip = string.Format(TranslationHelper.Get("MW_OpenWith"), appFriendlyName);
            return;
        }

        // Assoc not found
        buttonOpen.ToolTip = string.Format(TranslationHelper.Get("MW_Open"), Path.GetFileName(_path));
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        SaveWindowPosition();
        UnloadPlugin();
        busyDecorator.Dispose();

        base.OnClosing(e);

        ProcessHelper.PerformAggressiveGC();
    }
}
