using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 检查清单页签：筛选、四态记录（完成/未完成/异常/不适用）、备注、补做/补录标记、
    /// 手动新增条目、编辑（新版本）、撤销（软撤销）、独立复核；点击条目在居中弹框中查看与记录，
    /// 点击弹框外的遮罩或按 Esc 关闭。草稿严格绑定当前 user_id（自动保存、切换即存）。
    /// </summary>
    public partial class ChecklistTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;
        private List<ItemRow> _allRows = new List<ItemRow>();
        private List<ItemRow> _rows = new List<ItemRow>();
        private HashSet<string> _draftItemIds = new HashSet<string>();
        private HashSet<string> _anomalyItemIds = new HashSet<string>();
        private string _selectedItemId;
        private string _pendingSelectId;
        private string _editorItemId;
        private string _editorTaskId;
        private string _editorStatus;
        private bool _editorDirty;
        private bool _loadingEditor;
        private bool _suppressGridEvent;
        private bool _loadingFilter;
        private Draft _loadedDraft;
        private readonly DispatcherTimer _draftTimer;

        public ChecklistTab()
        {
            InitializeComponent();
            _draftTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            _draftTimer.Tick += delegate { _draftTimer.Stop(); SaveDraftIfDirty(); };

            _loadingFilter = true;
            FilterCategory.Items.Add(new ComboBoxItem { Content = "全部大类", Tag = "__ALL__" });
            FilterCategory.SelectedIndex = 0;

            FilterStatus.Items.Add(new ComboBoxItem { Content = "全部状态", Tag = "ALL" });
            FilterStatus.Items.Add(new ComboBoxItem { Content = "未记录", Tag = "NONE" });
            foreach (var s in ItemStatus.All) FilterStatus.Items.Add(new ComboBoxItem { Content = ItemStatus.Display(s), Tag = s });
            FilterStatus.SelectedIndex = 0;

            FilterActive.Items.Add(new ComboBoxItem { Content = "有效条目", Tag = "ACTIVE" });
            FilterActive.Items.Add(new ComboBoxItem { Content = "已撤销", Tag = "VOID" });
            FilterActive.Items.Add(new ComboBoxItem { Content = "全部条目", Tag = "ALL" });
            FilterActive.SelectedIndex = 0;

            FilterDefaultCheck.Items.Add(new ComboBoxItem { Content = "默认检查：全部", Tag = "ALL" });
            FilterDefaultCheck.Items.Add(new ComboBoxItem { Content = "默认检查：是", Tag = "YES" });
            FilterDefaultCheck.Items.Add(new ComboBoxItem { Content = "默认检查：否", Tag = "NO" });
            FilterDefaultCheck.Items.Add(new ComboBoxItem { Content = "默认检查：未指定", Tag = "UNSPEC" });
            FilterDefaultCheck.SelectedIndex = 0;

            FilterDefaultReq.Items.Add(new ComboBoxItem { Content = "默认必加：全部", Tag = "ALL" });
            FilterDefaultReq.Items.Add(new ComboBoxItem { Content = "默认必加：是", Tag = "YES" });
            FilterDefaultReq.Items.Add(new ComboBoxItem { Content = "默认必加：否", Tag = "NO" });
            FilterDefaultReq.Items.Add(new ComboBoxItem { Content = "默认必加：未指定", Tag = "UNSPEC" });
            FilterDefaultReq.SelectedIndex = 0;
            _loadingFilter = false;
            ClearEditor();
        }

        public void Initialize(WorkContext ctx)
        {
            _ctx = ctx;
        }

        private AppServices Svc { get { return _ctx == null ? null : _ctx.Svc; } }
        private User Me { get { return _ctx == null ? null : _ctx.User; } }
        private string Sid { get { return _ctx == null ? null : _ctx.SessionId; } }

        /// <summary>把当前编辑区未提交的更改立即写入草稿（锁屏/切换用户/切换任务/关闭前调用）。</summary>
        public void FlushDrafts()
        {
            _draftTimer.Stop();
            SaveDraftIfDirty();
        }

        public void Reload()
        {
            if (_ctx == null || _ctx.Svc == null) return;
            if (_ctx.Task == null || _ctx.User == null)
            {
                _draftTimer.Stop();
                _allRows = new List<ItemRow>();
                _rows = new List<ItemRow>();
                _selectedItemId = null;
                _pendingSelectId = null;
                _draftItemIds.Clear();
                _anomalyItemIds.Clear();
                _suppressGridEvent = true;
                ItemGrid.ItemsSource = null;
                _suppressGridEvent = false;
                StatsText.Text = string.Empty;
                EmptyHint.Visibility = Visibility.Collapsed;
                ClearEditor();
                return;
            }
            SaveDraftIfDirty();

            var svc = Svc;
            string taskId = _ctx.Task.TaskId;
            string userId = Me.UserId;
            var items = svc.Tasks.ListItems(taskId);
            var users = svc.Tasks.UserMap();
            var reviews = svc.Tasks.ListReviews(taskId);
            var events = svc.Tasks.ListEvents(taskId);
            var drafts = svc.Drafts.ListDrafts(userId, taskId);
            var changes = svc.Tasks.ListItemChanges(taskId);
            var changesByItem = new Dictionary<string, List<ItemChangeRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in changes)
            {
                List<ItemChangeRecord> list;
                if (!changesByItem.TryGetValue(c.TaskItemId, out list)) { list = new List<ItemChangeRecord>(); changesByItem[c.TaskItemId] = list; }
                list.Add(c);
            }

            _draftItemIds = new HashSet<string>(drafts.Where(d => d.Context == DraftContexts.ItemStatus && d.TaskItemId != null).Select(d => d.TaskItemId));
            _anomalyItemIds = new HashSet<string>(events.Where(e => e.IsTimeAnomaly).Select(e => e.TaskItemId));

            var latestReview = new Dictionary<string, ItemReview>();
            foreach (var rv in reviews)
            {
                ItemReview cur;
                if (!latestReview.TryGetValue(rv.TaskItemId, out cur) || string.CompareOrdinal(rv.ReviewedAtUtc, cur.ReviewedAtUtc) >= 0)
                    latestReview[rv.TaskItemId] = rv;
            }

            // 执行状态与备注按账号隔离：只取当前登录账号本人的记录，其他人记录不会显示或覆盖
            var myStatuses = svc.Tasks.GetUserItemStatuses(taskId, userId);
            // 内容两层模型：来源层（导入原文）只读，清单显示“来源 + 本人最新修订”的有效内容；他人修订不进入本人生效视图
            var rows = new List<ItemRow>();
            foreach (var it in items)
            {
                ItemReview rv;
                latestReview.TryGetValue(it.TaskItemId, out rv);
                List<ItemChangeRecord> ch;
                changesByItem.TryGetValue(it.TaskItemId, out ch);
                UserItemStatus us;
                myStatuses.TryGetValue(it.TaskItemId, out us);
                var eff = ItemContentResolver.Effective(it, ch, userId);
                rows.Add(RowFactory.ItemRow(eff, users, rv, _draftItemIds.Contains(it.TaskItemId), _anomalyItemIds.Contains(it.TaskItemId),
                    ItemOrigin.Parse(it.OriginJson), ch, userId, us, true));
            }
            _allRows = rows;
            RebuildCategoryOptions();
            ApplyFilter(_pendingSelectId ?? _editorItemId ?? _selectedItemId);
            _pendingSelectId = null;
        }

        /// <summary>按当前任务数据动态生成「检测大类」选项；空前分类归入「未分类」。</summary>
        private void RebuildCategoryOptions()
        {
            string keepTag = FilterCategory.SelectedItem is ComboBoxItem ? (string)((ComboBoxItem)FilterCategory.SelectedItem).Tag : "__ALL__";
            var cats = new List<string>();
            bool hasUncategorized = false;
            foreach (var r in _allRows)
            {
                if (r.IsActive == false) continue;
                string c = (r.Category ?? string.Empty).Trim();
                if (c.Length == 0) { hasUncategorized = true; continue; }
                if (!cats.Contains(c)) cats.Add(c);
            }
            cats.Sort(StringComparer.CurrentCulture);
            bool old = _loadingFilter;
            _loadingFilter = true;
            try
            {
                FilterCategory.Items.Clear();
                FilterCategory.Items.Add(new ComboBoxItem { Content = "全部大类（" + _allRows.Count(r => r.IsActive) + "）", Tag = "__ALL__" });
                foreach (var c in cats) FilterCategory.Items.Add(new ComboBoxItem { Content = c, Tag = c });
                if (hasUncategorized) FilterCategory.Items.Add(new ComboBoxItem { Content = "未分类", Tag = "__NONE__" });
                ComboBoxItem pick = null;
                foreach (ComboBoxItem ci in FilterCategory.Items) { if ((string)ci.Tag == keepTag) { pick = ci; break; } }
                FilterCategory.SelectedItem = pick ?? FilterCategory.Items[0];
            }
            finally
            {
                _loadingFilter = old;
            }
        }

        /// <summary>供汇总页跳转：按检测大类筛选（Tag "__NONE__" 表示未分类，空值/ "__ALL__" 表示全部）。</summary>
        public void FocusCategory(string categoryTag)
        {
            if (_ctx == null || _ctx.Task == null) return;
            RebuildCategoryOptions();
            _loadingFilter = true;
            ComboBoxItem pick = null;
            foreach (ComboBoxItem ci in FilterCategory.Items)
            {
                if ((string)ci.Tag == categoryTag) { pick = ci; break; }
            }
            FilterCategory.SelectedItem = pick ?? FilterCategory.Items[0];
            _loadingFilter = false;
            ApplyFilter(_editorItemId ?? _selectedItemId);
        }

        /// <summary>供汇总页跳转：按执行状态筛选检查清单（statusTag = FilterStatus 的 Tag，如 Completed / NotCompleted / Abnormal / ALL）。</summary>
        public void FocusStatus(string statusTag)
        {
            if (_ctx == null || _ctx.Task == null) return;
            _loadingFilter = true;
            FilterCategory.SelectedIndex = 0; // 全部大类
            ComboBoxItem pick = null;
            foreach (ComboBoxItem ci in FilterStatus.Items)
            {
                if ((string)ci.Tag == statusTag) { pick = ci; break; }
            }
            FilterStatus.SelectedItem = pick ?? FilterStatus.Items[0];
            _loadingFilter = false;
            ApplyFilter(null);
        }

        /// <summary>供汇总页跳转：打开指定检查项详情（必要时清除筛选以显示该条目；已撤销条目按“全部条目”查看）。</summary>
        public void FocusItem(string taskItemId)
        {
            if (_ctx == null || _ctx.Task == null || string.IsNullOrEmpty(taskItemId)) return;
            var target = _allRows.FirstOrDefault(r => r.TaskItemId == taskItemId);
            if (target == null) return;
            _loadingFilter = true;
            FilterCategory.SelectedIndex = 0;
            FilterStatus.SelectedIndex = 0;
            FilterActive.SelectedIndex = target.IsActive ? 0 : 2; // 已撤销条目需切到「全部条目」才可见
            FilterDefaultCheck.SelectedIndex = 0;
            FilterDefaultReq.SelectedIndex = 0;
            FilterKeyword.Text = string.Empty;
            _loadingFilter = false;
            ApplyFilter(taskItemId);
            _pendingSelectId = null;
        }

        private void ApplyFilter(string preferItemId)
        {
            SaveDraftIfDirty();

            string categoryTag = FilterCategory.SelectedItem is ComboBoxItem ? (string)((ComboBoxItem)FilterCategory.SelectedItem).Tag : "__ALL__";
            string statusTag = FilterStatus.SelectedItem is ComboBoxItem ? (string)((ComboBoxItem)FilterStatus.SelectedItem).Tag : "ALL";
            string activeTag = FilterActive.SelectedItem is ComboBoxItem ? (string)((ComboBoxItem)FilterActive.SelectedItem).Tag : "ACTIVE";
            string dcTag = FilterDefaultCheck.SelectedItem is ComboBoxItem ? (string)((ComboBoxItem)FilterDefaultCheck.SelectedItem).Tag : "ALL";
            string drTag = FilterDefaultReq.SelectedItem is ComboBoxItem ? (string)((ComboBoxItem)FilterDefaultReq.SelectedItem).Tag : "ALL";
            string kw = (FilterKeyword.Text ?? string.Empty).Trim();

            IEnumerable<ItemRow> q = _allRows;
            if (activeTag == "ACTIVE") q = q.Where(r => r.IsActive);
            else if (activeTag == "VOID") q = q.Where(r => !r.IsActive);
            if (categoryTag == "__NONE__") q = q.Where(r => string.IsNullOrWhiteSpace(r.Category));
            else if (categoryTag != "__ALL__" && !string.IsNullOrEmpty(categoryTag)) q = q.Where(r => string.Equals((r.Category ?? string.Empty).Trim(), categoryTag, StringComparison.Ordinal));
            q = q.Where(r => MatchTri(r.Raw.DefaultCheck, dcTag));
            q = q.Where(r => MatchTri(r.Raw.DefaultRequired, drTag));
            if (statusTag == "NONE") q = q.Where(r => string.IsNullOrEmpty(r.UserStatus));
            else if (statusTag != "ALL") q = q.Where(r => r.UserStatus == statusTag);
            if (kw.Length > 0)
            {
                q = q.Where(r => Contains(r.CheckCode, kw) || Contains(r.ItemName, kw) || Contains(r.Category, kw) || Contains(r.Post, kw)
                                 || Contains(r.CheckStandard, kw) || Contains(r.Remark, kw) || Contains(r.Raw.DefaultRemark, kw)
                                 || Contains(r.OriginText, kw) || Contains(r.ChangesText, kw));
            }
            _rows = q.ToList();

            _suppressGridEvent = true;
            ItemGrid.ItemsSource = _rows;
            // 详情抽屉关闭时默认不选中任何行；仅在保持当前详情或指定选中项（如新增检查项）时选中
            ItemRow sel = _rows.FirstOrDefault(r => r.TaskItemId == preferItemId);
            ItemGrid.SelectedItem = sel;
            _suppressGridEvent = false;

            if (_rows.Count == 0)
            {
                EmptyHint.Text = _allRows.Count == 0 ? "还没有检查项，点击右上角「新增检查项」，或从左侧「导入」添加" : "没有符合筛选条件的检查项";
                EmptyHint.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyHint.Visibility = Visibility.Collapsed;
            }

            UpdateStats();

            if (sel != null)
            {
                _selectedItemId = sel.TaskItemId;
                if (sel.TaskItemId == _editorItemId)
                {
                    if (!_editorDirty) LoadEditor(sel);
                }
                else
                {
                    _editorDirty = false;
                    LoadEditor(sel);
                }
            }
            else
            {
                _selectedItemId = null;
                ClearEditor();
            }
        }

        private static bool MatchTri(bool? value, string tag)
        {
            if (string.IsNullOrEmpty(tag) || tag == "ALL") return true;
            if (tag == "YES") return value == true;
            if (tag == "NO") return value == false;
            if (tag == "UNSPEC") return !value.HasValue;
            return true;
        }

        private static bool Contains(string source, string kw)
        {
            return !string.IsNullOrEmpty(source) && source.IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void UpdateStats()
        {
            int voided = _allRows.Count(r => !r.IsActive);
            var act = _allRows.Where(r => r.IsActive).ToList();
            Func<string, int> cnt = s => act.Count(r => (r.UserStatus ?? string.Empty) == s);
            int none = act.Count(r => string.IsNullOrEmpty(r.UserStatus));
            string text = "我的记录 · 有效 " + act.Count + " · 完成 " + cnt(ItemStatus.Completed) + " · 未完成 " + cnt(ItemStatus.NotCompleted)
                          + " · 异常 " + cnt(ItemStatus.Abnormal) + " · 不适用 " + cnt(ItemStatus.NotApplicable) + " · 未记录 " + none
                          + (voided > 0 ? " · 已撤销 " + voided : string.Empty);
            if (_rows.Count != act.Count) text += " · 当前显示 " + _rows.Count;
            StatsText.Text = text;
            StatsText.ToolTip = text;
        }

        private void Filter_Changed(object sender, RoutedEventArgs e)
        {
            KeywordHint.Visibility = string.IsNullOrEmpty(FilterKeyword.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (_loadingFilter || _ctx == null || _ctx.Task == null) return;
            ApplyFilter(_editorItemId ?? _selectedItemId);
        }

        private void ClearFilter_Click(object sender, RoutedEventArgs e)
        {
            _loadingFilter = true;
            FilterCategory.SelectedIndex = 0;
            FilterStatus.SelectedIndex = 0;
            FilterActive.SelectedIndex = 0;
            FilterDefaultCheck.SelectedIndex = 0;
            FilterDefaultReq.SelectedIndex = 0;
            FilterKeyword.Text = string.Empty;
            _loadingFilter = false;
            if (_ctx != null && _ctx.Task != null) ApplyFilter(_editorItemId ?? _selectedItemId);
        }

        private void ToggleMoreFilter_Click(object sender, RoutedEventArgs e)
        {
            bool expand = MoreFilterPanel.Visibility != Visibility.Visible;
            MoreFilterPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            MoreFilterToggle.Content = expand ? "收起筛选 ▴" : "更多筛选 ▾";
        }

        private void RowView_Click(object sender, RoutedEventArgs e)
        {
            var fe = sender as FrameworkElement;
            var row = fe != null ? fe.DataContext as ItemRow : null;
            if (row == null) return;
            if (ItemGrid.SelectedItem == row) return;
            ItemGrid.SelectedItem = row;
            ItemGrid.ScrollIntoView(row);
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            CloseDetail();
        }

        /// <summary>点击遮罩（卡片以外区域）关闭详情；卡片内部的点击由 DetailCard_Click 拦截。</summary>
        private void DetailOverlay_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, DetailOverlay)) CloseDetail();
            e.Handled = true;
        }

        private void DetailCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        /// <summary>Esc 关闭详情。挂在 UserControl 上，避免影响弹框内 TextBox 的键盘输入。</summary>
        private void DetailOverlay_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            if (DetailOverlay.Visibility != Visibility.Visible) return;
            CloseDetail();
            e.Handled = true;
        }

        private void CloseDetail()
        {
            _draftTimer.Stop();
            SaveDraftIfDirty();
            _suppressGridEvent = true;
            ItemGrid.SelectedItem = null;
            _suppressGridEvent = false;
            _selectedItemId = null;
            ClearEditor();
        }

        private void ItemGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressGridEvent || _ctx == null) return;
            var row = ItemGrid.SelectedItem as ItemRow;
            string newId = row == null ? null : row.TaskItemId;
            if (newId == _editorItemId)
            {
                _selectedItemId = newId;
                return;
            }
            SaveDraftIfDirty();
            _selectedItemId = newId;
            _editorDirty = false;
            LoadEditor(row);
        }

        private RadioButton[] StatusChips
        {
            get { return new[] { StatusCompleted, StatusNotCompleted, StatusAbnormal, StatusNotApplicable }; }
        }

        private void ClearEditor()
        {
            _loadingEditor = true;
            try
            {
                _editorItemId = null;
                _editorTaskId = null;
                _editorStatus = null;
                _loadedDraft = null;
                _editorDirty = false;
                EditorTitle.Text = string.Empty;
                EditorMeta.Text = string.Empty;
                EditorStandard.Text = string.Empty;
                EditorCategory.Text = string.Empty;
                RequiredBadge.Visibility = Visibility.Collapsed;
                DetailInfoPanel.Children.Clear();
                DetailInfoPanel.Visibility = Visibility.Collapsed;
                SourceToggleHint.Text = "点击展开";
                SourceChevron.RenderTransform = new RotateTransform(-90);
                RemarkBox.Text = string.Empty;
                RemarkPlaceholder.Visibility = Visibility.Visible;
                RemarkCounter.Text = "0 / 500";
                BackfillCheck.IsChecked = false;
                EditorHint.Text = string.Empty;
                StatusHint.Visibility = Visibility.Collapsed;
                foreach (var rb in StatusChips) rb.IsChecked = false;
                foreach (var rb in StatusChips) rb.IsEnabled = false;
                RemarkBox.IsEnabled = false;
                BackfillCheck.IsEnabled = false;
                SaveBtn.IsEnabled = false;
                DiscardDraftBtn.IsEnabled = false;
                ReviewBtn.IsEnabled = false;
                CorrectionBtn.IsEnabled = false;
            EvidenceBtn.IsEnabled = false;
                DetailOverlay.Visibility = Visibility.Collapsed;
            }
            finally
            {
                _loadingEditor = false;
            }
        }

        private void LoadEditor(ItemRow row)
        {
            if (row == null)
            {
                ClearEditor();
                return;
            }
            _loadingEditor = true;
            try
            {
                var it = row.Raw;
                _editorItemId = it.TaskItemId;
                _editorTaskId = it.TaskId;
                DetailOverlay.Visibility = Visibility.Visible;

                EditorTitle.Text = it.ItemName;
                EditorMeta.Text = it.CheckCode + " · v" + it.Version + (it.IsActive ? string.Empty : " · 已撤销");
                EditorStandard.Text = string.IsNullOrEmpty(it.CheckStandard) ? "未填写检查说明" : it.CheckStandard;

                var tags = new List<string>();
                if (!string.IsNullOrEmpty(it.Category)) tags.Add("检测大类：" + it.Category);
                if (!string.IsNullOrEmpty(it.Post)) tags.Add("岗位：" + it.Post);
                tags.Add("默认检查 " + RowFactory.TriText(it.DefaultCheck));
                tags.Add("默认必加 " + RowFactory.TriText(it.DefaultRequired));
                EditorCategory.Text = string.Join("  ·  ", tags);
                EditorCategory.Visibility = Visibility.Visible;

                RequiredBadge.Visibility = Visibility.Visible;
                if (it.DefaultRequired.HasValue)
                {
                    RequiredBadgeText.Text = it.DefaultRequired.Value ? "默认必加" : "非必加";
                    RequiredBadge.Background = it.DefaultRequired.Value ? UiBrushes.DangerBg : UiBrushes.NeutralBg;
                    RequiredBadgeText.Foreground = it.DefaultRequired.Value ? UiBrushes.DangerFg : UiBrushes.Muted;
                }
                else if (it.DefaultCheck.HasValue)
                {
                    RequiredBadgeText.Text = it.DefaultCheck.Value ? "默认检查" : "默认不检查";
                    RequiredBadge.Background = it.DefaultCheck.Value ? UiBrushes.DraftBg : UiBrushes.NeutralBg;
                    RequiredBadgeText.Foreground = it.DefaultCheck.Value ? UiBrushes.Accent : UiBrushes.Muted;
                }
                else
                {
                    RequiredBadgeText.Text = "默认规则未指定";
                    RequiredBadge.Background = UiBrushes.NeutralBg;
                    RequiredBadgeText.Foreground = UiBrushes.Muted;
                }

                // 来源信息默认折叠，只保留追溯所需的键值行
                var rows2 = new List<KeyValuePair<string, string>>();
                rows2.Add(new KeyValuePair<string, string>("默认规则",
                    "默认检查 " + RowFactory.TriText(it.DefaultCheck) + " · 默认必加 " + RowFactory.TriText(it.DefaultRequired)
                    + (it.DefaultCheck.HasValue || it.DefaultRequired.HasValue ? string.Empty : "（旧数据未记录两列原始值）")));
                if (!string.IsNullOrEmpty(it.DefaultRemark))
                    rows2.Add(new KeyValuePair<string, string>("默认备注", it.DefaultRemark));
                rows2.Add(new KeyValuePair<string, string>("来源", row.OriginText));
                if (row.ChangeCount > 0)
                    rows2.Add(new KeyValuePair<string, string>("个人变更", row.ChangeCount + " 条（完整前后版本已留档，来源基线不变）"));
                if (!it.IsActive)
                    rows2.Add(new KeyValuePair<string, string>("撤销",
                        RowFactory.LocalTime(it.VoidedAtUtc) + " · " + (string.IsNullOrEmpty(it.VoidReason) ? "—" : it.VoidReason)));
                else if (!string.IsNullOrEmpty(row.TimeText))
                    rows2.Add(new KeyValuePair<string, string>("最近记录",
                        row.OperatorText + " · " + row.TimeText + " · " + row.StatusText
                        + (string.IsNullOrEmpty(row.Remark) ? string.Empty : "\n" + row.Remark)));
                DetailInfoPanel.Children.Clear();
                DetailInfoPanel.Visibility = Visibility.Collapsed;
                SourceToggleHint.Text = "点击展开";
                SourceChevron.RenderTransform = new RotateTransform(-90);
                foreach (var kv in rows2) DetailInfoPanel.Children.Add(BuildDetailRow(kv.Key, kv.Value));
                if (row.ChangeCount > 0)
                {
                    DetailInfoPanel.Children.Add(new TextBlock
                    {
                        Text = row.ChangesText,
                        Style = (Style)FindResource("TextSecondary"),
                        TextWrapping = TextWrapping.Wrap,
                        LineHeight = 20,
                        Margin = new Thickness(0, 2, 0, 14)
                    });
                }

                SetStatusChips(row.UserStatus);
                RemarkBox.Text = row.Remark ?? string.Empty;
                BackfillCheck.IsChecked = false;
                _loadedDraft = null;
                _editorDirty = false;

                Draft draft = Svc.Drafts.GetDraft(Me.UserId, it.TaskId, it.TaskItemId, DraftContexts.ItemStatus);
                if (draft != null)
                {
                    _loadedDraft = draft;
                    ApplyPayload(draft.Payload);
                    EditorHint.Foreground = UiBrushes.DraftFg;
                    EditorHint.Text = "已载入您本人的草稿（" + TimeText.ToLocalDisplay(draft.UpdatedAtUtc) + "，仅本人可见）；保存记录后自动清除。";
                }
                else if (it.IsActive)
                {
                    EditorHint.Foreground = UiBrushes.Muted;
                    if (it.Source == ItemSources.Manual && !row.CanModify)
                        EditorHint.Text = "该条目为他人个人新增内容，仅创建者本人账号可追加更正说明；您仍可记录状态与复核。";
                    else if (it.Source == ItemSources.Manual)
                        EditorHint.Text = "个人新增条目：需要修正时请使用「新增更正说明」追加记录，不改写原始内容。";
                    else
                        EditorHint.Text = string.Empty;
                }
                else
                {
                    EditorHint.Foreground = UiBrushes.Muted;
                    EditorHint.Text = "该条目已撤销，仅可查看历史，不能继续记录或复核。";
                }
                ApplyEditorEnabled(row);
                UpdateStatusHint();
                UpdateRemarkUi();
            }
            finally
            {
                _loadingEditor = false;
            }
        }

        /// <summary>详情弹框里的一行「标签 + 取值」，行距放宽以免堆叠过密。</summary>
        private static FrameworkElement BuildDetailRow(string key, string value)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var k = new TextBlock
            {
                Text = key,
                FontSize = 12,
                Style = (Style)Application.Current.TryFindResource("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetColumn(k, 0);
            grid.Children.Add(k);

            var v = new TextBlock
            {
                Text = string.IsNullOrEmpty(value) ? "—" : value,
                FontSize = 13,
                Foreground = (Brush)Application.Current.TryFindResource("BrushText"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21
            };
            Grid.SetColumn(v, 1);
            grid.Children.Add(v);
            return grid;
        }

        private void ApplyEditorEnabled(ItemRow row)
        {
            bool active = row != null && row.IsActive;
            foreach (var rb in StatusChips) rb.IsEnabled = active;
            RemarkBox.IsEnabled = active;
            BackfillCheck.IsEnabled = active;
            SaveBtn.IsEnabled = active;
            ReviewBtn.IsEnabled = active;
            CorrectionBtn.IsEnabled = active && row.CanModify;
            EvidenceBtn.IsEnabled = active;
            CorrectionBtn.ToolTip = row != null && active && !row.CanModify
                ? "他人个人新增内容：仅创建者本人账号可追加更正说明"
                : "不覆盖原始标准内容，追加一条更正/补充记录并保留前后版本";
            DiscardDraftBtn.IsEnabled = row != null && (_loadedDraft != null || _editorDirty);
        }

        private void SetStatusChips(string status)
        {
            _editorStatus = ItemStatus.IsValid(status) ? status : null;
            foreach (var rb in StatusChips)
            {
                rb.IsChecked = _editorStatus != null && string.Equals((string)rb.Tag, _editorStatus, StringComparison.Ordinal);
            }
        }

        private string SelectedStatus()
        {
            return _editorStatus;
        }

        private string BuildPayload()
        {
            var map = new Dictionary<string, string>
            {
                { "status", SelectedStatus() ?? string.Empty },
                { "remark", RemarkBox.Text ?? string.Empty },
                { "isBackfill", BackfillCheck.IsChecked == true ? "1" : "0" }
            };
            return JsonHelper.Serialize(map);
        }

        private void ApplyPayload(string payload)
        {
            Dictionary<string, object> map;
            try { map = JsonHelper.DeserializeDict(payload); }
            catch { return; }
            if (map == null) return;
            bool old = _loadingEditor;
            _loadingEditor = true;
            try
            {
                object v;
                if (map.TryGetValue("status", out v))
                {
                    string st = Convert.ToString(v);
                    foreach (var rb in StatusChips) rb.IsChecked = ItemStatus.IsValid(st) && string.Equals((string)rb.Tag, st, StringComparison.Ordinal);
                    _editorStatus = ItemStatus.IsValid(st) ? st : null;
                }
                if (map.TryGetValue("remark", out v)) RemarkBox.Text = Convert.ToString(v) ?? string.Empty;
                if (map.TryGetValue("isBackfill", out v)) BackfillCheck.IsChecked = Convert.ToString(v) == "1";
            }
            finally
            {
                _loadingEditor = old;
            }
        }

        private bool IsEditorEmpty()
        {
            return SelectedStatus() == null && string.IsNullOrEmpty(RemarkBox.Text) && BackfillCheck.IsChecked != true;
        }

        private void MarkDirty()
        {
            if (_loadingEditor || _editorItemId == null) return;
            _editorDirty = true;
            DiscardDraftBtn.IsEnabled = true;
            EditorHint.Foreground = UiBrushes.DraftFg;
            EditorHint.Text = "未提交的更改正在保存为草稿（仅 " + Me.Name + " 本人可见）…";
            _draftTimer.Stop();
            _draftTimer.Start();
        }

        private void StatusChip_Checked(object sender, RoutedEventArgs e)
        {
            var rb = sender as RadioButton;
            if (rb != null) _editorStatus = rb.Tag as string;
            UpdateStatusHint();
            if (_loadingEditor) return;
            MarkDirty();
        }

        private void Editor_Changed(object sender, RoutedEventArgs e)
        {
            UpdateRemarkUi();
            MarkDirty();
        }

        /// <summary>「请选择 *」提示只在尚未选择状态时显示，选中后隐藏。</summary>
        private void UpdateStatusHint()
        {
            StatusHint.Visibility = string.IsNullOrEmpty(_editorStatus) ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>备注框占位符与 0 / 500 字数统计。</summary>
        private void UpdateRemarkUi()
        {
            string text = RemarkBox.Text ?? string.Empty;
            RemarkPlaceholder.Visibility = text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            RemarkCounter.Text = text.Length + " / 500";
        }

        private void SourceToggle_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            bool expand = DetailInfoPanel.Visibility != Visibility.Visible;
            DetailInfoPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            SourceToggleHint.Text = expand ? "点击收起" : "点击展开";
            SourceChevron.RenderTransform = new RotateTransform(expand ? 0 : -90);
            e.Handled = true;
        }

        private void SaveDraftIfDirty()
        {
            if (!_editorDirty || _editorItemId == null || _editorTaskId == null || _ctx == null || Me == null) return;
            _draftTimer.Stop();
            try
            {
                if (IsEditorEmpty())
                {
                    if (_loadedDraft != null)
                    {
                        Svc.Drafts.SubmitAndDeleteDraft(Me.UserId, _loadedDraft.DraftId);
                        _loadedDraft = null;
                        UpdateDraftFlag(_editorItemId, false);
                    }
                    _editorDirty = false;
                    DiscardDraftBtn.IsEnabled = false;
                    EditorHint.Foreground = UiBrushes.Muted;
                    EditorHint.Text = "编辑内容已清空，草稿已移除。";
                    return;
                }
                string payload = BuildPayload();
                Draft d = Svc.Drafts.SaveDraft(Me.UserId, _editorTaskId, _editorItemId, DraftContexts.ItemStatus, payload);
                _loadedDraft = d;
                _editorDirty = false;
                UpdateDraftFlag(_editorItemId, true);
                DiscardDraftBtn.IsEnabled = true;
                EditorHint.Foreground = UiBrushes.DraftFg;
                EditorHint.Text = "草稿已自动保存（" + TimeText.ToLocalDisplay(d.UpdatedAtUtc) + "，仅 " + Me.Name + " 本人可见）。";
            }
            catch (Exception ex)
            {
                LogService.Error("保存草稿失败", ex);
                EditorHint.Foreground = UiBrushes.DangerFg;
                EditorHint.Text = "草稿保存失败：" + ex.Message;
            }
        }

        private void UpdateDraftFlag(string itemId, bool hasDraft)
        {
            if (hasDraft) _draftItemIds.Add(itemId); else _draftItemIds.Remove(itemId);
            bool anomaly = _anomalyItemIds.Contains(itemId);
            bool changed = false;
            foreach (var row in _allRows.Where(r => r.TaskItemId == itemId))
            {
                row.HasDraft = hasDraft;
                var flags = new List<string>();
                if (hasDraft) flags.Add("草稿");
                if (anomaly) flags.Add("时间异常");
                row.FlagsText = string.Join("、", flags);
                row.FlagsFg = hasDraft ? (anomaly ? UiBrushes.AnomalyFg : UiBrushes.DraftFg) : UiBrushes.AnomalyFg;
                changed = true;
            }
            if (changed)
            {
                bool old = _suppressGridEvent;
                _suppressGridEvent = true;
                try { ItemGrid.Items.Refresh(); }
                finally { _suppressGridEvent = old; }
            }
        }

        private Window Owner { get { return Window.GetWindow(this); } }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var row = ItemGrid.SelectedItem as ItemRow;
            if (row == null)
            {
                ManagerToast("请先在清单中选择一条检查项。", true);
                return;
            }
            if (!row.IsActive)
            {
                EditorHint.Foreground = UiBrushes.DangerFg;
                EditorHint.Text = "该条目已撤销，不能继续记录状态。";
                return;
            }
            string status = SelectedStatus();
            if (status == null)
            {
                EditorHint.Foreground = UiBrushes.DangerFg;
                EditorHint.Text = "请先选择检查状态：完成 / 未完成 / 异常 / 不适用。";
                return;
            }
            string remark = (RemarkBox.Text ?? string.Empty).Trim();
            bool backfill = BackfillCheck.IsChecked == true;
            // 未完成 / 异常必须留下可追踪的原因：未填写时明确提示，默认回到填写
            if ((status == ItemStatus.NotCompleted || status == ItemStatus.Abnormal) && remark.Length == 0)
            {
                if (!DialogService.Confirm(Owner, "建议填写原因",
                    "该条目将记录为「" + ItemStatus.Display(status) + "」，但尚未填写原因 / 处理说明。\n\n未完成或异常的原因说明有助于后续追踪、整改与归档复核。直接保存吗？",
                    "直接保存", "返回填写", true)) return;
            }
            _draftTimer.Stop();
            try
            {
                Svc.Execution.SetStatus(Me, Sid, row.TaskItemId, status, remark, backfill);
                var draft = _loadedDraft;
                if (draft != null)
                {
                    try { Svc.Drafts.SubmitAndDeleteDraft(Me.UserId, draft.DraftId); }
                    catch (Exception ex) { LogService.Error("提交后清理草稿失败", ex); }
                }
                _loadedDraft = null;
                _editorDirty = false;
                _ctx.NotifyChanged();
                ManagerToast("已保存：" + row.CheckCode + " → " + ItemStatus.Display(status) + (backfill ? "（补录）" : string.Empty));
            }
            catch (Exception ex)
            {
                LogService.Error("保存状态记录失败", ex);
                EditorHint.Foreground = UiBrushes.DangerFg;
                EditorHint.Text = "保存失败：" + ex.Message;
                ManagerToast("保存失败：" + ex.Message, true);
            }
        }

        private void ManagerToast(string text, bool error = false)
        {
            var mw = Owner as MainWindow;
            if (mw != null) mw.ShowToast(text, error);
        }

        private void DiscardDraft_Click(object sender, RoutedEventArgs e)
        {
            if (_editorItemId == null) return;
            if (_loadedDraft == null && !_editorDirty) return;
            if (!DialogService.Confirm(Owner, "丢弃草稿", "确定丢弃该条目由您保存的草稿内容吗？\n（仅丢弃未提交的草稿，不影响已保存的状态记录）", "丢弃草稿", "取消", true)) return;
            _draftTimer.Stop();
            try
            {
                if (_loadedDraft != null)
                {
                    Svc.Drafts.SubmitAndDeleteDraft(Me.UserId, _loadedDraft.DraftId);
                    UpdateDraftFlag(_editorItemId, false);
                }
            }
            catch (Exception ex)
            {
                LogService.Error("丢弃草稿失败", ex);
                ManagerToast("丢弃草稿失败：" + ex.Message, true);
                return;
            }
            _loadedDraft = null;
            _editorDirty = false;
            var row = ItemGrid.SelectedItem as ItemRow;
            LoadEditor(row);
            if (row != null) ManagerToast("草稿已丢弃");
        }

        private void AddManual_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var w = new ManualItemWindow { Owner = Owner };
            if (w.ShowDialog() != true) return;
            try
            {
                var item = Svc.Execution.AddManualItem(Me, Sid, _ctx.Task.TaskId, w.ItemName, w.Category, w.Post,
                    w.CheckStandard, w.IsRequired, w.DefaultRemark, w.RemarkNote);
                _pendingSelectId = item.TaskItemId;
                _editorDirty = false;
                _ctx.NotifyChanged();
                ManagerToast("已新增检查项 " + item.CheckCode + " · " + item.ItemName);
            }
            catch (Exception ex)
            {
                LogService.Error("手动新增条目失败", ex);
                DialogService.Warn(Owner, "新增检查项", "新增失败：" + ex.Message);
            }
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            var row = ItemGrid.SelectedItem as ItemRow;
            if (row == null || !row.IsActive) return;
            if (!row.CanModify)
            {
                DialogService.Warn(Owner, "编辑条目", "该条目为他人个人新增内容，仅创建者本人账号可修改。");
                return;
            }
            var w = new ItemEditWindow(row.Raw, row.OriginText, row.ChangeCount) { Owner = Owner };
            if (w.ShowDialog() != true) return;
            try
            {
                bool changed = Svc.Execution.UpdateItem(Me, Sid, row.TaskItemId, w.Fields, w.Reason);
                if (!changed)
                {
                    ManagerToast("未修改任何字段，也未填写补充说明", false);
                    return;
                }
                _editorDirty = false;
                _ctx.NotifyChanged();
                ManagerToast("已保存个人修订/补充：导入条目的来源内容保持只读，本次修订仅影响本人生效视图");
            }
            catch (Exception ex)
            {
                LogService.Error("编辑条目失败", ex);
                DialogService.Warn(Owner, "编辑条目", "保存修改失败：" + ex.Message);
            }
        }

        private void Void_Click(object sender, RoutedEventArgs e)
        {
            var row = ItemGrid.SelectedItem as ItemRow;
            if (row == null || !row.IsActive) return;
            if (!row.CanModify)
            {
                DialogService.Warn(Owner, "撤销条目", "该条目为他人个人新增内容，仅创建者本人账号可撤销。");
                return;
            }
            if (!DialogService.ConfirmDanger(Owner, "撤销条目",
                "确定撤销以下检查项吗？\n" + row.CheckCode + " · " + row.ItemName + "\n\n撤销后该条目变为「已撤销」，不再参与执行与统计；原始内容、来源基线与历史事件仍会完整保留（逻辑撤销，非删除）。",
                "确认撤销", "取消")) return;
            string reason = PromptWindow.Show(Owner, "撤销条目", "撤销原因（必填）：", null, false, true);
            if (reason == null) return;
            try
            {
                bool ok = Svc.Execution.VoidItem(Me, Sid, row.TaskItemId, reason);
                if (!ok) { ManagerToast("该条目已经是撤销状态"); return; }
                _editorDirty = false;
                _ctx.NotifyChanged();
                ManagerToast("条目已撤销：" + row.CheckCode);
            }
            catch (Exception ex)
            {
                LogService.Error("撤销条目失败", ex);
                DialogService.Warn(Owner, "撤销条目", "撤销失败：" + ex.Message);
            }
        }

        /// <summary>只增不删：不修改原始标准字段，追加一条更正/补充说明记录（前后版本与来源基线均保留）。</summary>
        private void Correction_Click(object sender, RoutedEventArgs e)
        {
            var row = ItemGrid.SelectedItem as ItemRow;
            if (row == null || !row.IsActive) return;
            if (!row.CanModify)
            {
                DialogService.Warn(Owner, "新增更正说明", "该条目为他人个人新增内容，仅创建者本人账号可追加更正说明。");
                return;
            }
            string text = PromptWindow.Show(Owner, "新增更正说明",
                "更正/补充说明（必填，仅追加记录，不改写原始检查内容与默认规则）：", null, false, true);
            if (string.IsNullOrWhiteSpace(text)) return;
            var it = row.Raw;
            try
            {
                bool changed = Svc.Execution.UpdateItem(Me, Sid, row.TaskItemId, new ItemEditFields
                {
                    CheckCode = it.CheckCode,
                    Post = it.Post,
                    Category = it.Category,
                    ItemName = it.ItemName,
                    CheckStandard = it.CheckStandard,
                    IsRequired = it.IsRequired,
                    SortOrder = it.SortOrder,
                    DefaultRemark = it.DefaultRemark,
                    Supplement = text.Trim()
                }, "更正/补充说明");
                if (!changed)
                {
                    ManagerToast("未填写更正说明");
                    return;
                }
                _editorDirty = false;
                _ctx.NotifyChanged();
                ManagerToast("已追加更正说明，原始内容与来源基线保持不变");
            }
            catch (Exception ex)
            {
                LogService.Error("追加更正说明失败", ex);
                DialogService.Warn(Owner, "新增更正说明", "保存失败：" + ex.Message);
            }
        }

        /// <summary>上下文上传证据：自动关联当前检查项（TaskItemId），复制入集中附件库并记录 SHA-256。</summary>
        private void Evidence_Click(object sender, RoutedEventArgs e)
        {
            var row = ItemGrid.SelectedItem as ItemRow;
            if (row == null || _ctx == null || _ctx.Task == null) return;
            var dlg = new OpenFileDialog
            {
                Title = "选择检查项证据（JPG / PNG / TXT / LOG / CSV）",
                Filter = "允许的附件 (*.jpg;*.jpeg;*.png;*.txt;*.log;*.csv)|*.jpg;*.jpeg;*.png;*.txt;*.log;*.csv|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(Owner) != true) return;
            string note = PromptWindow.Show(Owner, "添加证据", "用途/说明（可选，例如现场照片、测试日志）：", "检查项证据", false, false);
            if (note == null) return;
            try
            {
                var att = Svc.Attachments.AddAttachment(Me, Sid, _ctx.Task.TaskId, dlg.FileName, row.TaskItemId, null, null,
                    string.IsNullOrWhiteSpace(note) ? "检查项证据：" + row.CheckCode : note.Trim());
                _ctx.NotifyChanged();
                ManagerToast("已添加证据：" + att.FileName + "（关联 " + row.CheckCode + "）");
            }
            catch (Exception ex)
            {
                LogService.Error("添加检查项证据失败", ex);
                DialogService.Warn(Owner, "添加证据", "添加失败：" + ex.Message);
            }
        }

        private void Review_Click(object sender, RoutedEventArgs e)
        {
            var row = ItemGrid.SelectedItem as ItemRow;
            if (row == null || !row.IsActive) return;
            var w = new ReviewWindow(row.Raw, row.UserStatus) { Owner = Owner };
            if (w.ShowDialog() != true) return;
            try
            {
                Svc.Execution.AddReview(Me, Sid, row.TaskItemId, w.ResultValue, w.Remark, w.IsBackfill);
                _ctx.NotifyChanged();
                ManagerToast("已记录复核：" + ReviewResults.Display(w.ResultValue));
            }
            catch (Exception ex)
            {
                LogService.Error("记录复核失败", ex);
                DialogService.Warn(Owner, "记录复核", "保存复核记录失败：" + ex.Message);
            }
        }
    }
}
