using System;
using System.Globalization;
using System.Windows.Data;
using JwHapticMapper.Config;
using JwHapticMapper.UI.ViewModels;
namespace JwHapticMapper.UI;
public sealed class TriggerLabelConverter : IValueConverter
{
    public object Convert(object value, Type type, object parameter, CultureInfo culture) => value is TriggerType t ? InputLabels.Name(t) : value;
    public object ConvertBack(object value, Type type, object parameter, CultureInfo culture) => throw new NotSupportedException();
}
