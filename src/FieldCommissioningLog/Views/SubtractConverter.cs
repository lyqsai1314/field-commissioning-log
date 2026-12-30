using System;
using System.Globalization;
using System.Windows.Data;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 把遮罩层高度减去固定边距，得到居中弹框卡片的可用最大高度。
    /// 由绑定 + 布局引擎驱动，避免在 Visibility 刚切换时读到旧的 ActualHeight 导致弹框被裁切。
    /// </summary>
    public sealed class SubtractConverter : IValueConverter
    {
        public double Amount { get; set; }
        public double Minimum { get; set; }

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            double h;
            if (!(value is double)) return double.PositiveInfinity;
            h = (double)value;
            if (double.IsNaN(h) || h <= 0) return double.PositiveInfinity;
            double result = h - Amount;
            if (result < Minimum) result = Minimum;
            return result;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
