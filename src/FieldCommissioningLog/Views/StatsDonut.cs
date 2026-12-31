using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using FieldCommissioningLog.ViewModels;

namespace FieldCommissioningLog.Views
{
    /// <summary>环形图分段：值与颜色。</summary>
    public sealed class DonutSegment
    {
        public double Value { get; set; }
        public Brush Brush { get; set; }
    }

    /// <summary>轻量环形统计图（无第三方图表库、离线可用）：支持多分段与中心完成率文字。</summary>
    public sealed class StatsDonut : FrameworkElement
    {
        private IList<DonutSegment> _segments = new List<DonutSegment>();
        private string _centerValue = string.Empty;
        private string _centerLabel = string.Empty;

        public void SetData(IList<DonutSegment> segments, string centerValue, string centerLabel)
        {
            _segments = segments ?? new List<DonutSegment>();
            _centerValue = centerValue ?? string.Empty;
            _centerLabel = centerLabel ?? string.Empty;
            InvalidateVisual();
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            double size = Math.Min(w, h);
            double thickness = Math.Max(10.0, size * 0.13);
            double radius = (size - thickness) / 2.0 - 2.0;
            if (radius <= 0) return;
            var center = new Point(w / 2.0, h / 2.0);

            // 底环
            var trackBrush = new SolidColorBrush(Color.FromRgb(0xE2, 0xE8, 0xF0));
            trackBrush.Freeze();
            dc.DrawEllipse(null, new Pen(trackBrush, thickness), center, radius, radius);

            double total = _segments.Where(s => s != null && s.Value > 0).Sum(s => s.Value);
            if (total > 0)
            {
                double start = -90.0;
                foreach (var seg in _segments)
                {
                    if (seg == null || seg.Value <= 0) continue;
                    double sweep = 360.0 * seg.Value / total;
                    var pen = new Pen(seg.Brush ?? Brushes.Gray, thickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
                    pen.Freeze();
                    if (sweep >= 359.5)
                    {
                        dc.DrawEllipse(null, pen, center, radius, radius);
                    }
                    else
                    {
                        var p0 = PointOnCircle(center, radius, start);
                        var p1 = PointOnCircle(center, radius, start + sweep);
                        var geo = new StreamGeometry();
                        using (var ctx = geo.Open())
                        {
                            ctx.BeginFigure(p0, false, false);
                            ctx.ArcTo(p1, new Size(radius, radius), 0, sweep > 180.0, SweepDirection.Clockwise, true, false);
                        }
                        geo.Freeze();
                        dc.DrawGeometry(null, pen, geo);
                    }
                    start += sweep;
                }
            }

            double dip = 1.0;
            try { dip = VisualTreeHelper.GetDpi(this).PixelsPerDip; } catch { }
            var family = new FontFamily("Microsoft YaHei UI");
            if (!string.IsNullOrEmpty(_centerValue))
            {
                var ft = new FormattedText(_centerValue, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(family, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    Math.Max(16.0, size * 0.20), UiBrushes.Text, dip);
                dc.DrawText(ft, new Point(center.X - ft.Width / 2.0, center.Y - ft.Height / 2.0 - (string.IsNullOrEmpty(_centerLabel) ? 0 : ft.Height * 0.18)));
            }
            if (!string.IsNullOrEmpty(_centerLabel))
            {
                var fl = new FormattedText(_centerLabel, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal),
                    Math.Max(10.0, size * 0.09), UiBrushes.Muted, dip);
                dc.DrawText(fl, new Point(center.X - fl.Width / 2.0, center.Y + (string.IsNullOrEmpty(_centerValue) ? -fl.Height / 2.0 : fl.Height * 0.15)));
            }
        }

        private static Point PointOnCircle(Point center, double radius, double angleDeg)
        {
            double rad = angleDeg * Math.PI / 180.0;
            return new Point(center.X + radius * Math.Cos(rad), center.Y + radius * Math.Sin(rad));
        }
    }
}
