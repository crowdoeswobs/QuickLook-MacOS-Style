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
using QuickLook.Common.Plugin;
using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace QuickLook.Plugin.BlendViewer;

/// <summary>
/// Previews a Blender <c>.blend</c> file by reading the small RGBA preview image that
/// Blender embeds in the file header (the <c>TEST</c> block) when "Save Preview Images"
/// is enabled. The image is shown at its native pixel size, without upscaling. When a
/// file carries no embedded preview, the file's shell icon (the Blender logo, when
/// Blender is installed) is shown instead — the same fallback as any other file.
/// </summary>
public sealed class Plugin : IViewer
{
    private BlendViewerPanel _panel;
    private BitmapSource _image;
    private bool _hasPreview;

    public int Priority => 0;

    public void Init()
    {
    }

    public bool CanHandle(string path)
    {
        return !Directory.Exists(path)
            && path.EndsWith(".blend", StringComparison.OrdinalIgnoreCase);
    }

    public void Prepare(string path, ContextObject context)
    {
        // Embedded preview first; fall back to the shell icon when there is none.
        var preview = BlendThumbnail.TryExtract(path);
        _hasPreview = preview != null;
        _image = preview ?? GetFallbackIcon(path);

        // The preview is shown at native size on the left, with a metadata column on the
        // right, so size the window to the image plus room for that column.
        var pw = _image?.PixelWidth ?? 128;
        var ph = _image?.PixelHeight ?? 128;
        context.PreferredSize = new Size(pw + 320, Math.Max(ph, 150) + 40);
    }

    public void View(string path, ContextObject context)
    {
        _panel = new BlendViewerPanel(_image, path, _hasPreview);

        context.ViewerContent = _panel;
        // The filename is shown in the panel's metadata column, so leave the title bar
        // empty rather than repeating it.
        context.Title = string.Empty;
        context.IsBusy = false;
    }

    public void Cleanup()
    {
        GC.SuppressFinalize(this);

        _panel = null;
        _image = null;
    }

    /// <summary>
    /// The file's associated shell icon, rendered as a frozen <see cref="BitmapSource"/>.
    /// For a <c>.blend</c> on a machine with Blender installed this is the Blender logo.
    /// </summary>
    private static BitmapSource GetFallbackIcon(string path)
    {
        try
        {
            using var icon = WindowsThumbnailProvider.GetThumbnail(
                path, 256, 256, ThumbnailOptions.IconOnly);

            var bs = icon?.ToBitmapSource();
            if (bs != null && bs.CanFreeze)
                bs.Freeze();
            return bs;
        }
        catch
        {
            return null;
        }
    }
}
