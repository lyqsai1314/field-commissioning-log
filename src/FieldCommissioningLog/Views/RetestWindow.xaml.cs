using System.Windows;

namespace FieldCommissioningLog.Views
{
    /// <summary>记录复测对话框。</summary>
    public partial class RetestWindow : Window
    {
        public string RetestBy { get; private set; }
        public string Result { get; private set; }
        public string Detail { get; private set; }

        public RetestWindow(string defaultRetestBy)
        {
            InitializeComponent();
            ByBox.Text = defaultRetestBy ?? string.Empty;
            Loaded += delegate { ResultBox.Focus(); };
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            string by = (ByBox.Text ?? string.Empty).Trim();
            string result = (ResultBox.Text ?? string.Empty).Trim();
            if (by.Length == 0) { Msg.Text = "请填写复测人。"; ByBox.Focus(); return; }
            if (result.Length == 0) { Msg.Text = "请填写复测结果。"; ResultBox.Focus(); return; }
            RetestBy = by;
            Result = result;
            Detail = (DetailBox.Text ?? string.Empty).Trim();
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
