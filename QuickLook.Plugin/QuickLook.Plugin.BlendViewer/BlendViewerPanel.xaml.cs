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
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace QuickLook.Plugin.BlendViewer;

public partial class BlendViewerPanel : UserControl
{
    public BlendViewerPanel(BitmapSource image, string path, bool hasPreview)
    {
        InitializeComponent();

        PreviewImage.Source = image;
        FileNameText.Text = Path.GetFileName(path);

        // "Last modified …" — reuses the main app's existing InfoPanel label, so no new
        // strings are introduced (the plugin stays translation-free).
        try
        {
            var modified = File.GetLastWriteTime(path);
            ModifiedText.Text = string.Format(
                TranslationHelper.Get("InfoPanel_LastModified"),
                modified.ToString(CultureInfo.CurrentCulture));
        }
        catch
        {
            ModifiedText.Visibility = Visibility.Collapsed;
        }

        try
        {
            SizeText.Text = new FileInfo(path).Length.ToPrettySize(2);
        }
        catch
        {
            SizeText.Visibility = Visibility.Collapsed;
        }

        // The native resolution of the embedded preview (hidden for the icon fallback).
        if (hasPreview && image != null)
            ResolutionText.Text = $"{image.PixelWidth} × {image.PixelHeight}";
        else
            ResolutionText.Visibility = Visibility.Collapsed;
    }
}
