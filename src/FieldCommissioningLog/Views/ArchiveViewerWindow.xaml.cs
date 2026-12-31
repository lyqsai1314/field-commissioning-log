using System;
using System.Collections.Generic;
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
using Microsoft.Win32;
using PdfSharp.Pdf.IO;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// §4.4 / §12.4 专用查看器：先验证（哈希完整性 + 可信来源签名分层展示），再只读展示归档内容。
    /// 默认进入「归档总览」（任务摘要、四态统计、按检测大类汇总、完整性/签名结论）；
    /// 检查清单 / 操作历史 / 成员 / 软件更新 / 问题整改 / 附件均采用「单击一行 → 顶部偏中只读详情弹窗」的一致交互。
    /// 原归档不可编辑；“导入为新任务/新副本”会创建新的任务副本，不改变原件。
    /// </summary>
    public partial class ArchiveViewerWindow : Window
    {
        private sealed class AttachmentRowView
        {
            public string FileName { get; set; }
            public string EntryPath { get; set; }
            public long Length { get; set; }
            public string SizeText { get; set; }
            public string StatusText { get; set; }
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

        private sealed class CategorySummaryRow
        {
            public string Category { get; set; }
            public int Total { get; set; }
            public int DefaultCheck { get; set; }
            public int DefaultRequired { get; set; }
            public int Completed { get; set; }
            public int NotCompleted { get; set; }
            public int Abnormal { get; set; }
            public int NotApplicable { get; set; }
            public int NotRecorded { get; set; }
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

        private readonly AppServices _svc;
        private string _archivePath;
        private ArchiveVerifyResult _verify;
        private ArchiveTaskPayload _task;
        private ArchiveChecklistPayload _checklist;
        private ArchiveHistoryPayload _history;
        private ArchiveMembersPayload _members;
        private ArchiveUpdatesPayload _updates;
        private ArchiveIssuesPayload _issues;
        private string _tempDir;
        private List<AttachmentRowView> _attachRows = new List<AttachmentRowView>();
        private bool _suppressDetail;
        private DataGrid _detailSourceGrid;
        private string _initialCheckCode;
        private string _initialItemName;

        public ArchiveImportResult ImportedResult { get; private set; }

        public ArchiveViewerWindow(AppServices svc, string initialArchivePath = null,
            string initialCheckCode = null, string initialItemName = null)
        {
            _svc = svc;
            InitializeComponent();
            _archivePath = initialArchivePath;
            _initialCheckCode = initialCheckCode;
            _initialItemName = initialItemName;
            Loaded += delegate
            {
                if (!string.IsNullOrEmpty(_archivePath))
                {
                    LoadArchive(_archivePath);
                    if (_verify != null && _checklist != null)
                        OpenInitialChecklistItem();
                }
            };
        }

        private void OpenInitialChecklistItem()
        {
            if (_checklist == null || _checklist.Items == null) return;
            var items = _checklist.Items.Where(x => x != null).ToList();
            ReportItemRow row = null;
            bool hasCodeMatch = false;
            if (!string.IsNullOrWhiteSpace(_initialCheckCode))
            {
                var codeMatches = items.Where(x =>
                    string.Equals(x.CheckCode, _initialCheckCode, StringComparison.OrdinalIgnoreCase)).ToList();
                hasCodeMatch = codeMatches.Count > 0;
                if (!string.IsNullOrWhiteSpace(_initialItemName))
                {
                    var exactMatches = codeMatches.Where(x =>
                        string.Equals(x.Name, _initialItemName, StringComparison.Ordinal)).ToList();
                    if (exactMatches.Count == 1) row = exactMatches[0];
                }
                if (row == null && codeMatches.Count == 1) row = codeMatches[0];
            }
            if (row == null && !hasCodeMatch && !string.IsNullOrWhiteSpace(_initialItemName))
            {
                var nameMatches = items.Where(x =>
                    string.Equals(x.Name, _initialItemName, StringComparison.Ordinal)).ToList();
                if (nameMatches.Count == 1) row = nameMatches[0];
            }
            // 编号/名称均无法唯一定位时不猜测，避免打开同名或同编号的错误条目。
            if (row == null) return;

            var option = ChecklistCategoryFilter.ItemsSource as IEnumerable<FilterOption>;
            if (option != null)
            {
                string wanted = string.IsNullOrWhiteSpace(row.Category) ? "__NONE__" : row.Category.Trim();
                var selected = option.FirstOrDefault(x => string.Equals(x.Value, wanted, StringComparison.Ordinal));
                if (selected != null) ChecklistCategoryFilter.SelectedItem = selected;
            }
            ApplyChecklistFilter();
            MainTabs.SelectedItem = ChecklistTabItem;
            ChecklistGrid.SelectedItem = row;
            ChecklistGrid.ScrollIntoView(row);
        }

        private Window OwnerWindow { get { return Owner; } }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "打开 .fclogx 归档",
                Filter = "FieldLog 归档 (*.fclogx)|*.fclogx|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true) LoadArchive(dlg.FileName);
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
                    else DialogService.Warn(this, "打开归档文件夹", "归档文件及其所在目录都不存在：\n" + _archivePath);
                }
            }
            catch (Exception ex)
            {
                DialogService.Error(this, "打开归档文件夹", "无法打开归档文件夹：" + ex.Message);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }

        private static string Short(string s, int n = 16)
        {
            if (string.IsNullOrEmpty(s)) return "—";
            return s.Length > n ? s.Substring(0, n) + "…" : s;
        }

        private void LoadArchive(string path)
        {
            CloseDetail();
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                _verify = _svc.Archives.Verify(path);
                Mouse.OverrideCursor = null;
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                LogService.Error("验证归档失败", ex);
                DialogService.Error(this, "打开归档", "验证归档失败：" + ex.Message);
                return;
            }
            _archivePath = path;
            _task = null;
            _checklist = null;
            _history = null;
            _members = null;
            _updates = null;
            _issues = null;
            try
            {
                if (!string.IsNullOrEmpty(_verify.TaskJson)) _task = JsonHelper.Deserialize<ArchiveTaskPayload>(_verify.TaskJson);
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
            UpdateStatusUi();
            BindContent();
        }

        private void UpdateStatusUi()
        {
            var v = _verify;
            if (v == null) return;
            ArchiveFileText.Text = Path.GetFileName(_archivePath) + " · " + FormatSize(v.ArchiveSize);
            ArchiveFileText.ToolTip = _archivePath;
            OpenArchiveFolderBtn.IsEnabled = true;

            // 第一层：内容完整性（哈希/清单）
            if (v.IntegrityOk)
            {
                IntegrityBadge.Background = (Brush)FindResource("BrushSuccessBg");
                IntegrityBadgeText.Foreground = (Brush)FindResource("BrushSuccess");
                IntegrityBadgeText.Text = "完整性校验：通过";
            }
            else
            {
                IntegrityBadge.Background = (Brush)FindResource("BrushDangerBg");
                IntegrityBadgeText.Foreground = (Brush)FindResource("BrushDanger");
                IntegrityBadgeText.Text = "完整性校验：失败";
            }
            IntegrityDetailText.Text = v.IntegrityText + (v.Problems.Count > 0 ? "（详见下方问题列表）" : string.Empty);
            ProblemsList.ItemsSource = null;
            ProblemsList.ItemsSource = v.Problems;
            ProblemsList.Visibility = v.Problems.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

            // 第二层：可信来源签名（不因哈希通过而降级/冒充）
            Brush sigBg, sigFg;
            if (v.SignatureStatus == ArchiveSignatureStatus.Valid) { sigBg = (Brush)FindResource("BrushSuccessBg"); sigFg = (Brush)FindResource("BrushSuccess"); }
            else if (v.SignatureStatus == ArchiveSignatureStatus.Invalid) { sigBg = (Brush)FindResource("BrushDangerBg"); sigFg = (Brush)FindResource("BrushDanger"); }
            else if (v.SignatureStatus == ArchiveSignatureStatus.Untrusted || v.SignatureStatus == ArchiveSignatureStatus.Expired || v.SignatureStatus == ArchiveSignatureStatus.Error)
            { sigBg = (Brush)FindResource("BrushWarningBg"); sigFg = (Brush)FindResource("BrushWarning"); }
            else { sigBg = (Brush)FindResource("BrushNeutralBg"); sigFg = (Brush)FindResource("BrushTextSecondary"); }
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
            ImportCopyBtn.IsEnabled = v.IntegrityOk && v.Manifest != null;
            ImportCopyBtn.ToolTip = v.IntegrityOk
                ? "以归档内的原始清单创建新任务副本（新任务编号自动加“-副本”），原归档不被修改"
                : "归档完整性校验未通过：禁止导入副本";
            // 完整性失败时自动展开技术细节，便于现场核对哈希/问题原因
            if (!v.IntegrityOk) ExpandTechPanel(true);
            if (!v.IntegrityOk)
            {
                FooterHint.Text = "⚠ 归档完整性校验未通过（" + v.IntegrityText + "）：以下内容仅供只读核对，不可作为可信归档使用，且禁止导入新副本。";
                FooterHint.Foreground = (Brush)FindResource("BrushDanger");
            }
            else
            {
                FooterHint.Text = "归档为只读：本窗口不会修改原归档文件；所有页签单击一行打开详情；「导入为新任务/新副本」会创建新的任务与清单副本。";
                FooterHint.Foreground = (Brush)FindResource("BrushTextSecondary");
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + " MB";
        }

        private void BindContent()
        {
            var v = _verify;
            if (v == null) return;
            _suppressDetail = true;
            try
            {
                // ---------- 归档总览 ----------
                BindOverview();

                // ---------- 检查清单 ----------
                BuildChecklistCategoryFilter();
                ApplyChecklistFilter();

                // ---------- 操作历史 / 人员 / 更新 / 问题 ----------
                HistoryGrid.ItemsSource = _history != null ? _history.Events : new List<ReportEventRow>();
                ReviewsGrid.ItemsSource = _history != null ? _history.Reviews : new List<ReportReviewRow>();
                ParticipantsGrid.ItemsSource = _members != null ? _members.Participants : new List<ReportParticipant>();
                SessionsGrid.ItemsSource = _members != null ? _members.Sessions : new List<ReportSessionRow>();
                UpdatesGrid.ItemsSource = _updates != null ? _updates.Updates : new List<ReportUpdateRow>();
                IssuesGrid.ItemsSource = _issues != null ? _issues.Issues : new List<ReportIssueRow>();

                // ---------- 附件 ----------
                _attachRows = new List<AttachmentRowView>();
                if (v.Manifest != null && v.Manifest.Attachments != null)
                {
                    foreach (var a in v.Manifest.Attachments)
                    {
                        _attachRows.Add(new AttachmentRowView
                        {
                            FileName = a.FileName,
                            EntryPath = a.EntryPath,
                            Length = a.Length,
                            SizeText = a.Missing ? "—" : FormatSize(a.Length),
                            StatusText = a.Missing ? "缺失（归档时已缺失）" : "原件已归档",
                            LinkText = string.IsNullOrEmpty(a.LinkText) ? "任务级资料" : a.LinkText,
                            Sha256 = a.Sha256,
                            Missing = a.Missing
                        });
                    }
                }
                AttachGrid.ItemsSource = _attachRows;
                AttachEmptyHint.Visibility = _attachRows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

                // ---------- PDF 报告与签名页 ----------
                BindPdfAndSignature();
            }
            finally
            {
                _suppressDetail = false;
            }
        }

        /// <summary>展开 / 收起「校验与技术细节」（归档 ID、格式版本、哈希详情、签名详情）。</summary>
        private void TechToggle_Click(object sender, RoutedEventArgs e)
        {
            ExpandTechPanel(TechPanel.Visibility != Visibility.Visible);
        }

        private void ExpandTechPanel(bool expand)
        {
            TechPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            TechToggle.Content = expand ? "校验与技术细节 ▴" : "校验与技术细节 ▾";
        }

        private void BindOverview()        {
            var v = _verify;
            var active = _checklist != null && _checklist.Items != null
                ? _checklist.Items.Where(x => x != null && x.IsActive).ToList()
                : new List<ReportItemRow>();
            int completed = active.Count(x => x.StatusText == "完成");
            int notCompleted = active.Count(x => x.StatusText == "未完成");
            int abnormal = active.Count(x => x.StatusText == "异常");
            int na = active.Count(x => x.StatusText == "不适用");
            int notRecorded = active.Count - completed - notCompleted - abnormal - na;
            int attTotal = v.Manifest != null && v.Manifest.Attachments != null ? v.Manifest.Attachments.Count : 0;
            int attMissing = v.Manifest != null && v.Manifest.Attachments != null ? v.Manifest.Attachments.Count(x => x != null && x.Missing) : 0;
            int updCount = _updates != null && _updates.Updates != null ? _updates.Updates.Count : 0;
            int issCount = _issues != null && _issues.Issues != null ? _issues.Issues.Count : 0;
            int issOpen = _issues != null && _issues.Issues != null ? _issues.Issues.Count(x => !x.IsClosed) : 0;

            OverviewTitleText.Text = (v.TaskNo ?? "—") + " · " + (v.TaskName ?? "（未命名任务）");
            var sb = new StringBuilder();
            // 信息分级：任务 / 时间 / 人员 / 执行结果优先；报告版本、格式版本、签名等技术信息在顶部“校验与技术细节”中查看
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

            var rows = new List<CategorySummaryRow>();
            var order = new List<string>();
            var map = new Dictionary<string, CategorySummaryRow>(StringComparer.Ordinal);
            foreach (var it in active)
            {
                string cat = string.IsNullOrWhiteSpace(it.Category) ? "未分类" : it.Category.Trim();
                CategorySummaryRow r;
                if (!map.TryGetValue(cat, out r))
                {
                    r = new CategorySummaryRow { Category = cat };
                    map[cat] = r;
                    order.Add(cat);
                }
                r.Total++;
                if (it.DefaultCheckText == "是") r.DefaultCheck++;
                if (it.DefaultRequiredText == "是") r.DefaultRequired++;
                switch (it.StatusText)
                {
                    case "完成": r.Completed++; break;
                    case "未完成": r.NotCompleted++; break;
                    case "异常": r.Abnormal++; break;
                    case "不适用": r.NotApplicable++; break;
                    default: r.NotRecorded++; break;
                }
            }
            foreach (var cat in order) rows.Add(map[cat]);
            bool wasSuppress = _suppressDetail;
            _suppressDetail = true;
            CategorySummaryGrid.ItemsSource = rows;
            CategorySummaryGrid.SelectedItem = null;
            OverviewEmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            _suppressDetail = wasSuppress;
        }

        // ===================== 检查清单：大类筛选 =====================

        private void BuildChecklistCategoryFilter()
        {
            var options = new List<FilterOption> { new FilterOption { Text = "全部大类", Value = string.Empty } };
            if (_checklist != null && _checklist.Items != null)
            {
                var seen = new HashSet<string>(StringComparer.Ordinal);
                bool hasEmpty = false;
                foreach (var it in _checklist.Items)
                {
                    if (it == null) continue;
                    if (string.IsNullOrWhiteSpace(it.Category)) { hasEmpty = true; continue; }
                    string cat = it.Category.Trim();
                    if (seen.Add(cat)) options.Add(new FilterOption { Text = cat, Value = cat });
                }
                if (hasEmpty) options.Add(new FilterOption { Text = "未分类", Value = "__NONE__" });
            }
            _suppressDetail = true;
            ChecklistCategoryFilter.ItemsSource = options;
            ChecklistCategoryFilter.SelectedIndex = 0;
            _suppressDetail = false;
        }

        private void ChecklistCategoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            ApplyChecklistFilter();
        }

        private void ApplyChecklistFilter()
        {
            var all = _checklist != null && _checklist.Items != null ? _checklist.Items.Where(x => x != null).ToList() : new List<ReportItemRow>();
            var opt = ChecklistCategoryFilter.SelectedItem as FilterOption;
            string filter = opt != null ? (opt.Value ?? string.Empty) : string.Empty;
            List<ReportItemRow> view;
            if (filter.Length == 0) view = all;
            else if (filter == "__NONE__") view = all.Where(x => string.IsNullOrWhiteSpace(x.Category)).ToList();
            else view = all.Where(x => string.Equals((x.Category ?? string.Empty).Trim(), filter, StringComparison.Ordinal)).ToList();
            bool wasSuppress = _suppressDetail;
            _suppressDetail = true;
            ChecklistGrid.ItemsSource = view;
            ChecklistGrid.SelectedItem = null;
            ChecklistCountText.Text = "共 " + view.Count + " 项" + (view.Count != all.Count ? "（全部 " + all.Count + " 项）" : string.Empty);
            _suppressDetail = wasSuppress;
        }

        private void CategorySummaryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = CategorySummaryGrid.SelectedItem as CategorySummaryRow;
            if (row == null) return;
            _suppressDetail = true;
            try
            {
                CategorySummaryGrid.SelectedItem = null;
                string want = row.Category == "未分类" ? "__NONE__" : row.Category;
                var opts = ChecklistCategoryFilter.ItemsSource as IEnumerable<FilterOption>;
                if (opts != null)
                {
                    var opt = opts.FirstOrDefault(o => o.Value == want);
                    if (opt != null) ChecklistCategoryFilter.SelectedItem = opt;
                }
                MainTabs.SelectedItem = ChecklistTabItem;
                ApplyChecklistFilter();
            }
            finally
            {
                _suppressDetail = false;
            }
        }

        // ===================== 通用详情弹窗 =====================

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

        private readonly List<TextBlock> _detailHints = new List<TextBlock>();

        private void ShowDetailHint(TextBlock host, string text, bool error)
        {
            host.Text = text;
            host.Foreground = error ? (Brush)FindResource("BrushDanger") : (Brush)FindResource("BrushTextSecondary");
        }

        private void ShowDetail(string kind, string title, string subtitle, List<KeyValuePair<string, string>> fields, params DetailSection[] sections)
        {
            DetailBody.Children.Clear();
            _detailHints.Clear();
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
            DetailOverlay.Visibility = Visibility.Collapsed;
            if (_detailSourceGrid != null)
            {
                _suppressDetail = true;
                _detailSourceGrid.SelectedItem = null;
                _suppressDetail = false;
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

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (DetailOverlay.Visibility == Visibility.Visible)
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

        // ===================== 各页签：单击一行 → 详情弹窗 =====================

        private void ChecklistGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = ChecklistGrid.SelectedItem as ReportItemRow;
            if (row == null) return;
            _detailSourceGrid = ChecklistGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("检测大类", string.IsNullOrWhiteSpace(row.Category) ? "未分类" : row.Category),
                KV("检查细分", row.Name),
                KV("检查编号", row.CheckCode),
                KV("检查标准 / 说明", row.Standard),
                KV("默认检查", V(row.DefaultCheckText)),
                KV("默认必加", V(row.DefaultRequiredText)),
                KV("执行状态", row.StatusText),
                KV("现场备注", row.Remark),
                KV("复核", row.ReviewText),
                KV("来源", row.SourceText),
                KV("有效性", row.ActiveText)
            };
            var sections = new List<DetailSection>();
            if (!string.IsNullOrEmpty(row.OriginText) || !string.IsNullOrEmpty(row.ChangesText) || row.ChangeCount > 0)
            {
                var sec = new DetailSection { Title = "来源批次与原始值 / 个人变更记录", Expanded = false };
                sec.Fields.Add(KV("来源基线（导入原文）", row.OriginText));
                sec.Fields.Add(KV("个人变更 / 补充", string.IsNullOrEmpty(row.ChangesText) ? "无" : row.ChangesText));
                sections.Add(sec);
            }
            if (row.HasTimeAnomaly)
            {
                var sec = new DetailSection { Title = "审计标记", Expanded = true };
                sec.Fields.Add(KV("标记", "时间异常（记录时系统时间发生回拨/前拨，按审计口径保留）"));
                sections.Add(sec);
            }
            ShowDetail("检查项", row.Name, (row.CheckCode ?? "—") + " · " + (string.IsNullOrWhiteSpace(row.Category) ? "未分类" : row.Category), fields, sections.ToArray());
        }

        private void HistoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = HistoryGrid.SelectedItem as ReportEventRow;
            if (row == null) return;
            _detailSourceGrid = HistoryGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("条目", ((row.Code ?? string.Empty) + " " + (row.Name ?? string.Empty)).Trim()),
                KV("事件类型", row.EventText),
                KV("状态变化", row.StatusChangeText),
                KV("变更内容（旧值 → 新值）", row.ChangeText),
                KV("说明 / 备注", row.Remark),
                KV("操作人", row.OperatorText),
                KV("时间", row.TimeText),
                KV("标记", string.IsNullOrEmpty(row.FlagsText) ? "无" : row.FlagsText)
            };
            ShowDetail("操作事件", row.EventText + " · " + V(row.Name), V(row.TimeText) + " · " + V(row.OperatorText), fields);
        }

        private void ReviewsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = ReviewsGrid.SelectedItem as ReportReviewRow;
            if (row == null) return;
            _detailSourceGrid = ReviewsGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("条目", ((row.Code ?? string.Empty) + " " + (row.Name ?? string.Empty)).Trim()),
                KV("复核结果", row.ResultText),
                KV("复核说明", row.Remark),
                KV("复核人", row.ReviewerText),
                KV("时间", row.TimeText),
                KV("标记", string.IsNullOrEmpty(row.FlagsText) ? "无" : row.FlagsText)
            };
            ShowDetail("复核记录", row.ResultText + " · " + V(row.Name), V(row.TimeText) + " · " + V(row.ReviewerText), fields);
        }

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

        private void UpdatesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = UpdatesGrid.SelectedItem as ReportUpdateRow;
            if (row == null) return;
            _detailSourceGrid = UpdatesGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("操作类型", V(row.OperationText)),
                KV("版本变化", row.VersionText),
                KV("产品型号", row.ModelText),
                KV("结果", row.ResultText),
                KV("操作人", row.OperatorText),
                KV("时间", row.TimeText),
                KV("更新内容", row.Remark),
                KV("备注与修改历史", row.Remark)
            };
            // 更新内容 / 备注与历史在导出数据中合并为 Remark 字段（含历史）；避免重复展示
            fields[6] = KV("更新内容 / 备注 / 修改历史", row.Remark);
            fields.RemoveAt(7);
            var sec = new DetailSection { Title = "部署与文件信息", Expanded = false };
            sec.Fields.Add(KV("安装 / 备份路径", row.PathsText));
            sec.Fields.Add(KV("更新文件", row.FileText));
            ShowDetail("软件更新", row.SoftwareName, V(row.TimeText) + " · " + V(row.OperationText), fields, sec);
        }

        private void IssuesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressDetail) return;
            var row = IssuesGrid.SelectedItem as ReportIssueRow;
            if (row == null) return;
            _detailSourceGrid = IssuesGrid;
            var fields = new List<KeyValuePair<string, string>>
            {
                KV("状态", row.IsClosed ? "已关闭" : "处理中"),
                KV("关联检查项 / 基本信息", row.MetaText),
                KV("问题描述", row.Description),
                KV("处理过程 / 结论", row.ProcessText),
                KV("复测结果", row.RetestText),
                KV("关闭信息", row.CloseText)
            };
            var sec = new DetailSection { Title = "处理日志（" + (row.Logs != null ? row.Logs.Count : 0) + " 条）", Expanded = true };
            if (row.Logs != null && row.Logs.Count > 0)
            {
                foreach (var l in row.Logs)
                {
                    sec.Lines.Add("· " + l.TimeText + " ｜ " + l.ActionText + " ｜ " + l.OperatorText +
                                  (string.IsNullOrEmpty(l.FlagsText) ? string.Empty : " ｜ " + l.FlagsText) +
                                  (string.IsNullOrWhiteSpace(l.Detail) ? string.Empty : "\n   " + l.Detail.Replace("\r", string.Empty).Replace("\n", " ")));
                }
            }
            else
            {
                sec.Lines.Add("无处理日志记录。");
            }
            ShowDetail("问题整改", row.Title, (row.IsClosed ? "已关闭" : "处理中") + " · " + V(row.MetaText), fields, sec);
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
                KV("大小", row.SizeText),
                KV("状态", row.StatusText)
            };
            var sections = new List<DetailSection>();
            byte[] bytes = null;
            bool hasBytes = !row.Missing && !string.IsNullOrEmpty(row.EntryPath) && _verify.Files != null && _verify.Files.TryGetValue(row.EntryPath, out bytes) && bytes != null;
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
            ShowDetail("附件", row.FileName, V(row.LinkText) + " · " + V(row.SizeText) + " · " + V(row.StatusText), fields, sections.ToArray());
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

        // ===================== 受控临时副本打开 =====================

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
            if (_verify.Files == null || !_verify.Files.TryGetValue(entryPath, out bytes)) return null;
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
                DialogService.Warn(this, "打开附件", "归档中缺少该附件原件，无法打开。");
                return;
            }
            ShellHelper.OpenFile(p);
        }

        private void OpenPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                // 提取到临时目录时使用中文命名（归档容器内的条目名 report.pdf 是格式常量，不对外展示）
                string taskNo = (ArchiveService.SafeFileName(_verify.TaskNo ?? string.Empty) ?? string.Empty).Trim();
                string pdfName = (taskNo.Length > 0 ? taskNo : "归档报告") + "_完整报告.pdf";
                string p = ExtractToTemp(ArchiveFormat.ReportPath, pdfName);
                if (p == null) return;
                ShellHelper.OpenFile(p);
            }
            catch (Exception ex)
            {
                DialogService.Error(this, "打开 PDF", "无法打开归档内 PDF：" + ex.Message);
            }
        }

        // ===================== PDF 与签名页只读展示 =====================

        private void BindPdfAndSignature()
        {
            var v = _verify;
            if (v == null) return;
            // PDF 报告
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

            // 签名页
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

        // ===================== 导入副本 =====================

        private void ImportCopy_Click(object sender, RoutedEventArgs e)
        {
            if (_verify == null || _verify.Manifest == null) return;
            if (!_verify.IntegrityOk)
            {
                DialogService.Warn(this, "导入为新任务/新副本", "归档完整性校验未通过，不能导入副本。\n\n问题：" + _verify.IntegrityText);
                return;
            }
            int activeCount = _checklist != null && _checklist.TaskItems != null ? _checklist.TaskItems.Count(x => x != null && x.IsActive) : 0;
            bool sure = DialogService.Confirm(this, "导入为新任务 / 新副本",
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
                    DialogService.Warn(this, "导入为新任务/新副本", "当前未登录，无法导入。");
                    return;
                }
                var res = _svc.ArchiveImport.ImportAsNewTask(_verify, _archivePath, user, _svc.Session.SessionId);
                Mouse.OverrideCursor = null;
                ImportedResult = res;
                DialogService.Success(this, "导入为新任务/新副本",
                    "已创建新任务副本：\n\n任务编号：" + res.TaskNo + "\n任务名称：" + res.TaskName + "\n复制检查项：" + res.ItemCount + " 条（状态为未记录）\n\n原归档文件未被修改。点击「确定」后在工作台打开新任务。");
                DialogResult = true;
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                LogService.Error("从归档导入新任务副本失败", ex);
                DialogService.Error(this, "导入为新任务/新副本", "导入失败（未写入任何数据）：" + ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void Window_Closed(object sender, EventArgs e)
        {
            try
            {
                if (!string.IsNullOrEmpty(_tempDir) && Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
            }
            catch
            {
            }
        }
    }
}
