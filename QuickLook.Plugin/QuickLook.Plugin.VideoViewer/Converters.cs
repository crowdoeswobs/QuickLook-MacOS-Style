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

using QuickLook.Common.Controls;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace QuickLook.Plugin.VideoViewer;

public sealed class TimeTickToShortStringConverter : DependencyObject, IValueConverter
{
    /// <summary>
    /// Formats a duration without padding the leading unit: "4:21", "0:07", "1:04:21".
    /// Minutes keep no leading zero (unless hours are shown); seconds are always two digits.
    /// </summary>
    public static string FormatShort(TimeSpan v)
    {
        if (v < TimeSpan.Zero)
            v = TimeSpan.Zero;

        var hours = (int)v.TotalHours;
        return hours > 0
            ? $"{hours}:{v.Minutes:D2}:{v.Seconds:D2}"
            : $"{v.Minutes}:{v.Seconds:D2}";
    }

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value == null)
            return "0:00";

        return FormatShort(TimeSpan.FromTicks((long)value));
    }

    object IValueConverter.ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

/// <summary>
/// Produces the remaining ("t-minus") time from [duration, position], e.g. "-1:30".
/// </summary>
public sealed class RemainingTimeConverter : DependencyObject, IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values == null || values.Length < 2 || values[0] == null || values[1] == null)
            return "-0:00";

        try
        {
            var duration = TimeSpan.FromTicks((long)values[0]);
            var position = TimeSpan.FromTicks((long)values[1]);
            var remaining = duration - position;
            return "-" + TimeTickToShortStringConverter.FormatShort(remaining);
        }
        catch
        {
            return "-0:00";
        }
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class VolumeToIconConverter : DependencyObject, IValueConverter
{
    private static readonly string[] Volumes = [FontSymbols.Mute, FontSymbols.Volume1, FontSymbols.Volume2, FontSymbols.Volume3];

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is double v)
        {
            // Clump to range [0, 1]
            v = Math.Max(0d, Math.Min(v, 1d));

            if (v < 0.01d) return Volumes[0];

            return Volumes[1 + (int)(v / 0.34d)];
        }

        return Volumes[0];
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

/// <summary>
/// Returns half of the incoming width (the control container's width), clamped to a minimum
/// so the centered playbar never crunches on a small window, and never wider than the container.
/// ConverterParameter overrides the minimum (defaults to 400).
/// </summary>
public sealed class HalfWidthWithMinConverter : DependencyObject, IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is double w && !double.IsNaN(w) && w > 0d)
        {
            var min = 400d;
            if (parameter is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p))
                min = p;

            var half = Math.Max(min, w * 0.5d);
            return Math.Min(half, w); // never exceed the container on a tiny window
        }

        return double.NaN; // Auto width until the container has a real size
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

/// <summary>
/// Top-right volume pill margin. In fullscreen the content fills to the very top, so the pill is
/// pushed down to clear the window's floating close/fullscreen buttons; otherwise it sits at its
/// normal spot just below the (windowed) toolbar.
/// </summary>
public sealed class FullScreenToVolumeMarginConverter : DependencyObject, IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var fullscreen = value is bool b && b;
        // Fullscreen: equal top/side padding, large enough to clear the window's close/fullscreen
        // buttons (so it can't shrink much). Windowed: a small, symmetric gap from the corner.
        return fullscreen ? new Thickness(0, 28, 28, 0) : new Thickness(0, 12, 12, 0);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}

public sealed class CoverArtConverter : IValueConverter
{
    private static readonly BitmapImage emptyImage =
        new(new Uri("pack://application:,,,/QuickLook.Plugin.VideoViewer;component/Resources/empty.png", UriKind.Absolute));

    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        return value ?? emptyImage;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
