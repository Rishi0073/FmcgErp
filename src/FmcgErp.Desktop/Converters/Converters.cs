using System.Globalization;
using System.Windows;
using System.Windows.Data;
using FmcgErp.Core.Catalog;
using FmcgErp.Domain;

namespace FmcgErp.Desktop.Converters;

/// <summary>
/// Picks the price a <see cref="ProductLookup"/> tile or search result should show right now —
/// Retail, Wholesale or Feriwala — from whichever type is currently selected on the bill.
/// A <see cref="MultiBinding"/> re-evaluates this the instant the type changes, so every tile
/// on screen updates together rather than only the next one added.
/// </summary>
public class ProductTilePriceConverter : IMultiValueConverter
{
    public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
    {
        if (values is not [ProductLookup product, PriceTier tier]) return "";

        var price = tier switch
        {
            PriceTier.Wholesale => product.WholesalePrice,
            PriceTier.Feriwala => product.FeriwalaPrice,
            _ => product.RetailPrice,
        };

        return $"₹ {price:N2}";
    }

    public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public class BoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is Visibility.Visible;
}

public class InverseBoolToVisibilityConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is true ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is not Visibility.Visible;
}

/// <summary>Hides an element when the bound value is null, empty, or zero.</summary>
public class NullToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        var hasValue = value switch
        {
            null => false,
            string s => !string.IsNullOrWhiteSpace(s),
            decimal d => d != 0m,
            int i => i != 0,
            _ => true,
        };

        return hasValue ? Visibility.Visible : Visibility.Collapsed;
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Shows an element only while the bound string is empty — used for the search box placeholder,
/// which WPF's TextBox has no native support for.
/// </summary>
public class EmptyToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        string.IsNullOrEmpty(value as string) ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Shows an element only when a count is zero — for "nothing here yet" messages.</summary>
public class ZeroToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture) =>
        value is int and 0 ? Visibility.Visible : Visibility.Collapsed;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Picks between two brushes/values by a boolean, e.g. "True|False" in the parameter.</summary>
public class BoolToBrushConverter : IValueConverter
{
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        var keys = (parameter as string)?.Split('|');
        if (keys is not { Length: 2 }) return null;

        var key = value is true ? keys[0] : keys[1];
        return Application.Current.TryFindResource(key);
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>Compares the bound enum against the parameter — used to light up the active nav item.</summary>
public class EnumEqualsConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value?.ToString() == parameter?.ToString();

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// Every timestamp in the database is UTC; this renders it the way the person at the counter
/// actually experienced it. The parameter is a standard .NET date format string, e.g. "dd MMM yyyy".
/// </summary>
public class UtcToLocalStringConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is DateTime dt
            ? DateTime.SpecifyKind(dt, DateTimeKind.Utc).ToLocalTime().ToString((string?)parameter ?? "g", culture)
            : "";

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public class LocalizedProductNameConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not ProductLookup p) return "";

        return FmcgErp.Desktop.Localization.Tr.Instance.CurrentLanguage switch
        {
            FmcgErp.Desktop.Services.DisplayLanguage.Tamil => string.IsNullOrWhiteSpace(p.NameTamil) ? p.Name : p.NameTamil,
            FmcgErp.Desktop.Services.DisplayLanguage.Hindi => string.IsNullOrWhiteSpace(p.NameHindi) ? p.Name : p.NameHindi,
            _ => p.Name
        };
    }

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
