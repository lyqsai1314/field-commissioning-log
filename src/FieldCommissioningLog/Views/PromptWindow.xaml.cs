using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FieldCommissioningLog.Views
{
    /// <summary>通用单输入框对话框（处理过程、撤销原因、关闭说明等）。</summary>
    public partial class PromptWindow : Window
    {
        private readonly bool _multiline;
        private readonly bool _required;

        public string Value
        {
            get { return (InputBox.Text ?? string.Empty).Trim(); }
        }

        private PromptWindow(string title, string prompt, string initial, bool multiline, bool required)
        {
            InitializeComponent();
            Title = title;
            PromptText.Text = prompt;
            _multiline = multiline;
            _required = required;
            InputBox.Text = initial ?? string.Empty;
            if (multiline)
            {
                InputBox.AcceptsReturn = true;
                InputBox.TextWrapping = TextWrapping.Wrap;
                InputBox.VerticalContentAlignment = VerticalAlignment.Top;
                InputBox.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                InputBox.Height = 110;
            }
            Loaded += delegate
            {
                InputBox.Focus();
                InputBox.CaretIndex = InputBox.Text.Length;
            };
        }

        public static string Show(Window owner, string title, string prompt, string initial = null,
            bool multiline = false, bool required = true)
        {
            var w = new PromptWindow(title, prompt, initial ?? string.Empty, multiline, required) { Owner = owner };
            return w.ShowDialog() == true ? w.Value : null;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            if (_required && Value.Length == 0)
            {
                Msg.Text = "此项为必填，请填写后再确定。";
                return;
            }
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
