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

using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace QuickLook.Converters;

/// <summary>
/// Turns a single source corner radius into a <see cref="CornerRadius"/>, subtracting the gap
/// (passed as ConverterParameter) so an inset element stays concentric with the window edge:
/// inner = outer - gap. Pass gap 0 to get the outer radius itself. This keeps one radius as the
/// source of truth — change it and every corner that binds through this converter follows.
/// </summary>
public sealed class ConcentricRadiusConverter : DependencyObject, IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var outer = value as double? ?? System.Convert.ToDouble(value, CultureInfo.InvariantCulture);

        double gap = 0d;
        if (parameter != null)
            double.TryParse(parameter.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out gap);

        var inner = Math.Max(0d, outer - gap);
        return new CornerRadius(inner);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
    {
        throw new NotImplementedException();
    }
}
