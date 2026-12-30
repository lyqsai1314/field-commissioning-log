using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Views
{
    /// <summary>登记问题对话框：标题、可选关联检查项、负责人、描述。</summary>
    public partial class IssueCreateWindow : Window
    {
        public string IssueTitle { get; private set; }
        public string Description { get; private set; }
        public string IssueOwner { get; private set; }
        public string TaskItemId { get; private set; }

        public IssueCreateWindow(IEnumerable<TaskItem> activeItems, string currentUserName)
        {
            InitializeComponent();
            FoundByBox.Text = currentUserName ?? string.Empty;
            ItemCombo.Items.Add(new ComboBoxItem { Content = "（不关联检查项）", Tag = string.Empty });
            if (activeItems != null)
            {
                foreach (var it in activeItems)
                {
                    ItemCombo.Items.Add(new ComboBoxItem { Content = it.CheckCode + " · " + it.ItemName, Tag = it.TaskItemId });
                }
            }
            ItemCombo.SelectedIndex = 0;
            Loaded += delegate { TitleBox.Focus(); };
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            string title = (TitleBox.Text ?? string.Empty).Trim();
            if (title.Length == 0)
            {
                Msg.Text = "请填写问题标题。";
                TitleBox.Focus();
                return;
            }
            var ci = ItemCombo.SelectedItem as ComboBoxItem;
            IssueTitle = title;
            Description = (DescBox.Text ?? string.Empty).Trim();
            IssueOwner = (OwnerBox.Text ?? string.Empty).Trim();
            TaskItemId = ci != null && ci.Tag is string ? (string)ci.Tag : string.Empty;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
