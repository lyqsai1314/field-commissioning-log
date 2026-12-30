using System;
using System.Windows;
using System.Windows.Media;

namespace FieldCommissioningLog.Views
{
    /// <summary>统一风格的消息/确认对话框（由 DialogService 调用；业务页面不得直接 new 或使用系统 MessageBox）。</summary>
    public partial class MessageDialog : Window
    {
        public MessageDialog()
        {
            InitializeComponent();
            Loaded += OnLoaded;
        }

        public void Configure(string title, string message, DialogTone tone, string okText, string cancelText, bool danger)
        {
            Title = string.IsNullOrEmpty(title) ? "提示" : title;
            TitleText.Text = Title;
            MessageText.Text = message ?? string.Empty;
            CopyBtn.Visibility = (message != null && (message.Length > 80 || message.IndexOf('\n') >= 0))
                ? Visibility.Visible : Visibility.Collapsed;

            string glyph;
            Brush fg;
            Brush bg;
            switch (tone)
            {
                case DialogTone.Success:
                    glyph = "✓"; fg = Res("BrushSuccess"); bg = Res("BrushSuccessBg"); break;
                case DialogTone.Warning:
                    glyph = "!"; fg = Res("BrushWarning"); bg = Res("BrushWarningBg"); break;
                case DialogTone.Error:
                    glyph = "✕"; fg = Res("BrushDanger"); bg = Res("BrushDangerBg"); break;
                case DialogTone.Question:
                    glyph = "?"; fg = Res("BrushAccent"); bg = Res("BrushAccentSoft"); break;
                default:
                    glyph = "i"; fg = Res("BrushAccent"); bg = Res("BrushAccentSoft"); break;
            }
            IconGlyph.Text = glyph;
            IconGlyph.Foreground = fg;
            IconBadge.Background = bg;

            OkBtn.Content = string.IsNullOrEmpty(okText) ? "确定" : okText;
            OkBtn.Style = (Style)FindResource(danger ? "BtnDanger" : "BtnPrimary");
            OkBtn.Margin = new Thickness(0);
            if (string.IsNullOrEmpty(cancelText))
            {
                CancelBtn.Visibility = Visibility.Collapsed;
            }
            else
            {
                CancelBtn.Content = cancelText;
                CancelBtn.Visibility = Visibility.Visible;
                CancelBtn.Margin = new Thickness(0, 0, 8, 0);
            }
            _focusCancel = danger && !string.IsNullOrEmpty(cancelText);
        }

        private bool _focusCancel;

        private Brush Res(string key)
        {
            return (Brush)FindResource(key);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            // 危险操作默认聚焦「取消」，避免回车误触；普通提示聚焦主按钮，回车/空格确认，Esc 取消
            if (_focusCancel) CancelBtn.Focus();
            else OkBtn.Focus();
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void Copy_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(MessageText.Text ?? string.Empty);
            }
            catch
            {
                // 剪贴板被其他程序占用时静默忽略；用户可手动选择文本
            }
        }
    }
}
