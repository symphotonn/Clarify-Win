using System;
using System.Globalization;
using System.Windows.Data;
using Clarify.Windows.Models;

namespace Clarify.Windows.Resources;

/// <summary>Displays a <see cref="ModeLength"/> value in the current UI language for the Modes editor
/// combo. The combo still binds to the enum value; only the shown label is localized.</summary>
public sealed class ModeLengthDisplayConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
        value is ModeLength length ? Strings.ModeLengthLabel(length) : value?.ToString() ?? string.Empty;

    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
        Binding.DoNothing;
}
