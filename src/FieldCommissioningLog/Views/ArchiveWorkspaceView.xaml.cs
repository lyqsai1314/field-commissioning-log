using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 统一归档工作区「归档与统计」（只读）：嵌入主窗口右侧工作区，与任务工作区同级切换，不再弹出独立窗口。
    /// - 默认载入本机归档，可添加多份 .fclogx 或整个文件夹（也支持拖拽）；
    /// - 统计总览（嵌入统计中心，含项目与人员分布，可下钻）/ 归档明细（可按项目、导出人、执行人筛选）；
    /// - 单击任一归档（或统计中的归档条目）在当前右侧工作区打开只读工作台式内容（ArchiveRecordView）。
    /// </summary>
    public partial class ArchiveWorkspaceView : UserControl
    {
        private sealed class ArchiveSummaryRow
        {
            public string FilePath { get; set; }
            public string FileName { get; set; }
            public string ProjectName { get; set; }
            public string MachineName { get; set; }
            public string ExporterKey { get; set; }
            public string TaskNo { get; set; }
            public string TaskName { get; set; }
            public string TaskTip { get; set; }
            public string Exporter { get; set; }
            public string ExportTime { get; set; }
            public string ProgressText { get; set; }
            public Brush ProgressFg { get; set; }
            public int Active { get; set; }
            public int Completed { get; set; }
            public int NotCompleted { get; set; }
            public int Abnormal { get; set; }
            public int NotApplicable { get; set; }
            public int NotRecorded { get; set; }
            public int IssueCount { get; set; }
            public int IssueOpen { get; set; }
            public bool IntegrityOk { get; set; }
            public string IntegrityText { get; set; }
            public Brush IntegrityFg { get; set; }
            public string Tip { get; set; }
            public string SortKey { get; set; }
            public long FileTicks { get; set; }
            public bool IsAllComplete { get; set; }
            /// <summary>实际执行/复核人员识别键集合（来自归档事件，不含导出人）。</summary>
            public List<string> ExecutorKeys { get; set; }
            /// <summary>与 ExecutorKeys 同序的展示文本。</summary>
            public List<string> ExecutorLabels { get; set; }
            /// <summary>实际执行人展示文本（姓名（工号）），空则「未记录」。</summary>
            public string ExecutorsText { get; set; }
            public string ExecutorsTip { get; set; }
            public bool HasExecutor(string key)
            {
                return !string.IsNullOrEmpty(key) && ExecutorKeys != null && ExecutorKeys.Contains(key);
            }
        }

        private const string NoProject = "（未填写项目）";

        private AppServices _svc;
        private readonly List<ArchiveSummaryRow> _allRows = new List<ArchiveSummaryRow>();
        private bool _ready;
        private bool _suppress;
        private bool _initialized;
        private StatsCenterWindow _overviewWindow;
        /// <summary>当前按实际执行人筛选的人员识别键（空=不筛选）。</summary>
        private string _executorFilterKey;

        /// <summary>在归档只读内容中“导入为新任务/新副本”后的结果（由工作台刷新任务列表并切回任务）。</summary>
        public event Action<ArchiveImportResult> ArchiveImported;

        public ArchiveWorkspaceView()
        {
            InitializeComponent();
        }

        /// <summary>绑定当前登录会话服务；每次登录/恢复后重新载入本机归档目录并刷新统计。</summary>
        public void Bind(AppServices svc)
        {
            if (svc == null) return;
            _svc = svc;
            RecordView.Initialize(svc);
            if (!_initialized)
            {
                _initialized = true;
                var overviewWindow = new StatsCenterWindow(svc);
                overviewWindow.ArchiveOpenRequested += delegate(string path, string checkCode, string itemName)
                {
                    OpenArchive(path, checkCode, itemName);
                };
                overviewWindow.DetailFilterRequested += delegate(ArchiveDetailFilter filter)
                {
                    if (filter != null && !string.IsNullOrEmpty(filter.OutcomeTag) && filter.OutcomeTag == "bad")
                    {
                        // 校验异常的归档包含「未计入统计」的文件，不能只看有效归档列表；清除其它条件后定位。
                        ClearFilter_Click(null, null);
                    }
                    FocusDetail(filter);
                };
                var overviewContent = overviewWindow.DetachContent();
                if (overviewContent != null)
                {
                    ViewTabs.Items.Insert(0, new TabItem { Header = "统计总览", Content = overviewContent });
                    _overviewWindow = overviewWindow;
                    ViewTabs.SelectedIndex = 0;
                }
            }
            ShowLibrary();
            LoadDefaultArchives();
        }

        /// <summary>重新从本机归档目录载入列表（清空用户手工添加的外部路径）。</summary>
        private void LoadDefaultArchives()
        {
            _allRows.Clear();
            var files = new List<string>();
            try
            {
                string localDir = _svc != null ? _svc.Paths.ArchivesDir : null;
                if (!string.IsNullOrEmpty(localDir) && Directory.Exists(localDir))
                    files.AddRange(Directory.GetFiles(localDir, "*" + ArchiveFormat.Extension, SearchOption.TopDirectoryOnly)
                        .Select(Path.GetFullPath));
            }
            catch
            {
            }
            foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try { _allRows.Add(BuildRow(f)); }
                catch (Exception ex) { LogService.Error("读取归档汇总失败: " + f, ex); }
            }
            _ready = true;
            RebuildFilterOptions();
            ApplyFilter();
            RefreshOverviewStats();
            if (_allRows.Count == 0)
                SetFooter("暂无 .fclogx 归档；点击「添加归档文件…」或拖入归档。");
            else
                SetFooter("已载入本机归档 " + _allRows.Count + " 份（只读）；单击归档行查看完整内容。");
        }

        private void SetFooter(string text)
        {
            FooterHint.Text = text;
        }

        private void RefreshOverviewStats()
        {
            if (_overviewWindow == null) return;
            _overviewWindow.RefreshEmbedded(_allRows.Select(r => r.FilePath));
        }

        /// <summary>在右侧工作区打开归档只读内容视图（与任务工作台同结构）。</summary>
        public void OpenArchive(string path, string checkCode = null, string itemName = null)
        {
            if (_svc == null || string.IsNullOrWhiteSpace(path)) return;
            LibraryHost.Visibility = Visibility.Collapsed;
            RecordView.Visibility = Visibility.Visible;
            RecordView.LoadArchive(path, checkCode, itemName);
        }

        private void ShowLibrary()
        {
            RecordView.Visibility = Visibility.Collapsed;
            LibraryHost.Visibility = Visibility.Visible;
            ClearGridSelection();
        }

        private void ClearGridSelection()
        {
            if (ArchiveGrid == null) return;
            _suppress = true;
            try { ArchiveGrid.SelectedItem = null; }
            finally { _suppress = false; }
        }

        private void RecordView_BackRequested()
        {
            ShowLibrary();
        }

        private void RecordView_ArchiveImported(ArchiveImportResult result)
        {
            ShowLibrary();
            if (ArchiveImported != null) ArchiveImported(result);
        }

        private static string SelectedTag(ComboBox cb)
        {
            if (cb == null) return string.Empty;
            var item = cb.SelectedItem as ComboBoxItem;
            return item == null ? string.Empty : ((item.Tag as string) ?? string.Empty);
        }

        private void AddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "添加归档（可多选 .fclogx）",
                Filter = "FieldLog 归档 (*.fclogx)|*.fclogx|所有文件 (*.*)|*.*",
                Multiselect = true,
                CheckFileExists = true
            };
            if (dlg.ShowDialog() == true && dlg.FileNames != null && dlg.FileNames.Length > 0)
                AddPaths(dlg.FileNames);
        }

        private void AddFolder_Click(object sender, RoutedEventArgs e)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = "选择包含 .fclogx 归档的文件夹（读取该文件夹下的全部 .fclogx）";
                dlg.ShowNewFolderButton = false;
                if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK && !string.IsNullOrEmpty(dlg.SelectedPath))
                    AddPaths(new[] { dlg.SelectedPath });
            }
        }

        private void Clear_Click(object sender, RoutedEventArgs e)
        {
            _allRows.Clear();
            RebuildFilterOptions();
            ApplyFilter();
            RefreshOverviewStats();
            SetFooter("已清空列表（不会删除磁盘上的归档文件）。可用「添加归档文件…」重新载入。");
        }

        private void AddPaths(IEnumerable<string> rawPaths)
        {
            if (_svc == null) return;
            var files = new List<string>();
            foreach (var p in rawPaths)
            {
                try
                {
                    if (File.Exists(p))
                    {
                        if (string.Equals(Path.GetExtension(p), ArchiveFormat.Extension, StringComparison.OrdinalIgnoreCase))
                            files.Add(Path.GetFullPath(p));
                    }
                    else if (Directory.Exists(p))
                    {
                        foreach (var f in Directory.GetFiles(p, "*" + ArchiveFormat.Extension, SearchOption.TopDirectoryOnly))
                            files.Add(Path.GetFullPath(f));
                    }
                }
                catch
                {
                }
            }
            var existing = new HashSet<string>(_allRows.Select(r => r.FilePath), StringComparer.OrdinalIgnoreCase);
            var toAdd = files.Distinct(StringComparer.OrdinalIgnoreCase).Where(f => !existing.Contains(f)).ToList();
            if (toAdd.Count == 0)
            {
                SetFooter(files.Count == 0 ? "未找到 .fclogx 归档文件（仅读取所选文件夹顶层，不含子文件夹）。" : "所选归档已全部在列表中，无需重复添加。");
                RebuildFilterOptions();
                ApplyFilter();
                RefreshOverviewStats();
                return;
            }

            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                int added = 0;
                foreach (var f in toAdd)
                {
                    try
                    {
                        _allRows.Add(BuildRow(f));
                        added++;
                    }
                    catch (Exception ex)
                    {
                        LogService.Error("读取归档汇总失败: " + f, ex);
                    }
                }
                SetFooter("已载入 " + added + " 份归档" + (files.Count > toAdd.Count ? "（另有 " + (files.Count - toAdd.Count) + " 份已存在，已忽略）" : string.Empty) + "。");
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
            RebuildFilterOptions();
            ApplyFilter();
            RefreshOverviewStats();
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

        /// <summary>局部兼容历史归档 TaskFields：避免 JavaScriptSerializer 将 KeyValuePair 的 Key/Value 解析为空。</summary>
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

        private ArchiveSummaryRow BuildRow(string filePath)
        {
            var rv = _svc.Archives.Verify(filePath);
            ArchiveTaskPayload task = null;
            ArchiveChecklistPayload checklist = null;
            ArchiveIssuesPayload issues = null;
            try
            {
                if (!string.IsNullOrEmpty(rv.TaskJson))
                {
                    task = JsonHelper.Deserialize<ArchiveTaskPayload>(rv.TaskJson);
                    if (task != null) task.TaskFields = ParseTaskFieldsRaw(rv.TaskJson);
                }
            }
            catch { }
            try { if (!string.IsNullOrEmpty(rv.ChecklistJson)) checklist = JsonHelper.Deserialize<ArchiveChecklistPayload>(rv.ChecklistJson); } catch { }
            try { if (!string.IsNullOrEmpty(rv.IssuesJson)) issues = JsonHelper.Deserialize<ArchiveIssuesPayload>(rv.IssuesJson); } catch { }

            int active = 0, completed = 0, notCompleted = 0, abnormal = 0, notApplicable = 0, notRecorded = 0;
            int issueCount = 0, issueOpen = 0;
            var stats = task != null ? task.Stats : null;
            if (stats != null)
            {
                active = stats.ActiveItems;
                completed = stats.ActiveCompleted;
                notCompleted = stats.ActiveNotCompleted;
                abnormal = stats.ActiveAbnormal;
                notApplicable = stats.ActiveNotApplicable;
                notRecorded = stats.ActiveNotRecorded;
                issueCount = stats.IssueCount;
                issueOpen = stats.OpenIssueCount;
            }
            else if (checklist != null && checklist.Items != null)
            {
                foreach (var it in checklist.Items)
                {
                    if (it == null || !it.IsActive) continue;
                    active++;
                    switch ((it.StatusText ?? string.Empty).Trim())
                    {
                        case "完成": completed++; break;
                        case "未完成": notCompleted++; break;
                        case "异常": abnormal++; break;
                        case "不适用": notApplicable++; break;
                        default: notRecorded++; break;
                    }
                }
                if (issues != null && issues.Issues != null)
                {
                    issueCount = issues.Issues.Count;
                    issueOpen = issues.Issues.Count(i => i != null && !i.IsClosed);
                }
            }

            string taskNo = !string.IsNullOrEmpty(rv.TaskNo) ? rv.TaskNo : "(未识别)";
            string taskName = !string.IsNullOrEmpty(rv.TaskName) ? rv.TaskName : Path.GetFileNameWithoutExtension(filePath);
            string project = TaskField(task, "项目", "项目名称");
            if (project.Length == 0) project = NoProject;
            string equipment = TaskField(task, "设备 / 机台", "设备／机台", "机台", "设备", "设备/产线");
            string productModel = TaskField(task, "产品型号", "新产品型号", "原产品型号");
            string exporter = !string.IsNullOrEmpty(rv.ExportedByText) ? rv.ExportedByText : "(未知导出人)";
            string exporterKey = rv.Manifest != null && rv.Manifest.ExportedBy != null
                ? (!string.IsNullOrWhiteSpace(rv.Manifest.ExportedBy.UserId)
                    ? "u:" + rv.Manifest.ExportedBy.UserId
                    : (!string.IsNullOrWhiteSpace(rv.Manifest.ExportedBy.Name) || !string.IsNullOrWhiteSpace(rv.Manifest.ExportedBy.EmployeeNo)
                        ? "n:" + (rv.Manifest.ExportedBy.Name ?? string.Empty) + "|" + (rv.Manifest.ExportedBy.EmployeeNo ?? string.Empty)
                        : "archive|" + filePath.ToUpperInvariant()))
                : "archive|" + filePath.ToUpperInvariant();
            string exportTime = !string.IsNullOrEmpty(rv.ExportTimeText) ? rv.ExportTimeText : "—";
            int? completionRate = ArchiveStatsRules.CompletionRate(active, completed, notApplicable);
            string pct = completionRate.HasValue ? completionRate.Value + "%" : "—";
            int effective = Math.Max(0, active - notApplicable);
            string progress = completionRate.HasValue ? completed + " / " + effective + "（" + pct + "）" : "—";
            bool allComplete = effective > 0 && completed == effective && abnormal == 0 && notCompleted == 0 && notRecorded == 0;
            Brush progressFg = allComplete ? UiBrushes.SuccessFg
                : (abnormal > 0 ? UiBrushes.DangerFg
                : (notCompleted > 0 ? UiBrushes.WarningFg : UiBrushes.Muted));

            string tip = "文件：" + filePath + "\n完整性：" + (rv.IntegrityText ?? (rv.IntegrityOk ? "通过" : "失败"))
                         + "\n" + (rv.SignatureText ?? "可信来源签名：未提供");
            if (rv.Problems != null && rv.Problems.Count > 0)
                tip += "\n问题：" + string.Join("；", rv.Problems.Take(6));

            long ticks = 0;
            try { ticks = File.GetLastWriteTimeUtc(filePath).Ticks; } catch { }

            // 实际执行人（不是导出人）：来自归档事件中可确认的现场执行/复核操作人，只读、不推断。
            var executorKeys = new List<string>();
            var executorLabels = new List<string>();
            try
            {
                var entry = _svc.ArchiveStatistics.BuildOne(filePath);
                if (entry != null && entry.Executors != null)
                {
                    foreach (var ex in entry.Executors)
                    {
                        if (ex == null || string.IsNullOrWhiteSpace(ex.IdentityKey)) continue;
                        executorKeys.Add(ex.IdentityKey);
                        executorLabels.Add(ex.Name + (string.IsNullOrWhiteSpace(ex.EmployeeNo) ? string.Empty : "（" + ex.EmployeeNo + "）"));
                    }
                }
            }
            catch { }
            string executorsText = executorLabels.Count == 0 ? "未记录"
                : (executorLabels.Count == 1 ? executorLabels[0] : executorLabels[0] + " 等 " + executorLabels.Count + " 人");
            string executorsTip = executorLabels.Count == 0
                ? "该归档中没有可确认的实际执行/复核事件（导出人不计作执行人）。"
                : "实际执行/复核人员（不含导出人）：\n" + string.Join("\n", executorLabels);

            string taskTip = taskNo + " " + taskName
                             + (equipment.Length > 0 ? "\n设备 / 机台：" + equipment : string.Empty)
                             + (productModel.Length > 0 ? "\n产品型号：" + productModel : string.Empty)
                             + "\n项目：" + project
                             + "\n文件：" + Path.GetFileName(filePath);

            return new ArchiveSummaryRow
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                ProjectName = project,
                MachineName = equipment,
                ExporterKey = exporterKey,
                TaskNo = taskNo,
                TaskName = taskName,
                TaskTip = taskTip,
                Exporter = exporter,
                ExportTime = exportTime,
                ProgressText = progress,
                ProgressFg = progressFg,
                Active = active,
                Completed = completed,
                NotCompleted = notCompleted,
                Abnormal = abnormal,
                NotApplicable = notApplicable,
                NotRecorded = notRecorded,
                IssueCount = issueCount,
                IssueOpen = issueOpen,
                IntegrityOk = rv.IntegrityOk,
                IntegrityText = rv.IntegrityOk ? "正常" : "异常",
                IntegrityFg = rv.IntegrityOk ? UiBrushes.SuccessFg : UiBrushes.DangerFg,
                Tip = tip,
                SortKey = exportTime == "—" ? string.Empty : exportTime,
                FileTicks = ticks,
                IsAllComplete = allComplete && rv.IntegrityOk,
                ExecutorKeys = executorKeys,
                ExecutorLabels = executorLabels,
                ExecutorsText = executorsText,
                ExecutorsTip = executorsTip
            };
        }

        private void RebuildFilterOptions()
        {
            if (ProjectFilterCombo == null) return;
            _suppress = true;
            try
            {
                string prevProject = SelectedTag(ProjectFilterCombo);
                ProjectFilterCombo.Items.Clear();
                ProjectFilterCombo.Items.Add(new ComboBoxItem { Content = "全部项目", Tag = string.Empty });
                foreach (var g in _allRows.Select(r => r.ProjectName).Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct().OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    ProjectFilterCombo.Items.Add(new ComboBoxItem { Content = g, Tag = g });
                ProjectFilterCombo.SelectedIndex = IndexOfTag(ProjectFilterCombo, prevProject);

                string prevExporter = SelectedTag(ExporterFilterCombo);
                ExporterFilterCombo.Items.Clear();
                ExporterFilterCombo.Items.Add(new ComboBoxItem { Content = "全部导出人", Tag = string.Empty });
                foreach (var g in _allRows.Select(r => r.Exporter).Where(x => !string.IsNullOrWhiteSpace(x))
                    .Distinct().OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                    ExporterFilterCombo.Items.Add(new ComboBoxItem { Content = g, Tag = g });
                ExporterFilterCombo.SelectedIndex = IndexOfTag(ExporterFilterCombo, prevExporter);

                // 实际执行人（来自归档事件，不含导出人）
                string prevExecutor = _executorFilterKey ?? string.Empty;
                ExecutorFilterCombo.Items.Clear();
                ExecutorFilterCombo.Items.Add(new ComboBoxItem { Content = "全部执行人", Tag = string.Empty });
                var executorNames = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var row in _allRows)
                {
                    if (row.ExecutorKeys == null) continue;
                    for (int i = 0; i < row.ExecutorKeys.Count; i++)
                    {
                        string key = row.ExecutorKeys[i];
                        if (string.IsNullOrEmpty(key) || executorNames.ContainsKey(key)) continue;
                        executorNames[key] = row.ExecutorLabels != null && i < row.ExecutorLabels.Count
                            ? row.ExecutorLabels[i] : key;
                    }
                }
                foreach (var kv in executorNames.OrderBy(x => x.Value, StringComparer.OrdinalIgnoreCase))
                    ExecutorFilterCombo.Items.Add(new ComboBoxItem { Content = kv.Value, Tag = kv.Key });
                ExecutorFilterCombo.SelectedIndex = IndexOfTag(ExecutorFilterCombo, prevExecutor);
                _executorFilterKey = SelectedTag(ExecutorFilterCombo);
            }
            finally
            {
                _suppress = false;
            }
        }

        private static int IndexOfTag(ComboBox combo, string tag)
        {
            if (string.IsNullOrEmpty(tag)) return 0;
            int i = 0;
            foreach (var obj in combo.Items)
            {
                var ci = obj as ComboBoxItem;
                if (ci != null && string.Equals(ci.Tag as string, tag, StringComparison.Ordinal)) return i;
                i++;
            }
            return 0;
        }

        /// <summary>应用筛选并绑定到归档明细列表（统计总览与本列表共用同一份归档集合）。</summary>
        private List<ArchiveSummaryRow> ApplyFilter()
        {
            if (!_ready) return new List<ArchiveSummaryRow>();
            string kw = (SearchBox.Text ?? string.Empty).Trim();
            string project = SelectedTag(ProjectFilterCombo);
            string exporter = SelectedTag(ExporterFilterCombo);
            string executor = SelectedTag(ExecutorFilterCombo);
            string outcome = SelectedTag(OutcomeFilterCombo);

            var filtered = _allRows.Where(r =>
                (kw.Length == 0
                    || (r.ProjectName ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.TaskNo ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.TaskName ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.MachineName ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.Exporter ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.ExecutorsText ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.FileName ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                && (project.Length == 0 || string.Equals(r.ProjectName, project, StringComparison.Ordinal))
                && (exporter.Length == 0 || string.Equals(r.Exporter, exporter, StringComparison.Ordinal))
                && (executor.Length == 0 || r.HasExecutor(executor))
                && (outcome.Length == 0
                    || (outcome == "complete" && r.IsAllComplete)
                    || (outcome == "abnormal" && r.Abnormal > 0)
                    || (outcome == "notcompleted" && r.NotCompleted > 0)
                    || (outcome == "notrecorded" && r.NotRecorded > 0)
                    || (outcome == "notapplicable" && r.NotApplicable > 0)
                    || (outcome == "attention" && (r.Abnormal > 0 || r.NotCompleted > 0 || r.IssueOpen > 0))
                    || (outcome == "bad" && !r.IntegrityOk)))
                .OrderByDescending(r => r.SortKey, StringComparer.Ordinal)
                .ThenByDescending(r => r.FileTicks)
                .ThenBy(r => r.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _suppress = true;
            try
            {
                ArchiveGrid.ItemsSource = filtered;
                ArchiveGrid.SelectedItem = null;
            }
            finally
            {
                _suppress = false;
            }

            DetailTabItem.Header = "归档明细（" + filtered.Count + "）";
            UpdateFilterSummary(filtered.Count, project, exporter, executor, outcome);

            if (_allRows.Count == 0)
            {
                EmptyHint.Text = "点击上方「添加归档文件…」，或把 .fclogx 文件 / 文件夹拖到本区域。";
                EmptyHint.Visibility = Visibility.Visible;
            }
            else
            {
                EmptyHint.Text = "没有符合筛选条件的归档，可调整筛选或点「清除筛选」。";
                EmptyHint.Visibility = filtered.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            return filtered;
        }

        private void UpdateFilterSummary(int count, string project, string exporter, string executor, string outcome)
        {
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(project)) parts.Add("项目：" + project);
            if (!string.IsNullOrEmpty(exporter)) parts.Add("导出人：" + exporter);
            if (!string.IsNullOrEmpty(executor))
            {
                var item = ExecutorFilterCombo.SelectedItem as ComboBoxItem;
                parts.Add("执行人：" + (item != null ? Convert.ToString(item.Content) : executor));
            }
            if (!string.IsNullOrEmpty(outcome)) parts.Add("完成情况：" + OutcomeLabel(outcome));
            SetFooter((parts.Count == 0 ? "全部归档" : string.Join(" · ", parts))
                + " · 共 " + count + " 份（只读）");
        }

        private static string OutcomeLabel(string tag)
        {
            switch (tag)
            {
                case "complete": return "全部完成";
                case "abnormal": return "有异常项";
                case "notcompleted": return "有未完成项";
                case "notrecorded": return "有未记录项";
                case "notapplicable": return "有不适用项";
                case "attention": return "需关注";
                case "bad": return "校验异常";
                default: return "全部归档";
            }
        }

        private void Filter_Changed(object sender, RoutedEventArgs e)
        {
            SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (_suppress) return;
            _executorFilterKey = SelectedTag(ExecutorFilterCombo);
            if (!_ready) return;
            ApplyFilter();
        }

        private void ClearFilter_Click(object sender, RoutedEventArgs e)
        {
            _suppress = true;
            try
            {
                SearchBox.Text = string.Empty;
                ProjectFilterCombo.SelectedIndex = 0;
                ExporterFilterCombo.SelectedIndex = 0;
                ExecutorFilterCombo.SelectedIndex = 0;
                OutcomeFilterCombo.SelectedIndex = 0;
                _executorFilterKey = string.Empty;
            }
            finally
            {
                _suppress = false;
            }
            SearchHint.Visibility = Visibility.Visible;
            ApplyFilter();
        }

        /// <summary>
        /// 统计总览下钻：切到归档明细并应用同一套真实筛选器。
        /// 统计卡片与明细列表使用同一份归档集合，任何数字都能落到具体的归档行。
        /// </summary>
        public void FocusDetail(ArchiveDetailFilter filter)
        {
            if (!_ready) return;
            filter = filter ?? new ArchiveDetailFilter();
            ShowLibrary();
            _suppress = true;
            try
            {
                // 每次下钻都是一次全新的定位：必须先清空上一次的条件，
                // 否则「项目 -> 人员」两次下钻会叠加成互相矛盾的空结果。
                SearchBox.Text = string.Empty;
                ProjectFilterCombo.SelectedIndex = 0;
                ExporterFilterCombo.SelectedIndex = 0;
                ExecutorFilterCombo.SelectedIndex = 0;
                OutcomeFilterCombo.SelectedIndex = 0;

                if (filter.ProjectName != null) ProjectFilterCombo.SelectedIndex = IndexOfTag(ProjectFilterCombo, filter.ProjectName);
                if (filter.ExporterName != null) ExporterFilterCombo.SelectedIndex = IndexOfTag(ExporterFilterCombo, filter.ExporterName);
                if (filter.ExecutorKey != null) ExecutorFilterCombo.SelectedIndex = IndexOfTag(ExecutorFilterCombo, filter.ExecutorKey);
                if (filter.OutcomeTag != null) OutcomeFilterCombo.SelectedIndex = IndexOfTag(OutcomeFilterCombo, filter.OutcomeTag);
                SearchBox.Text = filter.Keyword ?? string.Empty;
                _executorFilterKey = SelectedTag(ExecutorFilterCombo);
            }
            finally
            {
                _suppress = false;
            }
            SearchHint.Visibility = string.IsNullOrEmpty(SearchBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            ApplyFilter();
            DetailTabItem.IsSelected = true;
        }

        /// <summary>按实际执行人键切到归档明细（用于统计总览的人员条目）。</summary>
        public void FocusExecutor(string executorKey)
        {
            FocusDetail(new ArchiveDetailFilter { ExecutorKey = executorKey ?? string.Empty });
        }

        private void ArchiveGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var row = ArchiveGrid.SelectedItem as ArchiveSummaryRow;
            if (row == null) return;
            // 与任务列表一致：单击某一归档即在右侧工作区只读打开完整内容（不弹摘要窗口）。
            _suppress = true;
            try { ArchiveGrid.SelectedItem = null; }
            finally { _suppress = false; }
            OpenArchive(row.FilePath);
        }

        private void View_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && RecordView.Visibility != Visibility.Visible)
            {
                // 归档工作区为内嵌视图，Esc 不做关闭操作（避免误退出当前工作区）。
            }
        }

        private void View_DragOver(object sender, DragEventArgs e)
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void View_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            try
            {
                if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
                var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (paths != null && paths.Length > 0)
                {
                    ShowLibrary();
                    AddPaths(paths);
                }
            }
            catch (Exception ex)
            {
                DialogService.Warn(Window.GetWindow(this), "添加归档", "拖入内容无法读取：" + ex.Message);
            }
        }
    }
}
