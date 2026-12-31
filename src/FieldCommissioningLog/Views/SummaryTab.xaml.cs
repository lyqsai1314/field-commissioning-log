using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 现场执行汇总页签（信息分级版）：
    /// 一级 = 完成 / 未完成 / 异常 / 总项 大数字（可点击按状态筛选）+ 状态分布条 + 待处理项目列表（点击直达检查项）；
    /// 二级 = 问题 / 软件更新 / 附件数量与不适用 / 未记录计数；
    /// 三级（默认收起）= 按检测大类统计表 + 统计口径说明。
    /// 统计口径由 SummaryCalculator 统一提供，界面与导出共用同一计算结果。
    /// </summary>
    public partial class SummaryTab : UserControl, ITaskTab
    {
        /// <summary>待处理项目行（异常 / 未完成）。</summary>
        public sealed class PendingItemRow
        {
            public string TaskItemId { get; set; }
            public string CheckCode { get; set; }
            public string ItemName { get; set; }
            public string StatusText { get; set; }
            public Brush StatusFg { get; set; }
            public Brush StatusBg { get; set; }
            public string Remark { get; set; }
            public Visibility RemarkVisibility { get { return string.IsNullOrEmpty(Remark) ? Visibility.Collapsed : Visibility.Visible; } }
        }

        private WorkContext _ctx;
        private ExecutionSummary _summary;
        private bool _suppress;

        /// <summary>用户点击某个检测大类，请求跳转到检查清单并按该大类筛选（空字符串表示“未分类”）。</summary>
        public event Action<string> CategoryRequested;

        /// <summary>用户点击某条待处理项目，请求跳转到检查清单并打开该条目详情。</summary>
        public event Action<string> ItemRequested;

        /// <summary>用户点击统计大数字（完成/未完成/异常/全部），请求跳转到检查清单并按该状态筛选。</summary>
        public event Action<string> StatusRequested;

        public SummaryTab()
        {
            InitializeComponent();
        }

        public void Initialize(WorkContext ctx)
        {
            _ctx = ctx;
        }

        private Window Owner { get { return Window.GetWindow(this); } }

        private void Toast(string text, bool error = false)
        {
            var mw = Owner as MainWindow;
            if (mw != null) mw.ShowToast(text, error);
        }

        public void Reload()
        {
            if (_ctx == null || _ctx.Task == null || _ctx.Svc == null)
            {
                _summary = null;
                _suppress = true;
                CategoryGrid.ItemsSource = null;
                _suppress = false;
                SubTitle.Text = string.Empty;
                OverviewLine.Text = string.Empty;
                EmptyHint.Visibility = Visibility.Collapsed;
                PendingList.ItemsSource = null;
                PendingEmpty.Visibility = Visibility.Visible;
                MineDoneText.Text = MineNotDoneText.Text = MineAbnormalText.Text = MineTotalText.Text = "—";
                RateText.Text = string.Empty;
                LegendPanel.Children.Clear();
                SegDone.Width = SegNotDone.Width = SegAbnormal.Width = SegNA.Width = SegUnrec.Width = new GridLength(1, GridUnitType.Star);
                return;}
            var s = _ctx.Svc.Summary.Build(_ctx.Task.TaskId, _ctx.User.UserId);
            _summary = s;
            SubTitle.Text = s.Task.TaskNo + " · " + s.Task.TaskName;

            // 一级：大数字 + 完成率进度条
            MineDoneText.Text = s.Completed.ToString();
            MineNotDoneText.Text = s.NotCompleted.ToString();
            MineAbnormalText.Text = s.Abnormal.ToString();
            MineTotalText.Text = s.ActiveCount.ToString();
            double active = s.ActiveCount;
            double rate = active > 0 ? s.Completed * 100.0 / active : 0;
            int rateRound = (int)Math.Round(rate);
            RateText.Text = active > 0 ? "完成率 " + rateRound.ToString("0.#") + "%（完成 " + s.Completed + " / " + s.ActiveCount + " 项）· 点击图例可按状态查看清单" : "—";
            // 状态分布条：宽度严格对应各状态数量占比（极小占比由图例呈现计数，不放大约束）
            SegDone.Width = new GridLength(active > 0 ? s.Completed * 100.0 / active : 0, GridUnitType.Star);
            SegNotDone.Width = new GridLength(active > 0 ? s.NotCompleted * 100.0 / active : 0, GridUnitType.Star);
            SegAbnormal.Width = new GridLength(active > 0 ? s.Abnormal * 100.0 / active : 0, GridUnitType.Star);
            SegNA.Width = new GridLength(active > 0 ? s.NotApplicable * 100.0 / active : 0, GridUnitType.Star);
            SegUnrec.Width = new GridLength(active > 0 ? s.Unrecorded * 100.0 / active : 0, GridUnitType.Star);
            BuildLegend(s, active);

            // 二级：本任务记录（任务级共享数据，与上方“我的执行情况”口径不同）
            var extra = new List<string>();
            extra.Add("问题 " + s.IssueTotal + " 条（待处理 " + s.IssueOpen + "）");
            extra.Add("软件更新 " + s.UpdateCount + " 条");
            extra.Add("附件 " + s.AttachmentCount + " 个");
            if (s.VoidedCount > 0) extra.Add("已撤销 " + s.VoidedCount + " 条（不计入统计）");
            OverviewLine.Text = "本任务记录：" + string.Join("　·　", extra);

            // 一级：待处理项目（异常优先，其次未完成；内容取本人有效视图）
            PendingList.ItemsSource = BuildPendingRows(s.Task.TaskId, s.ScopeUserId);
            PendingEmpty.Visibility = PendingList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            // 三级：分类统计（默认收起）
            _suppress = true;
            CategoryGrid.ItemsSource = s.Categories;
            CategoryGrid.SelectedItem = null;
            _suppress = false;
            EmptyHint.Visibility = s.Categories.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>构建待处理项目列表：本人有效视图中状态为异常 / 未完成的条目（异常在前，其余按清单顺序）。</summary>
        private List<PendingItemRow> BuildPendingRows(string taskId, string userId)
        {
            var svc = _ctx.Svc;
            var items = svc.Tasks.ListItems(taskId).Where(i => i.IsActive);
            var changes = svc.Tasks.ListItemChanges(taskId);
            var statuses = svc.Tasks.GetUserItemStatuses(taskId, userId);
            var changesByItem = new Dictionary<string, List<ItemChangeRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in changes)
            {
                List<ItemChangeRecord> list;
                if (!changesByItem.TryGetValue(c.TaskItemId, out list)) { list = new List<ItemChangeRecord>(); changesByItem[c.TaskItemId] = list; }
                list.Add(c);
            }

            var rows = new List<PendingItemRow>();
            foreach (var it in items)
            {
                UserItemStatus us;
                statuses.TryGetValue(it.TaskItemId, out us);
                string status = us == null ? null : us.Status;
                if (status != ItemStatus.Abnormal && status != ItemStatus.NotCompleted) continue;
                var eff = ItemContentResolver.Effective(it, changesByItem.TryGetValue(it.TaskItemId, out var ch) ? ch : null, userId);
                rows.Add(new PendingItemRow
                {
                    TaskItemId = it.TaskItemId,
                    CheckCode = eff.CheckCode,
                    ItemName = eff.ItemName,
                    StatusText = ItemStatus.Display(status),
                    StatusFg = status == ItemStatus.Abnormal ? UiBrushes.DangerFg : UiBrushes.WarningFg,
                    StatusBg = status == ItemStatus.Abnormal ? UiBrushes.DangerBg : UiBrushes.WarningBg,
                    Remark = us.Remark ?? string.Empty
                });
            }
            return rows
                .OrderByDescending(r => r.StatusText == ItemStatus.Display(ItemStatus.Abnormal))
                .ToList();
        }

        private void PendingList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var row = PendingList.SelectedItem as PendingItemRow;
            if (row == null) return;
            _suppress = true;
            PendingList.SelectedItem = null;
            _suppress = false;
            if (ItemRequested != null) ItemRequested(row.TaskItemId);
        }

        /// <summary>构建状态图例：色点 + 计数，全部可点击（完成/未完成/异常/不适用/未记录 → 检查清单按状态筛选）。</summary>
        private void BuildLegend(ExecutionSummary s, double active)
        {
            LegendPanel.Children.Clear();
            AddLegendItem("完成", s.Completed, "BrushSuccess", s.Completed > 0 ? "Completed" : null, active);
            AddLegendItem("未完成", s.NotCompleted, "BrushWarning", s.NotCompleted > 0 ? "NotCompleted" : null, active);
            AddLegendItem("异常", s.Abnormal, "BrushDanger", s.Abnormal > 0 ? "Abnormal" : null, active);
            AddLegendItem("不适用", s.NotApplicable, "BrushTextMuted", s.NotApplicable > 0 ? "NotApplicable" : null, active);
            AddLegendItem("未记录", s.Unrecorded, "BrushSurfaceAlt", s.Unrecorded > 0 ? "NONE" : null, active);
        }

        private void AddLegendItem(string label, int count, string brushKey, string filterTag, double active)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2) };
            if (!string.IsNullOrEmpty(filterTag) && StatusRequested != null)
            {
                item.Cursor = System.Windows.Input.Cursors.Hand;
                item.Background = Brushes.Transparent;
                item.Tag = filterTag;
                item.MouseLeftButtonDown += Legend_Click;
                ToolTipService.SetToolTip(item, "点击查看全部" + label + "项目");
            }
            var dot = new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(3),
                Background = TryFindResource(brushKey) as Brush ?? Brushes.Gray,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = brushKey == "BrushTextMuted" ? 0.35 : 1
            };
            var text = new TextBlock
            {
                Text = " " + label + " " + count,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = TryFindResource("BrushTextSecondary") as Brush ?? Brushes.DimGray
            };
            item.Children.Add(dot);
            item.Children.Add(text);
            LegendPanel.Children.Add(item);
        }

        /// <summary>点击图例项：按对应状态筛选检查清单。</summary>
        private void Legend_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (StatusRequested == null) return;
            string tag = (sender as FrameworkElement)?.Tag as string;
            if (!string.IsNullOrEmpty(tag)) StatusRequested(tag);
        }

        /// <summary>点击统计大数字：完成/未完成/异常/全部 → 跳转检查清单并按对应状态筛选。</summary>
        private void StatBig_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (StatusRequested == null) return;
            string tag = (sender as FrameworkElement)?.Tag as string;
            if (!string.IsNullOrEmpty(tag)) StatusRequested(tag);
        }

        private void CategoryToggle_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            bool expand = CategoryPanel.Visibility != Visibility.Visible;
            CategoryPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            CategoryToggleHint.Text = expand ? "点击收起" : "点击展开";
            CategoryChevron.RenderTransform = new System.Windows.Media.RotateTransform(expand ? 0 : -90);
            e.Handled = true;
        }

        private void CategoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var row = CategoryGrid.SelectedItem as CategorySummaryRow;
            if (row == null) return;
            _suppress = true;
            CategoryGrid.SelectedItem = null;
            _suppress = false;
            string cat = row.Category == SummaryCalculator.Uncategorized ? string.Empty : row.Category;
            if (CategoryRequested != null) CategoryRequested(cat);
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null || _ctx.User == null) return;
            var dlg = new SaveFileDialog
            {
                Title = "导出执行汇总 XLSX",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                FileName = SafeName(_ctx.Task.TaskNo) + "_现场执行汇总_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx",
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dlg.ShowDialog(Owner) != true) return;
            try
            {
                string path = _ctx.Svc.ExcelExport.ExportExecutionSummaryXlsx(_ctx.Task.TaskId, _ctx.User, dlg.FileName);
                Toast("执行汇总已导出：" + System.IO.Path.GetFileName(path));
                if (DialogService.Confirm(Owner, "导出完成", "执行汇总已导出：\n" + path + "\n\n是否打开所在文件夹？", "打开文件夹", "关闭"))
                    OpenFolder(System.IO.Path.GetDirectoryName(path));
            }
            catch (Exception ex)
            {
                LogService.Error("导出执行汇总失败", ex);
                DialogService.Warn(Owner, "导出执行汇总", "导出失败：" + ex.Message);
            }
        }

        private void OpenFolder(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) return;
                System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex)
            {
                LogService.Error("打开导出目录失败", ex);
                Toast("打开目录失败：" + ex.Message, true);
            }
        }

        private static string SafeName(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "任务";
            foreach (var ch in System.IO.Path.GetInvalidFileNameChars()) s = s.Replace(ch, '_');
            return s.Trim();
        }
    }
}
