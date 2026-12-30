using System;
using System.Windows;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Views
{
    /// <summary>编辑检查条目（字段 + 修改原因）；保存时由 ExecutionService 生成新版本与修改事件。</summary>
    public partial class ItemEditWindow : Window
    {
        public ItemEditFields Fields { get; private set; }
        public string Reason { get; private set; }

        public ItemEditWindow(TaskItem item)
        {
            InitializeComponent();
            CodeBox.Text = item.CheckCode ?? string.Empty;
            NameBox.Text = item.ItemName ?? string.Empty;
            CategoryBox.Text = item.Category ?? string.Empty;
            PostBox.Text = item.Post ?? string.Empty;
            StandardBox.Text = item.CheckStandard ?? string.Empty;
            DefaultRemarkBox.Text = item.DefaultRemark ?? string.Empty;
            SortBox.Text = item.SortOrder.ToString();
            RequiredCheck.IsChecked = item.IsRequired;
            Loaded += delegate { ReasonBox.Focus(); };
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            string code = (CodeBox.Text ?? string.Empty).Trim();
            string name = (NameBox.Text ?? string.Empty).Trim();
            if (code.Length == 0) { Msg.Text = "检查编号不能为空。"; CodeBox.Focus(); return; }
            if (name.Length == 0) { Msg.Text = "检查项目名称不能为空。"; NameBox.Focus(); return; }
            int sort;
            if (!int.TryParse((SortBox.Text ?? string.Empty).Trim(), out sort))
            {
                Msg.Text = "排序号必须是整数。";
                SortBox.Focus();
                return;
            }
            string reason = (ReasonBox.Text ?? string.Empty).Trim();
            if (reason.Length == 0)
            {
                Msg.Text = "请填写修改原因（将写入事件与审计记录）。";
                ReasonBox.Focus();
                return;
            }
            Fields = new ItemEditFields
            {
                CheckCode = code,
                ItemName = name,
                Category = (CategoryBox.Text ?? string.Empty).Trim(),
                Post = (PostBox.Text ?? string.Empty).Trim(),
                CheckStandard = (StandardBox.Text ?? string.Empty).Trim(),
                DefaultRemark = (DefaultRemarkBox.Text ?? string.Empty).Trim(),
                SortOrder = sort,
                IsRequired = RequiredCheck.IsChecked == true
            };
            Reason = reason;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
