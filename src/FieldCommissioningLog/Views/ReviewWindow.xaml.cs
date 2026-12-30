using System.Windows;
using System.Windows.Controls;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Views
{
    /// <summary>独立复核对话框（通过/不通过 + 说明 + 补录标记）。</summary>
    public partial class ReviewWindow : Window
    {
        public string ResultValue { get; private set; }
        public string Remark { get; private set; }
        public bool IsBackfill { get; private set; }

        public ReviewWindow(TaskItem item)
        {
            InitializeComponent();
            ItemText.Text = "检查项：" + item.CheckCode + " · " + item.ItemName + "（当前状态：" + ItemStatus.Display(item.CurrentStatus) + "）";
            ResultCombo.SelectedIndex = 0;
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            var ci = ResultCombo.SelectedItem as ComboBoxItem;
            ResultValue = ci != null && ci.Tag is string ? (string)ci.Tag : ReviewResults.Pass;
            Remark = (RemarkBox.Text ?? string.Empty).Trim();
            IsBackfill = BackfillCheck.IsChecked == true;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
