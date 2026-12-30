using System.Windows;

namespace FieldCommissioningLog.Views
{
    /// <summary>现场手动新增临时检查项对话框。</summary>
    public partial class ManualItemWindow : Window
    {
        public string ItemName { get; private set; }
        public string Category { get; private set; }
        public string Post { get; private set; }
        public string CheckStandard { get; private set; }
        public bool IsRequired { get; private set; }
        public string DefaultRemark { get; private set; }
        public string RemarkNote { get; private set; }

        public ManualItemWindow()
        {
            InitializeComponent();
            Loaded += delegate { NameBox.Focus(); };
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            string name = (NameBox.Text ?? string.Empty).Trim();
            if (name.Length == 0)
            {
                Msg.Text = "请填写检查项目名称。";
                NameBox.Focus();
                return;
            }
            ItemName = name;
            Category = (CategoryBox.Text ?? string.Empty).Trim();
            Post = (PostBox.Text ?? string.Empty).Trim();
            CheckStandard = (StandardBox.Text ?? string.Empty).Trim();
            IsRequired = RequiredCheck.IsChecked == true;
            DefaultRemark = (DefaultRemarkBox.Text ?? string.Empty).Trim();
            RemarkNote = (NoteBox.Text ?? string.Empty).Trim();
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
