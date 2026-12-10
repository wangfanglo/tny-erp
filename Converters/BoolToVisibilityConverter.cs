using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Data;

namespace TNYERP.Converters
{
    /// <summary>bool → Visibility；Invert=true 时取反。</summary>
    public sealed class BoolToVisibilityConverter : IValueConverter
    {
        public bool Invert { get; set; }

        public object Convert(object value, Type targetType, object parameter, string language)
        {
            bool visible = value is bool flag && flag;
            if (Invert) visible = !visible;
            return visible ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(object value, Type targetType, object parameter, string language)
        {
            bool visible = value is Visibility visibility && visibility == Visibility.Visible;
            return Invert ? !visible : visible;
        }
    }
}
