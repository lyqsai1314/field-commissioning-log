using System;
using System.Windows;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// §7.5 个人修订/补充检查条目（字段 + 原因 + 可选补充说明）。
    /// 保存时由 ExecutionService 新增 item_changes 个人变更/补充记录、新版本与修改事件；来源基线不改写。
    /// </summary>
    public partial class ItemEditWindow : Window
    {
        public ItemEditFields Fields { get; private set; }
        public string Reason { get; private set; }
        private readonly TaskItem _orig;

        public ItemEditWindow(TaskItem item, string originText = null, int changeCount = 0)
        {
            InitializeComponent();
            _orig = item;
            CodeBox.Text = item.CheckCode ?? string.Empty;
            NameBox.Text = item.ItemName ?? string.Empty;
            CategoryBox.Text = item.Category ?? string.Empty;
            PostBox.Text = item.Post ?? string.Empty;
            StandardBox.Text = item.CheckStandard ?? string.Empty;
            DefaultRemarkBox.Text = item.DefaultRemark ?? string.Empty;
            SortBox.Text = item.SortOrder.ToString();
            RequiredCheck.IsChecked = item.IsRequired;
            OriginHint.Text = (string.IsNullOrEmpty(originText) ? "（无基线记录）" : originText)
                              + (changeCount > 0 ? "\n已有个人变更/补充记录 " + changeCount + " 条，本次保存将追加第 " + (changeCount + 1) + " 条。" : string.Empty)
                              + (item.Source == ItemSources.Excel
                                  ? "\n导入条目的来源内容只读：本次修改保存为你的个人修订，仅影响本人生效视图，不改写来源原文。"
                                  : string.Empty);
            Loaded += delegate { NameBox.Focus(); };
        }

        private void ExtraToggle_Click(object sender, RoutedEventArgs e)
        {
            bool expand = ExtraPanel.Visibility != Visibility.Visible;
            ExtraPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            ExtraHint.Text = expand ? "点击收起" : "点击展开";
            ExtraChevron.RenderTransform = new System.Windows.Media.RotateTransform(expand ? 0 : -90);
            e.Handled = true;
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
            string category = (CategoryBox.Text ?? string.Empty).Trim();
            string post = (PostBox.Text ?? string.Empty).Trim();
            string standard = (StandardBox.Text ?? string.Empty).Trim();
            string defaultRemark = (DefaultRemarkBox.Text ?? string.Empty).Trim();
            bool required = RequiredCheck.IsChecked == true;
            string supplement = (SupplementBox.Text ?? string.Empty).Trim();
            string reason = (ReasonBox.Text ?? string.Empty).Trim();

            bool fieldChanged = !string.Equals(code, _orig.CheckCode ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(name, _orig.ItemName ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(category, _orig.Category ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(post, _orig.Post ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(standard, _orig.CheckStandard ?? string.Empty, StringComparison.Ordinal)
                || !string.Equals(defaultRemark, _orig.DefaultRemark ?? string.Empty, StringComparison.Ordinal)
                || required != _orig.IsRequired
                || sort != _orig.SortOrder;
            if (!fieldChanged && supplement.Length == 0)
            {
                Msg.Text = "未修改任何字段，请填写个人补充说明后再保存。";
                SupplementBox.Focus();
                return;
            }
            Fields = new ItemEditFields
            {
                CheckCode = code,
                ItemName = name,
                Category = category,
                Post = post,
                CheckStandard = standard,
                DefaultRemark = defaultRemark,
                SortOrder = sort,
                IsRequired = required,
                Supplement = supplement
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
