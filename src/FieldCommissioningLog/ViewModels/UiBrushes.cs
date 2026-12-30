using System;
using System.Windows.Media;

namespace FieldCommissioningLog.ViewModels
{
    /// <summary>界面配色（与 Resources/Tokens.xaml 的设计 Token 保持一致，状态同时使用文字 + 颜色标识）。</summary>
    public static class UiBrushes
    {
        public static readonly Brush Text = Make("#172B4D");
        public static readonly Brush Muted = Make("#64748B");
        public static readonly Brush MutedLight = Make("#94A3B8");
        public static readonly Brush Accent = Make("#2563EB");

        public static readonly Brush SuccessFg = Make("#16A36A");
        public static readonly Brush SuccessBg = Make("#E8F7F0");
        public static readonly Brush WarningFg = Make("#B26A00");
        public static readonly Brush WarningBg = Make("#FEF5E6");
        public static readonly Brush DangerFg = Make("#DC4C4C");
        public static readonly Brush DangerBg = Make("#FDECEC");
        public static readonly Brush NeutralFg = Make("#64748B");
        public static readonly Brush NeutralBg = Make("#F1F5F9");
        public static readonly Brush NotApplicableFg = Make("#4A6B8A");
        public static readonly Brush NotApplicableBg = Make("#EAF2FA");
        public static readonly Brush AnomalyFg = Make("#92400E");
        public static readonly Brush AnomalyBg = Make("#FEF3C7");
        public static readonly Brush MutedBg = Make("#F1F5F9");
        public static readonly Brush DraftFg = Make("#1D4ED8");
        public static readonly Brush DraftBg = Make("#EFF6FF");

        private static Brush Make(string hex)
        {
            var color = (Color)ColorConverter.ConvertFromString(hex);
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }
    }

    public static class StatusPalette
    {
        public static Brush Foreground(string status)
        {
            switch (status)
            {
                case "Completed": return UiBrushes.SuccessFg;
                case "NotCompleted": return UiBrushes.NeutralFg;
                case "Abnormal": return UiBrushes.DangerFg;
                case "NotApplicable": return UiBrushes.NotApplicableFg;
                default: return UiBrushes.MutedLight;
            }
        }

        public static Brush Background(string status)
        {
            switch (status)
            {
                case "Completed": return UiBrushes.SuccessBg;
                case "NotCompleted": return UiBrushes.NeutralBg;
                case "Abnormal": return UiBrushes.DangerBg;
                case "NotApplicable": return UiBrushes.NotApplicableBg;
                default: return UiBrushes.NeutralBg;
            }
        }
    }
}
