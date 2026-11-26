using System.Globalization;
using Avalonia.Data.Converters;

namespace UmlModeler.Core;

/// <summary>Felsorolási értékek magyar megjelenítése a legördülő listákban (Avalonia-változat).</summary>
public class EnumDisplayConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        UmlFormat.Display(value);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
