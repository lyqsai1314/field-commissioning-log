using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using PdfSharp.Pdf.IO;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 归档内容的只读工作台视图：与任务工作台结构一致（现场记录：检查清单/软件更新/问题整改/变更历史/附件；
    /// 查看结果：执行汇总；归档信息：归档校验与报告/人员/会话），所有列表与详情均为只读，不修改原归档文件。
    /// 由归档与统计工作区在右侧工作区中嵌入显示，不再弹出独立窗口。
    /// </summary>
    public partial class ArchiveRecordView : UserControl
    {
        private sealed class AttachmentRowView
        {
            public string FileName { get; set; }
            public string EntryPath { get; set; }
            public long Length { get; set; }
            public string SizeText { get; set; }
            public string TypeSizeText { get; set; }
            public string StatusText { get; set; }
            public Brush StatusFg { get; set; }
            public Brush StatusBg { get; set; }
            public string LinkText { get; set; }
            public string Sha256 { get; set; }
            public bool Missing { get; set; }
        }

        private sealed class FilterOption
        {
            public string Text { get; set; }
            public string Value { get; set; }
            public override string ToString() { return Text; }
        }

        private sealed class ArchiveChecklistRow
        {
            public ReportItemRow Raw { get; set; }
            public string CheckCode { get; set; }
            public string CategoryText { get; set; }
            public string CategoryValue { get; set; }
            public string Name { get; set; }
            public string Standard { get; set; }
            public string DefaultCheckText { get; set; }
            public string DefaultRequiredText { get; set; }
            public string StatusText { get; set; }
            public Brush StatusFg { get; set; }
            public Brush StatusBg { get; set; }
            public string Remark { get; set; }
            public Visibility RemarkVisibility { get { return string.IsNullOrWhiteSpace(Remark) ? Visibility.Collapsed : Visibility.Visible; } }
            public string TimeText { get; set; }
            public string ReviewText { get; set; }
            public string SourceText { get; set; }
            public string ActiveText { get; set; }
            public string OriginText { get; set; }
            public string ChangesText { get; set; }
            public int ChangeCount { get; set; }
            public bool HasTimeAnomaly { get; set; }
            public bool IsActive { get; set; }
        }

        private sealed class ArchiveIssueRow
        {
            public string StatusText { get; set; }
            public bool IsClosed { get; set; }
            public Brush StatusFg { get; set; }
            public Brush StatusBg { get; set; }
            public string Title { get; set; }
            public string LinkText { get; set; }
            public string Owner { get; set; }
            public string UpdateTimeText { get; set; }
            public string MetaText { get; set; }
            public string Description { get; set; }
            public string ProcessText { get; set; }
            public string RetestText { get; set; }
            public string CloseText { get; set; }
            public List<ReportIssueLogRow> Logs { get; set; }
        }

        private sealed class ArchiveEventRow
        {
            public string TimeText { get; set; }
            public string ObjectText { get; set; }
            public string EventText { get; set; }
            public string SummaryText { get; set; }
            public string StatusChangeText { get; set; }
            public string ChangeText { get; set; }
            public string Remark { get; set; }
            public string OperatorText { get; set; }
            public string FlagsText { get; set; }
            public bool IsTimeAnomaly { get; set; }
            public bool IsBackfill { get; set; }
        }

        private sealed class ArchiveReviewRow
        {
            public string TimeText { get; set; }
            public string ObjectText { get; set; }
            public string ResultText { get; set; }
            public string Remark { get; set; }
            public string ReviewerText { get; set; }
            public string FlagsText { get; set; }
        }

        private sealed class ArchiveCategoryRow
        {
            public string Category { get; set; }
            public int Total { get; set; }
            public int Completed { get; set; }
            public int NotCompleted { get; set; }
            public int Abnormal { get; set; }
            public int NotApplicable { get; set; }
            public int Unrecorded { get; set; }
        }

        private sealed class DetailSection
        {
            public string Title { get; set; }
            public bool Expanded { get; set; }
            public List<KeyValuePair<string, string>> Fields { get; set; }
            public List<string> Lines { get; set; }
            public byte[] ImageBytes { get; set; }
            public string ActionText { get; set; }
            public Action Action { get; set; }
            public DetailSection()
            {
                Fields = new List<KeyValuePair<string, string>>();
                Lines = new List<string>();
            }
        }

        private AppServices _svc;
        private string _archivePath;
        private ArchiveVerifyResult _verify;
        private ArchiveTaskPayload _task;
        private ArchiveChecklistPayload _checklist;
        private ArchiveHistoryPayload _history;
        private ArchiveMembersPayload _members;
        private ArchiveUpdatesPayload _updates;
        private ArchiveIssuesPayload _issues;
        private string _tempDir;
        private string _initialCheckCode;
        private string _initialItemName;

        private List<ArchiveChecklistRow> _checklistRows = new List<ArchiveChecklistRow>();
        private List<ArchiveIssueRow> _issueRows = new List<ArchiveIssueRow>();
        private List<ArchiveEventRow> _eventRows = new List<ArchiveEventRow>();
        private List<ArchiveReviewRow> _reviewRows = new List<ArchiveReviewRow>();
        private List<AttachmentRowView> _attachRows = new List<AttachmentRowView>();

        private bool _suppressDetail;
        private bool _suppressFilter;
        private DataGrid _detailSourceGrid;

        public event Action BackRequested;
        public event Action<ArchiveImportResult> ArchiveImported;

        public ArchiveRecordView()
        {
            InitializeComponent();
        }

        public void Initialize(AppServices svc)
        {
            _svc = svc;
        }

        private Window HostWindow { get { return Window.GetWindow(this); } }

        private bool HasArchive { get { return _verify != null; } }

        /// <summary>加载并只读展示指定归档；可选择性定位到某个检查项（统计/执行记录下钻）或条目名称。</summary>
        public void LoadArchive(string path, string initialCheckCode = null, string initialItemName = null)
        {
            CloseDetail();
            CleanupTemp();
            _initialCheckCode = initialCheckCode;
            _initialItemName = initialItemName;
            _archivePath = null;
            _verify = null;
            _task = null;
            _checklist = null;
            _history = null;
            _members = null;
            _updates = null;
            _issues = null;
            _checklistRows = new List<ArchiveChecklistRow>();
            _issueRows = new List<ArchiveIssueRow>();
            _eventRows = new List<ArchiveEventRow>();
            _reviewRows = new List<ArchiveReviewRow>();
            _attachRows = new List<AttachmentRowView>();

            if (string.IsNullOrWhiteSpace(path) || File.Exists(path) == false)
            {
                DialogService.Warn(HostWindow, "打开归档", "归档文件不存在或已被移动：" + (path ?? "（空路径）"));
                return;
            }
            if (_svc == null) return;

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                _verify = _svc.Archives.Verify(path);
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                LogService.Error("验证归档失败", ex);
                DialogService.Error(HostWindow, "打开归档", "验证归档失败：" + ex.Message);
                return;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            _archivePath = path;
            try
            {
                if (!string.IsNullOrEmpty(_verify.TaskJson))
                {
                    _task = JsonHelper.Deserialize<ArchiveTaskPayload>(_verify.TaskJson);
                    if (_task != null) _task.TaskFields = ParseTaskFieldsRaw(_verify.TaskJson);
                }
                if (!string.IsNullOrEmpty(_verify.ChecklistJson)) _checklist = JsonHelper.Deserialize<ArchiveChecklistPayload>(_verify.ChecklistJson);
                if (!string.IsNullOrEmpty(_verify.HistoryJson)) _history = JsonHelper.Deserialize<ArchiveHistoryPayload>(_verify.HistoryJson);
                if (!string.IsNullOrEmpty(_verify.MembersJson)) _members = JsonHelper.Deserialize<ArchiveMembersPayload>(_verify.MembersJson);
                if (!string.IsNullOrEmpty(_verify.UpdatesJson)) _updates = JsonHelper.Deserialize<ArchiveUpdatesPayload>(_verify.UpdatesJson);
                if (!string.IsNullOrEmpty(_verify.IssuesJson)) _issues = JsonHelper.Deserialize<ArchiveIssuesPayload>(_verify.IssuesJson);
            }
            catch (Exception ex)
            {
                LogService.Error("解析归档内容失败", ex);
            }

            MainTabs.SelectedIndex = 0;
            RecordTabs.SelectedIndex = 0;
            if (FilterKeyword != null) FilterKeyword.Text = string.Empty;

            UpdateHeaderAndStatus();
            BuildChecklistRows();
            BuildFilterOptions();
            ApplyChecklistFilter();
            BindUpdates();
            BuildIssueRows();
            BindHistory();
            BuildAttachmentRows();
            BindSummary();
            BindVerifyAndReport();
            UpdateHeaderAndStatus();

            OpenInitialChecklistItem();
        }

        public void CleanupTemp()
        {
            try
            {
                if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
            }
            catch
            {
            }
            _tempDir = null;
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            CloseDetail();
            CleanupTemp();
            if (BackRequested != null) BackRequested();
        }

        private static string TaskField(ArchiveTaskPayload task, params string[] keys)
        {
            if (task == null || task.TaskFields == null) return string.Empty;
            foreach (var k in keys)
            {
                foreach (var kv in task.TaskFields)
                {
                    if (string.Equals(kv.Key, k, StringComparison.Ordinal))
                    {
                        string v = (kv.Value ?? string.Empty).Trim();
                        if (v.Length > 0) return v;
                    }
                }
            }
            return string.Empty;
        }

        /// <summary>局部兼容历史归档 TaskFields（KeyValuePair 反序列化为空键值的存量缺陷）。</summary>
        private static List<KeyValuePair<string, string>> ParseTaskFieldsRaw(string taskJson)
        {
            var fields = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrWhiteSpace(taskJson)) return fields;
            var root = JsonHelper.DeserializeDict(taskJson);
            object raw;
            if (root == null || !root.TryGetValue("TaskFields", out raw) || raw == null) return fields;
            var items = raw as System.Collections.IEnumerable;
            if (items == null) return fields;
            foreach (var item in items)
            {
                var pair = item as Dictionary<string, object>;
                if (pair == null) continue;
                object key, value;
                pair.TryGetValue("Key", out key);
                pair.TryGetValue("Value", out value);
                fields.Add(new KeyValuePair<string, string>(
                    key == null ? string.Empty : Convert.ToString(key),
                    value == null ? string.Empty : Convert.ToString(value)));
            }
            return fields;
        }

        // ===================== 头部 / 校验信息 =====================

        private void UpdateHeaderAndStatus()
        {
            var v = _verify;
            if (v == null) return;
            string taskNo = string.IsNullOrWhiteSpace(v.TaskNo) ? "—" : v.TaskNo;
            string taskName = string.IsNullOrWhiteSpace(v.TaskName) ? "（未命名任务）" : v.TaskName;
            TitleText.Text = taskNo + "  " + taskName;
            TitleText.ToolTip = taskName;

            var meta = new List<string>();
            meta.Add(taskNo);
            string project = TaskField(_task, "项目", "项目名称");
            if (project.Length > 0) meta.Add("项目 " + project);
            string equipment = TaskField(_task, "设备 / 机台", "设备／机台", "机台", "设备", "设备/产线");
            if (equipment.Length > 0) meta.Add(equipment);
            string model = TaskField(_task, "产品型号", "新产品型号", "原产品型号");
            if (model.Length > 0) meta.Add("产品型号 " + model);
            string archiveNo = v.Manifest != null ? v.Manifest.ArchiveNo : null;
            if (!string.IsNullOrWhiteSpace(archiveNo)) meta.Add("归档编号 " + archiveNo);
            if (!string.IsNullOrWhiteSpace(v.ExportedByText)) meta.Add("导出人 " + v.ExportedByText);
            if (!string.IsNullOrWhiteSpace(v.ExportTimeText)) meta.Add("导出时间 " + v.ExportTimeText);
            if (v.Manifest != null) meta.Add("报告版本 R" + v.Manifest.ReportVersion);
            MetaText.Text = string.Join(" · ", meta);
            MetaText.ToolTip = _archivePath;

            if (v.IntegrityOk)
            {
                ArchiveBadge.Background = UiBrushes.SuccessBg;
                ArchiveBadgeText.Foreground = UiBrushes.SuccessFg;
                ArchiveBadgeText.Text = "只读 · 完整性通过";
            }
            else
            {
                ArchiveBadge.Background = UiBrushes.DangerBg;
                ArchiveBadgeText.Foreground = UiBrushes.DangerFg;
                ArchiveBadgeText.Text = "只读 · 完整性异常";
            }
            OpenArchiveFolderBtn.IsEnabled = !string.IsNullOrEmpty(_archivePath);

            ImportCopyBtn.IsEnabled = v.IntegrityOk && v.Manifest != null;
            ImportCopyBtn.ToolTip = v.IntegrityOk
                ? "以归档内的原始清单创建新任务副本（新任务编号自动加“-副本”），原归档不被修改"
                : "归档完整性校验未通过：禁止导入副本";

            if (!v.IntegrityOk)
            {
                FooterHint.Text = "⚠ 归档完整性校验未通过（" + v.IntegrityText + "）：以下内容仅供只读核对，不可作为可信归档使用，且禁止导入新副本。";
                FooterHint.Foreground = UiBrushes.DangerFg;
            }
            else
            {
                FooterHint.Text = "归档为只读：不会修改原归档文件；所有页签单击一行打开只读详情；「导入为新任务副本」会创建新的任务与清单副本。";
                FooterHint.Foreground = UiBrushes.Muted;
            }
        }

        private void OpenArchiveFolder_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_archivePath)) return;
            try
            {
                if (File.Exists(_archivePath)) ShellHelper.RevealFile(_archivePath);
                else
                {
                    string dir = Path.GetDirectoryName(_archivePath);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) ShellHelper.OpenFolder(dir);
                    else DialogService.Warn(HostWindow, "打开归档文件夹", "归档文件及其所在目录都不存在：\n" + _archivePath);
                }
            }
            catch (Exception ex)
            {
                DialogService.Error(HostWindow, "打开归档文件夹", "无法打开归档文件夹：" + ex.Message);
            }
        }

        // ===================== 检查清单 =====================

        private void BuildChecklistRows()
        {
            _checklistRows = new List<ArchiveChecklistRow>();
            if (_checklist == null || _checklist.Items == null) return;
            foreach (var it in _checklist.Items.Where(x => x != null))
            {
                string status = NormalizeStatus(it.StatusText);
                string cat = (it.Category ?? string.Empty).Trim();
                var row = new ArchiveChecklistRow
                {
                    Raw = it,
                    CheckCode = it.CheckCode ?? string.Empty,
                    CategoryText = cat.Length == 0 ? "未分类" : cat,
                    CategoryValue = cat.Length == 0 ? "__NONE__" : cat,
                    Name = it.Name ?? string.Empty,
                    Standard = it.Standard ?? string.Empty,
                    DefaultCheckText = string.IsNullOrWhiteSpace(it.DefaultCheckText) ? "未指定" : it.DefaultCheckText,
                    DefaultRequiredText = string.IsNullOrWhiteSpace(it.DefaultRequiredText) ? "未指定" : it.DefaultRequiredText,
                    StatusText = status,
                    Remark = it.Remark ?? string.Empty,
                    ReviewText = it.ReviewText ?? string.Empty,
                    SourceText = it.SourceText ?? string.Empty,
                    ActiveText = it.ActiveText ?? (it.IsActive ? "有效" : "已撤销"),
                    OriginText = it.OriginText ?? string.Empty,
                    ChangesText = it.ChangesText ?? string.Empty,
                    ChangeCount = it.ChangeCount,
                    HasTimeAnomaly = it.HasTimeAnomaly,
                    IsActive = it.IsActive
                };
                string tag = status == "完成" ? "Completed"
                    : (status == "未完成" ? "NotCompleted"
                    : (status == "异常" ? "Abnormal"
                    : (status == "不适用" ? "NotApplicable" : string.Empty)));
                row.StatusFg = tag.Length == 0 ? UiBrushes.MutedLight : StatusPalette.Foreground(tag);
                row.StatusBg = tag.Length == 0 ? UiBrushes.NeutralBg : StatusPalette.Background(tag);
                var latest = EventsForItem(it)
                    .Select(x => x.TimeText)
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .OrderByDescending(t => t, StringComparer.Ordinal)
                    .FirstOrDefault();
                row.TimeText = string.IsNullOrWhiteSpace(latest) ? "—" : latest;
                _checklistRows.Add(row);
            }
        }

        private static string NormalizeStatus(string status)
        {
            string s = (status ?? string.Empty).Trim();
            if (s == "完成" || s == "未完成" || s == "异常" || s == "不适用") return s;
            return "未记录";
        }

        private IEnumerable<ReportEventRow> EventsForItem(ReportItemRow item)
        {
            if (_history == null || _history.Events == null || item == null) return Enumerable.Empty<ReportEventRow>();
            return _history.Events.Where(e => e != null && MatchesItem(e.Code, e.Name, item));
        }

        private IEnumerable<ReportReviewRow> ReviewsForItem(ReportItemRow item)
        {
            if (_history == null || _history.Reviews == null || item == null) return Enumerable.Empty<ReportReviewRow>();
            return _history.Reviews.Where(r => r != null && MatchesItem(r.Code, r.Name, item));
        }

        private static bool MatchesItem(string code, string name, ReportItemRow item)
        {
            if (item == null) return false;
            if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(item.CheckCode))
                return string.Equals(code.Trim(), item.CheckCode.Trim(), StringComparison.OrdinalIgnoreCase);
            return !string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(item.Name)
                && string.Equals(name.Trim(), item.Name.Trim(), StringComparison.Ordinal);
        }

        private void BuildFilterOptions()
        {
            _suppressFilter = true;
            try
            {
                FilterCategory.Items.Clear();
                FilterCategory.Items.Add(new FilterOption { Text = "全部大类", Value = string.Empty });
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var r in _checklistRows)
                {
                    if (r.CategoryValue == "__NONE__") continue;
                    if (seen.Add(r.CategoryValue)) FilterCategory.Items.Add(new FilterOption { Text = r.CategoryValue, Value = r.CategoryValue });
                }
                if (_checklistRows.Any(r => r.CategoryValue == "__NONE__"))
                    FilterCategory.Items.Add(new FilterOption { Text = "未分类", Value = "__NONE__" });
                FilterCategory.SelectedIndex = 0;

                FilterStatus.Items.Clear();
                FilterStatus.Items.Add(new FilterOption { Text = "全部状态", Value = string.Empty });
                FilterStatus.Items.Add(new FilterOption { Text = "完成", Value = "完成" });
                FilterStatus.Items.Add(new FilterOption { Text = "未完成", Value = "未完成" });
                FilterStatus.Items.Add(new FilterOption { Text = "异常", Value = "异常" });
                FilterStatus.Items.Add(new FilterOption { Text = "不适用", Value = "不适用" });
                FilterStatus.Items.Add(new FilterOption { Text = "未记录", Value = "未记录" });
                FilterStatus.SelectedIndex = 0;
            }
            finally
            {
                _suppressFilter = false;
            }
        }

        private void ChecklistFilter_Changed(object sender, RoutedEventArgs e)
        {
            if (_suppressFilter) return;
            if (KeywordHint != null) KeywordHint.Visibility = string.IsNullOrEmpty(FilterKeyword.Text) ? Visibility.Visible : Visibility.Collapsed;
            ApplyChecklistFilter();
        }

        private void ClearChecklistFilter_Click(object sender, RoutedEventArgs e)
        {
            _suppressFilter = true;
            try
            {
                FilterCategory.SelectedIndex = 0;
                FilterStatus.SelectedIndex = 0;
                FilterKeyword.Text = string.Empty;
                if (KeywordHint != null) KeywordHint.Visibility = Visibility.Visible;
            }
            finally
            {
                _suppressFilter = false;
            }
            ApplyChecklistFilter();
        }

        private void ResetChecklistFilters()
        {
            _suppressFilter = true;
            try
            {
                if (FilterCategory.Items.Count > 0) FilterCategory.SelectedIndex = 0;
                if (FilterStatus.Items.Count > 0) FilterStatus.SelectedIndex = 0;
                FilterKeyword.Text = string.Empty;
                if (KeywordHint != null) KeywordHint.Visibility = Visibility.Visible;
            }
            finally
            {
                _suppressFilter = false;
            }
            ApplyChecklistFilter();
        }

        private void ApplyChecklistFilter()
        {
            if (_checklistRows == null) return;
            string cat = (FilterCategory.SelectedItem as FilterOption) != null ? ((FilterOption)FilterCategory.SelectedItem).Value : string.Empty;
            string status = (FilterStatus.SelectedItem as FilterOption) != null ? ((FilterOption)FilterStatus.SelectedItem).Value : string.Empty;
            string kw = (FilterKeyword.Text ?? string.Empty).Trim();
            var view = _checklistRows.Where(r =>
                    (cat.Length == 0 || string.Equals(r.CategoryValue, cat, StringComparison.OrdinalIgnoreCase))
                    && (status.Length == 0 || string.Equals(r.StatusText, status, StringComparison.Ordinal))
                    && (kw.Length == 0
                        || (r.Name ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                        || (r.Standard ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                        || (r.Remark ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                        || (r.CheckCode ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0))
                .ToList();

            _suppressDetail = true;
            try
            {
                ChecklistGrid.ItemsSource = view;
                ChecklistGrid.SelectedItem = null;
            }
            finally
            {
                _suppressDetail = false;
            }
            int done = view.Count(r => r.StatusText == "完成");
            int notDone = view.Count(r => r.StatusText == "未完成");
            int abnormal = view.Count(r => r.StatusText == "异常");
            int na = view.Count(r => r.StatusText == "不适用");
            int unrec = view.Count(r => r.StatusText == "未记录");
            ChecklistCountText.Text = view.Count == _checklistRows.Count
                ? "共 " + view.Count + " 项"
                : "共 " + view.Count + " 项（全部 " + _checklistRows.Count + " 项）";
            ChecklistStatsText.Text = "完成 " + done + " · 未完成 " + notDone + " · 异常 " + abnormal
                + " · 不适用 " + na + " · 未记录 " + unrec;
            ChecklistEmptyHint.Text = _checklistRows.Count == 0 ? "归档中没有检查项记录" : "没有符合筛选条件的检查项";
            ChecklistEmptyHint.Visibility = view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ChecklistGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = ChecklistGrid.SelectedItem as ArchiveChecklistRow;
            if (row == null) return;
            _detailSourceGrid = ChecklistGrid;
            ShowChecklistDetail(row);
        }

        private void OpenInitialChecklistItem()
        {
            if (string.IsNullOrWhiteSpace(_initialCheckCode) && string.IsNullOrWhiteSpace(_initialItemName)) return;
            if (_checklist == null || _checklist.Items == null) return;
            var items = _checklist.Items.Where(x => x != null).ToList();
            ReportItemRow target = null;
            bool hasCodeMatch = false;
            if (!string.IsNullOrWhiteSpace(_initialCheckCode))
            {
                var codeMatches = items.Where(x => string.Equals(x.CheckCode, _initialCheckCode, StringComparison.OrdinalIgnoreCase)).ToList();
                hasCodeMatch = codeMatches.Count > 0;
                if (!string.IsNullOrWhiteSpace(_initialItemName))
                {
                    var exact = codeMatches.Where(x => string.Equals(x.Name, _initialItemName, StringComparison.Ordinal)).ToList();
                    if (exact.Count == 1) target = exact[0];
                }
                if (target == null && codeMatches.Count == 1) target = codeMatches[0];
            }
            if (target == null && !hasCodeMatch && !string.IsNullOrWhiteSpace(_initialItemName))
            {
                var nameMatches = items.Where(x => string.Equals(x.Name, _initialItemName, StringComparison.Ordinal)).ToList();
                if (nameMatches.Count == 1) target = nameMatches[0];
            }
            if (target == null) return;
            var row = _checklistRows.FirstOrDefault(x => ReferenceEquals(x.Raw, target));
            if (row == null) return;

            _suppressFilter = true;
            try
            {
                var wanted = row.CategoryValue;
                foreach (var obj in FilterCategory.Items)
                {
                    var opt = obj as FilterOption;
                    if (opt != null && string.Equals(opt.Value, wanted, StringComparison.OrdinalIgnoreCase)) { FilterCategory.SelectedItem = opt; break; }
                }
                if (FilterStatus.Items.Count > 0) FilterStatus.SelectedIndex = 0;
                FilterKeyword.Text = string.Empty;
            }
            finally
            {
                _suppressFilter = false;
            }
            ApplyChecklistFilter();
            MainTabs.SelectedItem = RecordTabItem;
            RecordTabs.SelectedItem = ChecklistTabItem;
            var visible = ChecklistGrid.ItemsSource as IEnumerable<ArchiveChecklistRow>;
            if (visible != null && visible.Contains(row))
            {
                _suppressDetail = true;
                ChecklistGrid.SelectedItem = row;
                _suppressDetail = false;
                ChecklistGrid.ScrollIntoView(row);
                _detailSourceGrid = ChecklistGrid;
                ShowChecklistDetail(row);
            }
        }

        private void ShowChecklistDetail(ArchiveChecklistRow row)
        {
            if (row == null) return;
            var item = row.Raw;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("检查标准 / 说明", row.Standard),
                KV("执行状态", row.StatusText),
                KV("备注 / 问题说明", string.IsNullOrWhiteSpace(row.Remark) ? "—" : row.Remark),
                KV("最近记录时间", row.TimeText),
                KV("复核结论", V(row.ReviewText)),
                KV("来源", V(row.SourceText)),
                KV("有效性", V(row.ActiveText))
            };
            var sections = new List<DetailSection>();
            var info = new DetailSection { Title = "检查要求与来源信息", Expanded = false };
            info.Fields.Add(KV("检查编号", V(row.CheckCode)));
            info.Fields.Add(KV("检测大类", row.CategoryText));
            info.Fields.Add(KV("默认检查", row.DefaultCheckText));
            info.Fields.Add(KV("默认必加", row.DefaultRequiredText));
            info.Fields.Add(KV("来源基线（导入原文）", row.OriginText));
            info.Fields.Add(KV("个人变更 / 补充", string.IsNullOrWhiteSpace(row.ChangesText) ? "无" : row.ChangesText));
            sections.Add(info);

            var events = EventsForItem(item).ToList();
            var hist = new DetailSection { Title = "记录历史（" + events.Count + " 条）", Expanded = true };
            if (events.Count == 0) hist.Lines.Add("该条目没有记录事件。");
            else
            {
                foreach (var ev in events)
                {
                    var detail = new List<string>();
                    if (!string.IsNullOrWhiteSpace(ev.StatusChangeText)) detail.Add(ev.StatusChangeText.Trim());
                    if (!string.IsNullOrWhiteSpace(ev.ChangeText)) detail.Add(ev.ChangeText.Trim());
                    if (!string.IsNullOrWhiteSpace(ev.Remark)) detail.Add(ev.Remark.Trim());
                    string text = "· " + V(ev.TimeText) + " ｜ " + V(ev.EventText) + " ｜ " + V(ev.OperatorText);
                    if (detail.Count > 0) text += "\n   " + string.Join("；", detail);
                    if (!string.IsNullOrWhiteSpace(ev.FlagsText)) text += " ｜ " + ev.FlagsText;
                    hist.Lines.Add(text);
                }
            }
            sections.Add(hist);

            var reviews = ReviewsForItem(item).ToList();
            if (reviews.Count > 0)
            {
                var reviewSec = new DetailSection { Title = "复核记录（" + reviews.Count + " 条）", Expanded = false };
                foreach (var rv in reviews)
                {
                    reviewSec.Lines.Add("· " + V(rv.TimeText) + " ｜ " + V(rv.ResultText) + " ｜ " + V(rv.ReviewerText)
                        + (string.IsNullOrWhiteSpace(rv.Remark) ? string.Empty : " ｜ " + rv.Remark)
                        + (string.IsNullOrWhiteSpace(rv.FlagsText) ? string.Empty : " ｜ " + rv.FlagsText));
                }
                sections.Add(reviewSec);
            }
            if (row.HasTimeAnomaly)
            {
                var anomaly = new DetailSection { Title = "审计标记", Expanded = true };
                anomaly.Fields.Add(KV("标记", "时间异常（记录时系统时间发生回拨/前拨，按审计口径保留）"));
                sections.Add(anomaly);
            }
            ShowDetail("检查项", row.Name, V(row.CheckCode) + " · " + row.CategoryText, fields, sections.ToArray());
        }

        // ===================== 软件更新 =====================

        private void BindUpdates()
        {
            var list = _updates != null && _updates.Updates != null
                ? _updates.Updates.Where(x => x != null).ToList()
                : new List<ReportUpdateRow>();
            _suppressDetail = true;
            try
            {
                UpdateGrid.ItemsSource = list;
                UpdateGrid.SelectedItem = null;
            }
            finally
            {
                _suppressDetail = false;
            }
            UpdateCountText.Text = "共 " + list.Count + " 条";
            UpdateEmptyHint.Visibility = list.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void UpdateGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = UpdateGrid.SelectedItem as ReportUpdateRow;
            if (row == null) return;
            _detailSourceGrid = UpdateGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("操作类型", V(row.OperationText)),
                KV("版本变化", row.VersionText),
                KV("产品型号", row.ModelText),
                KV("结果", row.ResultText),
                KV("操作人", row.OperatorText),
                KV("时间", row.TimeText),
                KV("更新内容 / 备注 / 修改历史", row.Remark)
            };
            var sec = new DetailSection { Title = "部署与文件信息", Expanded = false };
            sec.Fields.Add(KV("安装 / 备份路径", row.PathsText));
            sec.Fields.Add(KV("更新文件", row.FileText));
            if (row.IsTimeAnomaly)
            {
                var anomaly = new DetailSection { Title = "审计标记", Expanded = false };
                anomaly.Fields.Add(KV("标记", "时间异常（记录时系统时间发生回拨/前拨，按审计口径保留）"));
                ShowDetail("软件更新", row.SoftwareName, V(row.TimeText) + " · " + V(row.OperationText), fields, sec, anomaly);
                return;
            }
            ShowDetail("软件更新", row.SoftwareName, V(row.TimeText) + " · " + V(row.OperationText), fields, sec);
        }

        // ===================== 问题整改 =====================

        private static string ExtractMetaField(string meta, string key)
        {
            if (string.IsNullOrWhiteSpace(meta)) return string.Empty;
            foreach (var part in meta.Split(new[] { " · " }, StringSplitOptions.None))
            {
                string p = part.Trim();
                if (p.StartsWith(key + ": ", StringComparison.Ordinal)) return p.Substring((key + ": ").Length).Trim();
                if (p.StartsWith(key + "：", StringComparison.Ordinal)) return p.Substring((key + "：").Length).Trim();
            }
            return string.Empty;
        }

        private static string ExtractLinkedText(string meta)
        {
            if (string.IsNullOrWhiteSpace(meta)) return string.Empty;
            var parts = meta.Split(new[] { " · " }, StringSplitOptions.None);
            for (int i = 0; i < parts.Length; i++)
            {
                string p = parts[i].Trim();
                if (p.StartsWith("状态:", StringComparison.Ordinal) || p.StartsWith("状态：", StringComparison.Ordinal))
                    return i + 1 < parts.Length ? string.Join(" · ", parts.Skip(i + 1)).Trim() : string.Empty;
            }
            return string.Empty;
        }

        private void BuildIssueRows()
        {
            _issueRows = new List<ArchiveIssueRow>();
            if (_issues == null || _issues.Issues == null) return;
            foreach (var iss in _issues.Issues.Where(x => x != null))
            {
                string owner = ExtractMetaField(iss.MetaText, "责任人");
                string foundTime = ExtractMetaField(iss.MetaText, "发现时间");
                string link = ExtractLinkedText(iss.MetaText);
                string latestLogTime = null;
                if (iss.Logs != null)
                {
                    latestLogTime = iss.Logs.Where(l => l != null && !string.IsNullOrWhiteSpace(l.TimeText))
                        .Select(l => l.TimeText)
                        .OrderByDescending(t => t, StringComparer.Ordinal)
                        .FirstOrDefault();
                }
                string updateTime = !string.IsNullOrWhiteSpace(latestLogTime) ? latestLogTime : foundTime;
                _issueRows.Add(new ArchiveIssueRow
                {
                    IsClosed = iss.IsClosed,
                    StatusText = iss.IsClosed ? "已关闭" : "处理中",
                    StatusFg = iss.IsClosed ? UiBrushes.SuccessFg : UiBrushes.WarningFg,
                    StatusBg = iss.IsClosed ? UiBrushes.SuccessBg : UiBrushes.WarningBg,
                    Title = iss.Title ?? string.Empty,
                    LinkText = string.IsNullOrWhiteSpace(link) ? "—" : link,
                    Owner = (string.IsNullOrWhiteSpace(owner) || owner == "未指定") ? "—" : owner,
                    UpdateTimeText = string.IsNullOrWhiteSpace(updateTime) ? "—" : updateTime,
                    MetaText = iss.MetaText ?? string.Empty,
                    Description = iss.Description ?? string.Empty,
                    ProcessText = iss.ProcessText ?? string.Empty,
                    RetestText = iss.RetestText ?? string.Empty,
                    CloseText = iss.CloseText ?? string.Empty,
                    Logs = iss.Logs ?? new List<ReportIssueLogRow>()
                });
            }
            _suppressDetail = true;
            try
            {
                IssueGrid.ItemsSource = _issueRows;
                IssueGrid.SelectedItem = null;
            }
            finally
            {
                _suppressDetail = false;
            }
            IssueCountText.Text = "共 " + _issueRows.Count + " 条（未关闭 " + _issueRows.Count(x => !x.IsClosed) + " 条）";
            IssueEmptyHint.Visibility = _issueRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void IssueGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = IssueGrid.SelectedItem as ArchiveIssueRow;
            if (row == null) return;
            _detailSourceGrid = IssueGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("状态", row.StatusText),
                KV("负责人", row.Owner),
                KV("更新时间", row.UpdateTimeText),
                KV("发现信息 / 关联检查项", row.MetaText),
                KV("问题描述", row.Description),
                KV("处理过程 / 结论", row.ProcessText),
                KV("复测结果", row.RetestText),
                KV("关闭信息", row.CloseText)
            };
            var sec = new DetailSection { Title = "处理日志（" + row.Logs.Count + " 条）", Expanded = true };
            if (row.Logs.Count > 0)
            {
                foreach (var l in row.Logs.Where(x => x != null))
                {
                    sec.Lines.Add("· " + V(l.TimeText) + " ｜ " + V(l.ActionText) + " ｜ " + V(l.OperatorText)
                        + (string.IsNullOrEmpty(l.FlagsText) ? string.Empty : " ｜ " + l.FlagsText)
                        + (string.IsNullOrWhiteSpace(l.Detail) ? string.Empty : "\n   " + l.Detail.Replace("\r", string.Empty).Replace("\n", " ")));
                }
            }
            else
            {
                sec.Lines.Add("无处理日志记录。");
            }
            ShowDetail("问题整改", row.Title, row.StatusText + " · " + V(row.LinkText), fields, sec);
        }

        // ===================== 变更历史 =====================

        private void BindHistory()
        {
            var events = _history != null && _history.Events != null ? _history.Events.Where(x => x != null).ToList() : new List<ReportEventRow>();
            var reviews = _history != null && _history.Reviews != null ? _history.Reviews.Where(x => x != null).ToList() : new List<ReportReviewRow>();
            _eventRows = events.Select(e =>
            {
                string obj = ((e.Code ?? string.Empty) + " " + (e.Name ?? string.Empty)).Trim();
                string summary = ((e.StatusChangeText ?? string.Empty) + " " + (e.ChangeText ?? string.Empty)).Trim();
                if (summary.Length == 0) summary = e.Remark ?? string.Empty;
                return new ArchiveEventRow
                {
                    TimeText = e.TimeText ?? string.Empty,
                    ObjectText = obj.Length == 0 ? "—" : obj,
                    EventText = e.EventText ?? string.Empty,
                    SummaryText = summary,
                    StatusChangeText = e.StatusChangeText ?? string.Empty,
                    ChangeText = e.ChangeText ?? string.Empty,
                    Remark = e.Remark ?? string.Empty,
                    OperatorText = e.OperatorText ?? string.Empty,
                    FlagsText = e.FlagsText ?? string.Empty,
                    IsTimeAnomaly = e.IsTimeAnomaly,
                    IsBackfill = e.IsBackfill
                };
            }).ToList();
            _reviewRows = reviews.Select(r =>
            {
                string obj = ((r.Code ?? string.Empty) + " " + (r.Name ?? string.Empty)).Trim();
                return new ArchiveReviewRow
                {
                    TimeText = r.TimeText ?? string.Empty,
                    ObjectText = obj.Length == 0 ? "—" : obj,
                    ResultText = r.ResultText ?? string.Empty,
                    Remark = r.Remark ?? string.Empty,
                    ReviewerText = r.ReviewerText ?? string.Empty,
                    FlagsText = r.FlagsText ?? string.Empty
                };
            }).ToList();

            _suppressDetail = true;
            try
            {
                EventGrid.ItemsSource = _eventRows;
                EventGrid.SelectedItem = null;
                ReviewGrid.ItemsSource = _reviewRows;
                ReviewGrid.SelectedItem = null;
            }
            finally
            {
                _suppressDetail = false;
            }
            if (EventsTab != null) EventsTab.IsChecked = true;
            ApplyHistoryMode();
        }

        private void HistoryMode_Checked(object sender, RoutedEventArgs e)
        {
            if (EventGrid == null) return;
            ApplyHistoryMode();
        }

        private void ApplyHistoryMode()
        {
            if (EventGrid == null || ReviewGrid == null) return;
            bool eventMode = EventsTab == null || EventsTab.IsChecked != false;
            EventGrid.Visibility = eventMode ? Visibility.Visible : Visibility.Collapsed;
            ReviewGrid.Visibility = eventMode ? Visibility.Collapsed : Visibility.Visible;
            HistoryCountText.Text = eventMode
                ? "操作事件 " + _eventRows.Count + " 条"
                : "复核记录 " + _reviewRows.Count + " 条";
            HistoryEmptyHint.Visibility = (eventMode ? _eventRows.Count : _reviewRows.Count) == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void EventGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = EventGrid.SelectedItem as ArchiveEventRow;
            if (row == null) return;
            _detailSourceGrid = EventGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("对象", row.ObjectText),
                KV("事件类型", row.EventText),
                KV("状态变化", row.StatusChangeText),
                KV("变更内容（旧值 → 新值）", row.ChangeText),
                KV("说明 / 备注", row.Remark),
                KV("操作人", row.OperatorText),
                KV("时间", row.TimeText),
                KV("标记", string.IsNullOrEmpty(row.FlagsText) ? "无" : row.FlagsText)
            };
            ShowDetail("操作事件", row.EventText + " · " + row.ObjectText, V(row.TimeText) + " · " + V(row.OperatorText), fields);
        }

        private void ReviewGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = ReviewGrid.SelectedItem as ArchiveReviewRow;
            if (row == null) return;
            _detailSourceGrid = ReviewGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("对象", row.ObjectText),
                KV("复核结果", row.ResultText),
                KV("复核说明", row.Remark),
                KV("复核人", row.ReviewerText),
                KV("时间", row.TimeText),
                KV("标记", string.IsNullOrEmpty(row.FlagsText) ? "无" : row.FlagsText)
            };
            ShowDetail("复核记录", row.ResultText + " · " + row.ObjectText, V(row.TimeText) + " · " + V(row.ReviewerText), fields);
        }

        // ===================== 附件 =====================

        private void BuildAttachmentRows()
        {
            _attachRows = new List<AttachmentRowView>();
            if (_verify != null && _verify.Manifest != null && _verify.Manifest.Attachments != null)
            {
                foreach (var a in _verify.Manifest.Attachments.Where(x => x != null))
                {
                    string ext = (Path.GetExtension(a.FileName ?? string.Empty) ?? string.Empty).TrimStart('.').ToUpperInvariant();
                    if (ext.Length == 0) ext = "文件";
                    string size = a.Missing ? "—" : FormatSize(a.Length);
                    _attachRows.Add(new AttachmentRowView
                    {
                        FileName = a.FileName ?? string.Empty,
                        EntryPath = a.EntryPath,
                        Length = a.Length,
                        SizeText = size,
                        TypeSizeText = ext + " · " + size,
                        StatusText = a.Missing ? "缺失（归档时已缺失）" : "原件已归档",
                        StatusFg = a.Missing ? UiBrushes.DangerFg : UiBrushes.SuccessFg,
                        StatusBg = a.Missing ? UiBrushes.DangerBg : UiBrushes.SuccessBg,
                        LinkText = string.IsNullOrEmpty(a.LinkText) ? "任务级资料" : a.LinkText,
                        Sha256 = a.Sha256,
                        Missing = a.Missing
                    });
                }
            }
            _suppressDetail = true;
            try
            {
                AttachGrid.ItemsSource = _attachRows;
                AttachGrid.SelectedItem = null;
            }
            finally
            {
                _suppressDetail = false;
            }
            int missing = _attachRows.Count(x => x.Missing);
            AttachCountText.Text = "共 " + _attachRows.Count + " 个";
            AttachInfoText.Text = "归档内附件 " + _attachRows.Count + " 个" + (missing > 0 ? "（归档时已缺失 " + missing + " 个）" : string.Empty)
                + " · 原件封装在 .fclogx 归档包内，只读预览或以受控临时副本打开，不修改原归档。";
            AttachEmptyHint.Visibility = _attachRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void AttachGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = AttachGrid.SelectedItem as AttachmentRowView;
            if (row == null) return;
            _detailSourceGrid = AttachGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("文件名", row.FileName),
                KV("关联业务对象", row.LinkText),
                KV("类型 / 大小", row.TypeSizeText),
                KV("状态", row.StatusText),
                KV("SHA-256", row.Sha256)
            };
            var sections = new List<DetailSection>();
            byte[] bytes = null;
            bool hasBytes = !row.Missing && !string.IsNullOrEmpty(row.EntryPath) && _verify != null && _verify.Files != null
                && _verify.Files.TryGetValue(row.EntryPath, out bytes) && bytes != null;
            if (!hasBytes)
            {
                var sec = new DetailSection { Title = "归档内容说明", Expanded = true };
                sec.Lines.Add("归档中缺少该附件原件（导出归档时源文件已缺失），仅保留索引信息；无法预览或打开。");
                sections.Add(sec);
            }
            else
            {
                string ext = (Path.GetExtension(row.FileName) ?? string.Empty).ToLowerInvariant();
                var sec = new DetailSection { Title = "只读预览 / 打开", Expanded = true };
                if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif")
                {
                    sec.ImageBytes = bytes;
                }
                else if (ext == ".txt" || ext == ".log" || ext == ".csv")
                {
                    string text = DecodeText(bytes);
                    if (text.Length > 4000) text = text.Substring(0, 4000) + "\n…（内容过长，仅预览前 4000 字符）";
                    sec.Lines.Add(text);
                }
                else
                {
                    sec.Lines.Add("该类型（" + ext + "）不支持内嵌预览，可使用下方按钮以受控临时副本只读打开。");
                }
                var captured = row;
                sec.ActionText = "用系统程序打开（受控临时副本）";
                sec.Action = () => OpenAttachRow(captured);
                sections.Add(sec);
            }
            ShowDetail("附件", row.FileName, V(row.LinkText) + " · " + V(row.TypeSizeText) + " · " + V(row.StatusText), fields, sections.ToArray());
        }

        private static string DecodeText(byte[] bytes)
        {
            try
            {
                var utf8Strict = new UTF8Encoding(false, true);
                int offset = (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) ? 3 : 0;
                return utf8Strict.GetString(bytes, offset, bytes.Length - offset);
            }
            catch
            {
                try { return Encoding.Default.GetString(bytes); } catch { return "(无法解码文本内容)"; }
            }
        }

        private string EnsureTempDir()
        {
            if (string.IsNullOrEmpty(_tempDir))
            {
                _tempDir = Path.Combine(Path.GetTempPath(), "FieldCommissioningLog", "ArchivePreview", Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(_tempDir);
            }
            return _tempDir;
        }

        private string ExtractToTemp(string entryPath, string fileName)
        {
            byte[] bytes;
            if (_verify == null || _verify.Files == null || !_verify.Files.TryGetValue(entryPath, out bytes)) return null;
            string safe = ArchiveService.SafeFileName(Path.GetFileName(fileName));
            string p = Path.Combine(EnsureTempDir(), safe);
            File.WriteAllBytes(p, bytes);
            return p;
        }

        private void OpenAttachRow(AttachmentRowView row)
        {
            if (row == null || row.Missing) return;
            string p = ExtractToTemp(row.EntryPath, row.FileName);
            if (p == null)
            {
                DialogService.Warn(HostWindow, "打开附件", "归档中缺少该附件原件，无法打开。");
                return;
            }
            ShellHelper.OpenFile(p);
        }

        private void OpenPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string taskNo = (ArchiveService.SafeFileName(_verify != null ? (_verify.TaskNo ?? string.Empty) : string.Empty) ?? string.Empty).Trim();
                string pdfName = (taskNo.Length > 0 ? taskNo : "归档报告") + "_完整报告.pdf";
                string p = ExtractToTemp(ArchiveFormat.ReportPath, pdfName);
                if (p == null)
                {
                    DialogService.Warn(HostWindow, "打开 PDF", "归档中没有可打开的 PDF 报告。");
                    return;
                }
                ShellHelper.OpenFile(p);
            }
            catch (Exception ex)
            {
                DialogService.Error(HostWindow, "打开 PDF", "无法打开归档内 PDF：" + ex.Message);
            }
        }

        // ===================== 查看结果（执行汇总） =====================

        private void BindSummary()
        {
            var active = _checklistRows.Where(r => r.IsActive).ToList();
            int total = active.Count;
            int done = active.Count(r => r.StatusText == "完成");
            int notDone = active.Count(r => r.StatusText == "未完成");
            int abnormal = active.Count(r => r.StatusText == "异常");
            int na = active.Count(r => r.StatusText == "不适用");
            int unrec = active.Count(r => r.StatusText == "未记录");

            SummaryDoneText.Text = done.ToString();
            SummaryNotDoneText.Text = notDone.ToString();
            SummaryAbnormalText.Text = abnormal.ToString();
            SummaryTotalText.Text = total.ToString();
            SummarySubTitle.Text = "共 " + total + " 项有效检查";

            double denom = Math.Max(1, total);
            SumSegDone.Width = new GridLength(done * 100.0 / denom, GridUnitType.Star);
            SumSegNotDone.Width = new GridLength(notDone * 100.0 / denom, GridUnitType.Star);
            SumSegAbnormal.Width = new GridLength(abnormal * 100.0 / denom, GridUnitType.Star);
            SumSegNA.Width = new GridLength(na * 100.0 / denom, GridUnitType.Star);
            SumSegUnrec.Width = new GridLength(unrec * 100.0 / denom, GridUnitType.Star);

            BuildSummaryLegend(done, notDone, abnormal, na, unrec);
            int? rate = ArchiveStatsRules.CompletionRate(total, done, na);
            int effective = Math.Max(0, total - na);
            SummaryRateText.Text = rate.HasValue
                ? "完成率 " + rate.Value + "%（完成 " + done + " / 有效 " + effective + " 项；不适用不计入分母）· 点击图例可按状态查看清单"
                : "无法形成有效完成率（无有效检查项）";

            int updateCount = _updates != null && _updates.Updates != null ? _updates.Updates.Count(x => x != null) : 0;
            int issueCount = _issueRows.Count;
            int openIssues = _issueRows.Count(x => !x.IsClosed);
            int eventsCount = _eventRows.Count;
            int reviewsCount = _reviewRows.Count;
            SummaryOverviewText.Text = "其他记录：软件更新 " + updateCount + " 条　·　问题整改 " + issueCount + " 条（未关闭 " + openIssues + " 条）"
                + "　·　附件 " + _attachRows.Count + " 个　·　变更事件 " + eventsCount + " 条　·　复核 " + reviewsCount + " 条";

            var pending = active.Where(r => r.StatusText == "异常" || r.StatusText == "未完成")
                .OrderByDescending(r => r.StatusText == "异常")
                .ToList();
            _suppressDetail = true;
            try
            {
                SummaryPendingList.ItemsSource = pending;
                SummaryPendingList.SelectedItem = null;
            }
            finally
            {
                _suppressDetail = false;
            }
            SummaryPendingEmpty.Visibility = pending.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            var cats = new List<ArchiveCategoryRow>();
            var order = new List<string>();
            var map = new Dictionary<string, ArchiveCategoryRow>(StringComparer.Ordinal);
            foreach (var r in active)
            {
                string cat = r.CategoryText;
                ArchiveCategoryRow cr;
                if (!map.TryGetValue(cat, out cr))
                {
                    cr = new ArchiveCategoryRow { Category = cat };
                    map[cat] = cr;
                    order.Add(cat);
                }
                cr.Total++;
                switch (r.StatusText)
                {
                    case "完成": cr.Completed++; break;
                    case "未完成": cr.NotCompleted++; break;
                    case "异常": cr.Abnormal++; break;
                    case "不适用": cr.NotApplicable++; break;
                    default: cr.Unrecorded++; break;
                }
            }
            foreach (var cat in order) cats.Add(map[cat]);
            _suppressDetail = true;
            try
            {
                SummaryCategoryGrid.ItemsSource = cats;
                SummaryCategoryGrid.SelectedItem = null;
            }
            finally
            {
                _suppressDetail = false;
            }
            SummaryCategoryEmpty.Visibility = cats.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (SummaryCategoryPanel != null) SummaryCategoryPanel.Visibility = Visibility.Collapsed;
            if (SummaryCategoryHint != null) SummaryCategoryHint.Text = "点击展开";
            if (SummaryCategoryChevron != null) SummaryCategoryChevron.RenderTransform = new RotateTransform(-90);
        }

        private void BuildSummaryLegend(int done, int notDone, int abnormal, int na, int unrec)
        {
            SummaryLegendPanel.Children.Clear();
            AddLegendItem("完成", done, "BrushSuccess", true);
            AddLegendItem("未完成", notDone, "BrushWarning", true);
            AddLegendItem("异常", abnormal, "BrushDanger", true);
            AddLegendItem("不适用", na, "BrushTextMuted", true);
            AddLegendItem("未记录", unrec, "BrushSurfaceAlt", false);
        }

        private void AddLegendItem(string label, int count, string brushKey, bool muted)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2), Cursor = Cursors.Hand, Background = Brushes.Transparent };
            item.Tag = label;
            item.ToolTip = "点击查看全部" + label + "检查项";
            item.PreviewMouseLeftButtonDown += SummaryLegend_Click;
            Brush brush;
            try { brush = (Brush)FindResource(brushKey); } catch { brush = Brushes.Gray; }
            item.Children.Add(new Border
            {
                Width = 10, Height = 10, CornerRadius = new CornerRadius(3),
                Background = brush,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = muted ? 0.35 : 1
            });
            item.Children.Add(new TextBlock
            {
                Text = " " + label + " " + count,
                FontSize = 12.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("BrushTextSecondary")
            });
            SummaryLegendPanel.Children.Add(item);
        }

        private void SummaryLegend_Click(object sender, MouseButtonEventArgs e)
        {
            var fe = sender as FrameworkElement;
            string label = fe != null ? fe.Tag as string : null;
            if (string.IsNullOrEmpty(label)) return;
            FocusChecklistByStatus(label);
        }

        private void SummaryStat_Click(object sender, MouseButtonEventArgs e)
        {
            var fe = sender as FrameworkElement;
            string tag = fe != null ? fe.Tag as string : null;
            FocusChecklistByStatus(tag == "ALL" ? string.Empty : tag);
        }

        private void SummaryPendingList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = SummaryPendingList.SelectedItem as ArchiveChecklistRow;
            if (row == null) return;
            _suppressDetail = true;
            try { SummaryPendingList.SelectedItem = null; }
            finally { _suppressDetail = false; }
            ResetChecklistFilters();
            MainTabs.SelectedItem = RecordTabItem;
            RecordTabs.SelectedItem = ChecklistTabItem;
            var visible = ChecklistGrid.ItemsSource as IEnumerable<ArchiveChecklistRow>;
            if (visible != null && visible.Contains(row))
            {
                _suppressDetail = true;
                ChecklistGrid.SelectedItem = row;
                _suppressDetail = false;
                ChecklistGrid.ScrollIntoView(row);
                _detailSourceGrid = ChecklistGrid;
                ShowChecklistDetail(row);
            }
        }

        private void SummaryCategoryToggle_Click(object sender, MouseButtonEventArgs e)
        {
            bool expand = SummaryCategoryPanel.Visibility != Visibility.Visible;
            SummaryCategoryPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            SummaryCategoryHint.Text = expand ? "点击收起" : "点击展开";
            SummaryCategoryChevron.RenderTransform = new RotateTransform(expand ? 0 : -90);
            e.Handled = true;
        }

        private void SummaryCategoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = SummaryCategoryGrid.SelectedItem as ArchiveCategoryRow;
            if (row == null) return;
            _suppressDetail = true;
            try { SummaryCategoryGrid.SelectedItem = null; }
            finally { _suppressDetail = false; }
            FocusChecklistByCategory(row.Category);
        }

        private void FocusChecklistByStatus(string status)
        {
            _suppressFilter = true;
            try
            {
                if (FilterCategory.Items.Count > 0) FilterCategory.SelectedIndex = 0;
                int idx = 0;
                for (int i = 0; i < FilterStatus.Items.Count; i++)
                {
                    var opt = FilterStatus.Items[i] as FilterOption;
                    if (opt != null && string.Equals(opt.Value, status ?? string.Empty, StringComparison.Ordinal)) { idx = i; break; }
                }
                FilterStatus.SelectedIndex = idx;
                FilterKeyword.Text = string.Empty;
                if (KeywordHint != null) KeywordHint.Visibility = Visibility.Visible;
            }
            finally
            {
                _suppressFilter = false;
            }
            ApplyChecklistFilter();
            MainTabs.SelectedItem = RecordTabItem;
            RecordTabs.SelectedItem = ChecklistTabItem;
        }

        private void FocusChecklistByCategory(string category)
        {
            string wanted = category == "未分类" ? "__NONE__" : category;
            _suppressFilter = true;
            try
            {
                int idx = 0;
                for (int i = 0; i < FilterCategory.Items.Count; i++)
                {
                    var opt = FilterCategory.Items[i] as FilterOption;
                    if (opt != null && string.Equals(opt.Value, wanted ?? string.Empty, StringComparison.OrdinalIgnoreCase)) { idx = i; break; }
                }
                FilterCategory.SelectedIndex = idx;
                FilterStatus.SelectedIndex = 0;
                FilterKeyword.Text = string.Empty;
                if (KeywordHint != null) KeywordHint.Visibility = Visibility.Visible;
            }
            finally
            {
                _suppressFilter = false;
            }
            ApplyChecklistFilter();
            MainTabs.SelectedItem = RecordTabItem;
            RecordTabs.SelectedItem = ChecklistTabItem;
        }

        // ===================== 归档信息 / 校验 / PDF / 签名 =====================

        private void BindVerifyAndReport()
        {
            var v = _verify;
            if (v == null) return;
            var active = _checklist != null && _checklist.Items != null
                ? _checklist.Items.Where(x => x != null && x.IsActive).ToList()
                : new List<ReportItemRow>();
            int completed = active.Count(x => NormalizeStatus(x.StatusText) == "完成");
            int notCompleted = active.Count(x => NormalizeStatus(x.StatusText) == "未完成");
            int abnormal = active.Count(x => NormalizeStatus(x.StatusText) == "异常");
            int na = active.Count(x => NormalizeStatus(x.StatusText) == "不适用");
            int notRecorded = active.Count - completed - notCompleted - abnormal - na;
            int attTotal = v.Manifest != null && v.Manifest.Attachments != null ? v.Manifest.Attachments.Count : 0;
            int attMissing = v.Manifest != null && v.Manifest.Attachments != null ? v.Manifest.Attachments.Count(x => x != null && x.Missing) : 0;
            int updCount = _updates != null && _updates.Updates != null ? _updates.Updates.Count(x => x != null) : 0;
            int issCount = _issueRows.Count;
            int issOpen = _issueRows.Count(x => !x.IsClosed);

            OverviewTitleText.Text = (v.TaskNo ?? "—") + " · " + (v.TaskName ?? "（未命名任务）");
            var sb = new StringBuilder();
            sb.Append("任务编号：").Append(v.TaskNo ?? "—")
              .Append(" ｜ 归档编号：").Append(string.IsNullOrEmpty(v.Manifest != null ? v.Manifest.ArchiveNo : null) ? "—" : v.Manifest.ArchiveNo)
              .Append(" ｜ 导出时间：").Append(v.ExportTimeText ?? "—")
              .Append(" ｜ 导出人：").Append(v.ExportedByText ?? "—");
            sb.AppendLine();
            sb.Append("执行结果：有效 ").Append(active.Count).Append(" 项 ｜ 完成 ").Append(completed)
              .Append(" · 未完成 ").Append(notCompleted).Append(" · 异常 ").Append(abnormal)
              .Append(" · 不适用 ").Append(na).Append(" · 未记录 ").Append(notRecorded);
            sb.AppendLine();
            sb.Append("附件 ").Append(attTotal).Append(" 个").Append(attMissing > 0 ? "（归档时缺失 " + attMissing + " 个）" : string.Empty)
              .Append(" ｜ 软件更新 ").Append(updCount).Append(" 条")
              .Append(" ｜ 问题整改 ").Append(issCount).Append(" 条（未关闭 ").Append(issOpen).Append(" 条）");
            OverviewStatsText.Text = sb.ToString();

            _suppressDetail = true;
            try
            {
                ParticipantsGrid.ItemsSource = _members != null && _members.Participants != null
                    ? _members.Participants.Where(x => x != null).ToList()
                    : new List<ReportParticipant>();
                ParticipantsGrid.SelectedItem = null;
                SessionsGrid.ItemsSource = _members != null && _members.Sessions != null
                    ? _members.Sessions.Where(x => x != null).ToList()
                    : new List<ReportSessionRow>();
                SessionsGrid.SelectedItem = null;
            }
            finally
            {
                _suppressDetail = false;
            }

            // 完整性 / 签名徽标
            if (v.IntegrityOk)
            {
                IntegrityBadge.Background = UiBrushes.SuccessBg;
                IntegrityBadgeText.Foreground = UiBrushes.SuccessFg;
                IntegrityBadgeText.Text = "完整性校验：通过";
            }
            else
            {
                IntegrityBadge.Background = UiBrushes.DangerBg;
                IntegrityBadgeText.Foreground = UiBrushes.DangerFg;
                IntegrityBadgeText.Text = "完整性校验：失败";
            }
            IntegrityDetailText.Text = v.IntegrityText + (v.Problems.Count > 0 ? "（详见上方问题列表）" : string.Empty);
            ProblemsList.ItemsSource = null;
            ProblemsList.ItemsSource = v.Problems;
            ProblemsList.Visibility = v.Problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            Brush sigBg, sigFg;
            if (v.SignatureStatus == ArchiveSignatureStatus.Valid) { sigBg = UiBrushes.SuccessBg; sigFg = UiBrushes.SuccessFg; }
            else if (v.SignatureStatus == ArchiveSignatureStatus.Invalid) { sigBg = UiBrushes.DangerBg; sigFg = UiBrushes.DangerFg; }
            else if (v.SignatureStatus == ArchiveSignatureStatus.Untrusted || v.SignatureStatus == ArchiveSignatureStatus.Expired || v.SignatureStatus == ArchiveSignatureStatus.Error)
            { sigBg = UiBrushes.WarningBg; sigFg = UiBrushes.WarningFg; }
            else { sigBg = UiBrushes.NeutralBg; sigFg = UiBrushes.Muted; }
            SignatureBadge.Background = sigBg;
            SignatureBadgeText.Foreground = sigFg;
            SignatureBadgeText.Text = v.SignatureText;
            SigRevocationText.Visibility = v.SignatureStatus != ArchiveSignatureStatus.NotProvided ? Visibility.Visible : Visibility.Collapsed;
            SignatureDetailText.Text = v.SignatureDetail ?? string.Empty;

            bool signed = v.Manifest != null && v.Manifest.Signed;
            ArchiveMetaText.Text = "归档 ID：" + Short(v.ArchiveId, 36) + " ｜ 格式版本：" + (v.FormatVersion ?? "—") +
                                   " ｜ 任务编号：" + (v.TaskNo ?? "—") + " ｜ 任务名称：" + (v.TaskName ?? "—") +
                                   " ｜ 导出时间：" + (v.ExportTimeText ?? "—") + " ｜ 导出人：" + (v.ExportedByText ?? "—") +
                                   " ｜ 报告版本：" + (v.Manifest != null ? "R" + v.Manifest.ReportVersion : "—") +
                                   " ｜ 现场手写签名：" + (signed ? "已签署" : "未签署（报告标注“未签署”）");
            if (!v.IntegrityOk) ExpandTechPanel(true);

            BindPdfAndSignature(v);
        }

        private void TechToggle_Click(object sender, RoutedEventArgs e)
        {
            ExpandTechPanel(TechPanel.Visibility != Visibility.Visible);
        }

        private void ExpandTechPanel(bool expand)
        {
            TechPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            TechToggle.Content = expand ? "校验与技术细节 ▴" : "校验与技术细节 ▾";
        }

        private void BindPdfAndSignature(ArchiveVerifyResult v)
        {
            if (v == null) return;
            if (v.ReportPdf != null && v.ReportPdf.Length > 0)
            {
                string pages = "—";
                try
                {
                    using (var ms = new MemoryStream(v.ReportPdf))
                    using (var pdf = PdfReader.Open(ms, PdfDocumentOpenMode.Import))
                    {
                        pages = pdf.PageCount.ToString();
                    }
                }
                catch
                {
                    pages = "无法解析";
                }
                PdfInfoText.Text = "文件：完整报告 PDF ｜ 大小：" + FormatSize(v.ReportPdf.Length) + " ｜ 页数：" + pages +
                                   "\n报告版本：R" + (v.Manifest != null ? v.Manifest.ReportVersion : 0) + " ｜ 现场手写签名：" +
                                   (v.Manifest != null && v.Manifest.Signed ? "已签署" : "未签署") +
                                   "\n完整性校验：" + (v.IntegrityOk ? "通过" : "失败") + " ｜ " + v.SignatureText;
                OpenPdfBtn.IsEnabled = true;
            }
            else
            {
                PdfInfoText.Text = "归档中不包含完整报告 PDF（文件缺失）。";
                OpenPdfBtn.IsEnabled = false;
            }

            HandSigImage.Source = null;
            HandSigImage.Visibility = Visibility.Collapsed;
            var hm = v.HandSignatureMeta;
            if (hm != null && hm.IsSigned)
            {
                byte[] png;
                if (v.Files.TryGetValue(ArchiveFormat.SignaturePngPath, out png) && png != null && png.Length > 0)
                {
                    try
                    {
                        HandSigImage.Source = ToBitmap(png);
                        HandSigImage.Visibility = Visibility.Visible;
                    }
                    catch
                    {
                    }
                }
                HandSigText.Text = "手写签名状态：" + (hm.StatusText ?? "已签署") + "\n签署人：" + (hm.SignerName ?? string.Empty) + "（" + (hm.SignerEmployeeNo ?? string.Empty) + "）" +
                                   "\n签署时间：" + (hm.SignedAtTimeText ?? string.Empty) +
                                   "\n报告版本：R" + hm.ReportVersion +
                                   "\n说明：" + (hm.Note ?? "手写签名属于软件内部现场确认记录，不等同于 CA 认证或法定电子签名。");
            }
            else
            {
                HandSigText.Text = "现场手写签名：未签署（报告与归档均明确标注“未签署”）。\n说明：手写签名属于软件内部现场确认记录，不等同于 CA 认证或法定电子签名。";
            }
            var sb = new StringBuilder();
            sb.AppendLine("验证结论：" + v.SignatureText);
            sb.AppendLine("详情：" + (v.SignatureDetail ?? string.Empty));
            if (v.SignatureStatus != ArchiveSignatureStatus.NotProvided)
            {
                sb.AppendLine("签名者：" + (v.SignerSubject ?? "—"));
                sb.AppendLine("证书有效期（UTC）：" + (v.CertNotBefore ?? "—") + " ~ " + (v.CertNotAfter ?? "—"));
                sb.AppendLine("吊销状态：未在线检查（离线环境）");
                sb.AppendLine("说明：文件完整性校验证明归档内容未被改动，不证明来源身份；数字签名验证签名主体及签名后内容完整性，与本页手写签名无关。");
            }
            else
            {
                sb.AppendLine("未提供公司证书签名：当前仅执行文件完整性校验（正常查看不受影响）。");
            }
            DigitalSigText.Text = sb.ToString();
        }

        // ===================== 参与人员 / 会话 =====================

        private void ParticipantsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = ParticipantsGrid.SelectedItem as ReportParticipant;
            if (row == null) return;
            _detailSourceGrid = ParticipantsGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("姓名", row.Name),
                KV("工号", row.EmployeeNo),
                KV("部门 / 岗位", row.DeptPost),
                KV("操作记录数", row.ActionCount.ToString()),
                KV("首次操作", row.FirstActionText),
                KV("最近操作", row.LastActionText)
            };
            ShowDetail("参与人员", row.Name, V(row.EmployeeNo) + " · " + V(row.DeptPost), fields);
        }

        private void SessionsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = SessionsGrid.SelectedItem as ReportSessionRow;
            if (row == null) return;
            _detailSourceGrid = SessionsGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("姓名", row.UserName),
                KV("工号", row.EmployeeNo),
                KV("登录时间", row.LoginText),
                KV("锁定时间", row.LockText),
                KV("解锁时间", row.UnlockText),
                KV("登出时间", row.LogoutText),
                KV("结束原因", row.ReasonText)
            };
            ShowDetail("会话记录", row.UserName, V(row.EmployeeNo) + " · " + V(row.LoginText), fields);
        }

        // ===================== 通用详情弹层 =====================

        private static string V(string s)
        {
            return string.IsNullOrEmpty(s) ? "—" : s;
        }

        private static KeyValuePair<string, string> KV(string k, string v)
        {
            return new KeyValuePair<string, string>(k, v);
        }

        private FrameworkElement BuildFieldGrid(IEnumerable<KeyValuePair<string, string>> fields, double labelWidth = 96)
        {
            var g = new Grid { Margin = new Thickness(0, 8, 0, 0) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(labelWidth) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            int row = 0;
            foreach (var kv in fields)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var lbl = new TextBlock
                {
                    Text = kv.Key,
                    Style = (Style)FindResource("DetailLabel"),
                    Margin = new Thickness(0, 0, 0, 6),
                    VerticalAlignment = VerticalAlignment.Top
                };
                var val = new TextBlock
                {
                    Text = string.IsNullOrEmpty(kv.Value) ? "—" : kv.Value,
                    Foreground = (Brush)FindResource("BrushText"),
                    FontSize = 13,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 14, 6)
                };
                Grid.SetRow(lbl, row);
                Grid.SetColumn(lbl, 0);
                Grid.SetRow(val, row);
                Grid.SetColumn(val, 1);
                g.Children.Add(lbl);
                g.Children.Add(val);
                row++;
            }
            return g;
        }

        private FrameworkElement BuildSection(DetailSection sec)
        {
            var border = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderBrush = (Brush)FindResource("BrushBorder"),
                BorderThickness = new Thickness(1),
                Background = (Brush)FindResource("BrushSurface"),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 12, 0, 0)
            };
            var outer = new StackPanel();
            var header = new Grid { Background = Brushes.Transparent, Cursor = Cursors.Hand };
            var title = new TextBlock
            {
                Text = sec.Title + (sec.Expanded ? "（点击收起）" : "（点击展开）"),
                Foreground = (Brush)FindResource("BrushText"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold
            };
            header.Children.Add(title);
            var body = new StackPanel { Margin = new Thickness(0, 8, 0, 0), Visibility = sec.Expanded ? Visibility.Visible : Visibility.Collapsed };
            if (sec.Fields.Count > 0) body.Children.Add(BuildFieldGrid(sec.Fields, 96));
            foreach (var line in sec.Lines)
            {
                body.Children.Add(new TextBlock
                {
                    Text = line,
                    Foreground = (Brush)FindResource("BrushTextSecondary"),
                    FontSize = 12.5,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 10, 4)
                });
            }
            if (sec.ImageBytes != null)
            {
                var img = BuildImage(sec.ImageBytes, 180);
                if (img != null) body.Children.Add(img);
            }
            if (sec.Action != null)
            {
                var btn = new Button
                {
                    Content = sec.ActionText ?? "打开",
                    Style = (Style)FindResource("BtnBase"),
                    Height = 32,
                    Padding = new Thickness(12, 0, 12, 0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 10, 0, 0)
                };
                btn.Click += delegate
                {
                    try { sec.Action(); }
                    catch (Exception ex) { ShowDetailHint(title, "操作失败：" + ex.Message, true); }
                };
                body.Children.Add(btn);
            }
            header.MouseLeftButtonDown += delegate
            {
                bool expand = body.Visibility != Visibility.Visible;
                body.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
                title.Text = sec.Title + (expand ? "（点击收起）" : "（点击展开）");
            };
            outer.Children.Add(header);
            outer.Children.Add(body);
            border.Child = outer;
            return border;
        }

        private void ShowDetailHint(TextBlock host, string text, bool error)
        {
            if (host == null) return;
            host.Text = text;
            host.Foreground = error ? (Brush)FindResource("BrushDanger") : (Brush)FindResource("BrushTextSecondary");
        }

        private void ShowDetail(string kind, string title, string subtitle, List<KeyValuePair<string, string>> fields, params DetailSection[] sections)
        {
            DetailBody.Children.Clear();
            DetailKindText.Text = "归档只读详情 · " + kind;
            DetailBody.Children.Add(new TextBlock
            {
                Text = string.IsNullOrEmpty(title) ? "—" : title,
                FontSize = 16,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("BrushText"),
                TextWrapping = TextWrapping.Wrap
            });
            if (!string.IsNullOrEmpty(subtitle))
            {
                DetailBody.Children.Add(new TextBlock
                {
                    Text = subtitle,
                    Foreground = (Brush)FindResource("BrushTextSecondary"),
                    FontSize = 12.5,
                    Margin = new Thickness(0, 4, 0, 0),
                    TextWrapping = TextWrapping.Wrap
                });
            }
            if (fields != null && fields.Count > 0)
                DetailBody.Children.Add(BuildFieldGrid(fields));
            if (sections != null)
            {
                foreach (var sec in sections)
                {
                    if (sec != null) DetailBody.Children.Add(BuildSection(sec));
                }
            }
            DetailOverlay.Visibility = Visibility.Visible;
        }

        private void CloseDetail()
        {
            if (DetailOverlay == null) return;
            DetailOverlay.Visibility = Visibility.Collapsed;
            if (_detailSourceGrid != null)
            {
                _suppressDetail = true;
                try { _detailSourceGrid.SelectedItem = null; }
                finally { _suppressDetail = false; }
                _detailSourceGrid = null;
            }
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            CloseDetail();
        }

        private void DetailOverlay_Click(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, DetailOverlay)) CloseDetail();
            e.Handled = true;
        }

        private void DetailCard_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private void View_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (DetailOverlay != null && DetailOverlay.Visibility == Visibility.Visible)
            {
                CloseDetail();
                e.Handled = true;
            }
        }

        private static BitmapImage ToBitmap(byte[] bytes)
        {
            var img = new BitmapImage();
            using (var ms = new MemoryStream(bytes))
            {
                img.BeginInit();
                img.CacheOption = BitmapCacheOption.OnLoad;
                img.StreamSource = ms;
                img.EndInit();
            }
            img.Freeze();
            return img;
        }

        private static Image BuildImage(byte[] bytes, double maxHeight)
        {
            try
            {
                return new Image
                {
                    Source = ToBitmap(bytes),
                    MaxHeight = maxHeight,
                    MaxWidth = 480,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Margin = new Thickness(0, 8, 0, 4)
                };
            }
            catch
            {
                return null;
            }
        }

        private static string Short(string s, int n = 16)
        {
            if (string.IsNullOrEmpty(s)) return "—";
            return s.Length > n ? s.Substring(0, n) + "…" : s;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
        }

        // ===================== 导入为新任务副本 =====================

        private void ImportCopy_Click(object sender, RoutedEventArgs e)
        {
            if (_verify == null || _verify.Manifest == null || _svc == null) return;
            if (!_verify.IntegrityOk)
            {
                DialogService.Warn(HostWindow, "导入为新任务/新副本", "归档完整性校验未通过，不能导入副本。\n\n问题：" + _verify.IntegrityText);
                return;
            }
            int activeCount = _checklist != null && _checklist.TaskItems != null ? _checklist.TaskItems.Count(x => x != null && x.IsActive) : 0;
            bool sure = DialogService.Confirm(HostWindow, "导入为新任务 / 新副本",
                "将以归档内的原始清单创建新的任务副本：\n\n" +
                "原任务：" + (_verify.TaskNo ?? "—") + "　" + (_verify.TaskName ?? "") + "\n" +
                "新任务编号：" + (_verify.TaskNo ?? "") + "-副本（如已存在自动顺延编号）\n" +
                "复制内容：任务信息 + " + activeCount + " 条有效检查项（执行状态不复制，从“未记录”开始）\n" +
                "不会写入：历史变更、复核、更新、问题、附件（这些保留在原归档中只读查看）\n" +
                "原归档文件保持不变，不会被修改。\n\n确定导入为新任务/新副本吗？",
                "导入为新任务副本", "取消");
            if (!sure) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var user = _svc.Session.CurrentUser;
                if (user == null)
                {
                    Mouse.OverrideCursor = null;
                    DialogService.Warn(HostWindow, "导入为新任务/新副本", "当前未登录，无法导入。");
                    return;
                }
                var res = _svc.ArchiveImport.ImportAsNewTask(_verify, _archivePath, user, _svc.Session.SessionId);
                Mouse.OverrideCursor = null;
                DialogService.Success(HostWindow, "导入为新任务/新副本",
                    "已创建新任务副本：\n\n任务编号：" + res.TaskNo + "\n任务名称：" + res.TaskName + "\n复制检查项：" + res.ItemCount + " 条（状态为未记录）\n\n原归档文件未被修改。点击「确定」后在工作台打开新任务。");
                CleanupTemp();
                if (ArchiveImported != null) ArchiveImported(res);
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                LogService.Error("从归档导入新任务副本失败", ex);
                DialogService.Error(HostWindow, "导入为新任务/新副本", "导入失败（未写入任何数据）：" + ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }
    }
}
