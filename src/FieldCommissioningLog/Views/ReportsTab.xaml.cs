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

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 汇总与导出 → 正式归档：.fclogx 正式归档独立列表（详情弹窗、打开/定位/复制路径/重新校验）、
    /// 导出成功固定结果区（打开归档/打开归档文件夹/复制路径/打开 PDF），
    /// PDF 报告记录与导入批次默认折叠在次要区域；生成入口走「真实数据预览 → 浏览 → 末页签名 → 确认生成」。
    /// </summary>
    public partial class ReportsTab : UserControl, ITaskTab
    {
        private sealed class ArchiveRow
        {
            public string ArchiveId { get; set; }
            public string FileName { get; set; }
            public string FullPath { get; set; }
            public string TimeText { get; set; }
            public string VersionText { get; set; }
            public string SizeText { get; set; }
            public string IntegrityText { get; set; }
            public Brush IntegrityFg { get; set; }
            public string IntegrityDetail { get; set; }
            public string SignatureText { get; set; }
            public string SignatureTip { get; set; }
            public Brush SignatureFg { get; set; }
            public string SignatureDetail { get; set; }
            public string ArchiveNo { get; set; }
            public string ExporterText { get; set; }
            public string ExporterId { get; set; }
            public string FormatVersion { get; set; }
            public string ManifestSha256 { get; set; }
            public string ArchiveSha256 { get; set; }
            public string PdfFileName { get; set; }
            public string FlagsText { get; set; }
            public bool Exists { get; set; }
            public bool IsTimeAnomaly { get; set; }
        }

        private WorkContext _ctx;
        private List<ArchiveRow> _archives = new List<ArchiveRow>();
        private List<ArchiveRow> _archiveView = new List<ArchiveRow>();
        private List<ExportRow> _exports = new List<ExportRow>();
        private readonly Dictionary<string, ArchiveVerifyResult> _reverify = new Dictionary<string, ArchiveVerifyResult>(StringComparer.OrdinalIgnoreCase);
        private bool _suppress;
        private string _pendingSelectName;
        private string _pendingSelectArchiveId;
        private string _pendingArchHint;
        private string _pendingArchHintKind; // ok / error / info

        // 成功结果固定区状态
        private string _successTaskId;
        private string _lastArchivePath;
        private string _lastPdfPath;
        /// <summary>导出完成后重新加载列表时，只选中新记录但不自动弹出详情，保证成功结果固定区可见。</summary>
        private bool _suppressDetailAfterReload;

        /// <summary>从归档查看器导入新副本后通知工作台刷新（由 WorkbenchView 订阅）。</summary>
        public event Action<ArchiveImportResult> ArchiveImported;

        public ReportsTab()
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

        private static string Dash(string s)
        {
            return string.IsNullOrEmpty(s) ? "—" : s;
        }

        private string TaskArchiveNo
        {
            get { return _ctx != null && _ctx.Task != null ? (_ctx.Task.ArchiveNo ?? string.Empty) : string.Empty; }
        }

        public void Reload()
        {
            if (_ctx == null || _ctx.Task == null)
            {
                _archives = new List<ArchiveRow>();
                _exports = new List<ExportRow>();
                _suppress = true;
                ArchiveGrid.ItemsSource = null;
                PdfGrid.ItemsSource = null;
                _suppress = false;
                BatchGrid.ItemsSource = null;
                CountText.Text = string.Empty;
                ArchFilterHint.Text = string.Empty;
                PdfTabHeader.Text = "PDF 报告记录";
                BatchTabHeader.Text = "导入批次";
                SectionTitleText.Text = "PDF 报告记录与导入批次";
                EmptyArchiveHint.Visibility = Visibility.Collapsed;
                PdfEmptyHint.Visibility = Visibility.Collapsed;
                HideSuccessPanel();
                ShowArchiveDetail(null);
                ShowPdfDetail(null);
                return;
            }
            var svc = _ctx.Svc;
            string taskId = _ctx.Task.TaskId;
            string taskArchive = TaskArchiveNo;

            // 切换任务时重置成功结果区（同一任务内重新加载保持可见）
            if (_successTaskId != taskId) HideSuccessPanel();
            bool suppressDetail = _suppressDetailAfterReload;
            _suppressDetailAfterReload = false;

            if (string.IsNullOrEmpty(ArchiveBox.Text) || !string.IsNullOrEmpty(taskArchive)) ArchiveBox.Text = taskArchive;
            ArchiveBox.ToolTip = "可选；填写后写入任务与导出记录。当前任务的归档编号：" + (taskArchive.Length == 0 ? "（未归档）" : taskArchive);

            var users = svc.Tasks.UserMap();
            var exports = svc.Tasks.ListExports(taskId);
            var versionByPdf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in exports)
            {
                if (!string.IsNullOrEmpty(e.FileName)) versionByPdf[e.FileName] = "R" + e.ReportVersion;
            }

            // ---------- 正式归档列表（.fclogx，来自归档导出记录表） ----------
            string selArchiveId = ArchiveGrid.SelectedItem is ArchiveRow ? ((ArchiveRow)ArchiveGrid.SelectedItem).ArchiveId : _pendingSelectArchiveId;
            _pendingSelectArchiveId = null;
            var recs = svc.Archives.ListByTask(taskId);
            _archives = recs.Select(r => BuildArchiveRow(r, svc, users, versionByPdf)).ToList();
            ApplyArchiveFilter(selArchiveId, !suppressDetail);
            if (_pendingArchHint != null)
            {
                SetArchHint(_pendingArchHint, _pendingArchHintKind == "error", _pendingArchHintKind == "ok");
                _pendingArchHint = null;
                _pendingArchHintKind = null;
            }

            // ---------- PDF 报告记录 ----------
            string selName = PdfGrid.SelectedItem is ExportRow ? ((ExportRow)PdfGrid.SelectedItem).FileName : _pendingSelectName;
            _pendingSelectName = null;
            var sigMap = new Dictionary<string, ReportSignature>(StringComparer.OrdinalIgnoreCase);
            foreach (var sg in svc.Tasks.ListSignatures(taskId))
            {
                if (!string.IsNullOrEmpty(sg.ReportExportId) && !sigMap.ContainsKey(sg.ReportExportId)) sigMap[sg.ReportExportId] = sg;
            }
            _exports = exports.Select(e =>
            {
                ReportSignature sg;
                sigMap.TryGetValue(e.ExportId, out sg);
                return RowFactory.ExportRow(e, svc.Attachments.GetFullPath(e.RelativePath), users, sg);
            }).ToList();
            _suppress = true;
            PdfGrid.ItemsSource = _exports;
            PdfGrid.SelectedItem = _exports.FirstOrDefault(r => r.FileName == selName);
            _suppress = false;
            PdfTabHeader.Text = "PDF 报告记录（" + _exports.Count + "）";
            PdfEmptyHint.Visibility = _exports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (suppressDetail) ShowPdfDetail(null);
            else ShowPdfDetail(PdfGrid.SelectedItem as ExportRow);

            // ---------- 导入批次 ----------
            var batches = svc.Tasks.ListBatches(taskId);
            var batchRows = batches.Select(b => RowFactory.BatchRow(b, users)).ToList();
            BatchGrid.ItemsSource = batchRows;
            BatchTabHeader.Text = "导入批次（" + batchRows.Count + "）";
            SectionTitleText.Text = "PDF 报告记录（" + _exports.Count + "）与导入批次（" + batchRows.Count + "）";
        }

        private static string SelectedTag(ComboBox cb)
        {
            if (cb == null) return string.Empty;
            var item = cb.SelectedItem as ComboBoxItem;
            return item == null ? string.Empty : ((item.Tag as string) ?? string.Empty);
        }

        /// <summary>按归档编号/文件名关键字 + 完整性状态 + 签名状态筛选正式归档列表（不改变数据源）。</summary>
        private void ApplyArchiveFilter(string keepArchiveId, bool showDetail)
        {
            string kw = (ArchSearch.Text ?? string.Empty).Trim();
            string integrity = SelectedTag(ArchIntegrityFilter);
            string sig = SelectedTag(ArchSignatureFilter);
            bool filtered = kw.Length > 0 || integrity.Length > 0 || sig.Length > 0;
            var view = _archives.Where(r =>
                (kw.Length == 0
                    || (r.FileName ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0
                    || (r.ArchiveNo ?? string.Empty).IndexOf(kw, StringComparison.OrdinalIgnoreCase) >= 0)
                && (integrity.Length == 0 || string.Equals(r.IntegrityText, integrity, StringComparison.Ordinal))
                && (sig.Length == 0 || string.Equals(r.SignatureText, sig, StringComparison.Ordinal)))
                .ToList();
            _archiveView = view;

            _suppress = true;
            ArchiveGrid.ItemsSource = view;
            ArchiveGrid.SelectedItem = view.FirstOrDefault(r => r.ArchiveId == keepArchiveId);
            _suppress = false;

            string taskNo = _ctx != null && _ctx.Task != null ? (_ctx.Task.TaskNo ?? string.Empty) : string.Empty;
            CountText.Text = (taskNo.Length > 0 ? "任务 " + taskNo + " · " : string.Empty) + "共 " + _archives.Count + " 份归档"
                + (filtered ? "，当前显示 " + view.Count + " 份" : string.Empty);
            ArchFilterHint.Text = filtered ? "筛选结果：" + view.Count + " / " + _archives.Count : string.Empty;
            EmptyArchiveHint.Text = filtered
                ? "没有符合筛选条件的归档（可调整关键字、完整性或签名状态，或点击“清除筛选”）"
                : "还没有生成过正式归档（点击右上角“生成新归档”预览并签名）";
            EmptyArchiveHint.Visibility = view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowArchiveDetail(showDetail ? (ArchiveGrid.SelectedItem as ArchiveRow) : null);
        }

        private void ArchFilter_Changed(object sender, RoutedEventArgs e)
        {
            // 初始化阶段控件尚未全部就绪时忽略；无任务时不做筛选
            if (ArchiveGrid == null || ArchSearch == null || ArchIntegrityFilter == null || ArchSignatureFilter == null) return;
            if (!IsLoaded || _ctx == null || _ctx.Task == null) return;
            string selectedId = ArchiveGrid.SelectedItem is ArchiveRow ? ((ArchiveRow)ArchiveGrid.SelectedItem).ArchiveId : null;
            ApplyArchiveFilter(selectedId, true);
        }

        private void ResetArchiveFilters()
        {
            if (ArchSearch != null) ArchSearch.Text = string.Empty;
            if (ArchIntegrityFilter != null) ArchIntegrityFilter.SelectedIndex = 0;
            if (ArchSignatureFilter != null) ArchSignatureFilter.SelectedIndex = 0;
        }

        private void ArchFilterClear_Click(object sender, RoutedEventArgs e)
        {
            ArchSearch.Text = string.Empty;
            if (ArchIntegrityFilter != null) ArchIntegrityFilter.SelectedIndex = 0;
            if (ArchSignatureFilter != null) ArchSignatureFilter.SelectedIndex = 0;
            if (_ctx != null && _ctx.Task != null)
            {
                string selectedId = ArchiveGrid.SelectedItem is ArchiveRow ? ((ArchiveRow)ArchiveGrid.SelectedItem).ArchiveId : null;
                ApplyArchiveFilter(selectedId, true);
            }
        }

        private ArchiveRow BuildArchiveRow(ArchiveExportRecord rec, AppServices svc, Dictionary<string, User> users, Dictionary<string, string> versionByPdf)
        {
            string full = Path.Combine(svc.Paths.DataDir, (rec.RelativePath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar));
            bool exists = File.Exists(full);
            ArchiveVerifyResult rv;
            _reverify.TryGetValue(rec.ArchiveId, out rv);

            bool integrityOk;
            string integrityDetail;
            string sigStatus;
            string sigDetail;
            string formatVersion = rec.FormatVersion;
            string archiveSha = rec.ArchiveSha256;
            if (rv != null)
            {
                integrityOk = rv.IntegrityOk;
                integrityDetail = rv.IntegrityText + (rv.Problems != null && rv.Problems.Count > 0 ? "（" + string.Join("；", rv.Problems) + "）" : string.Empty);
                sigStatus = rv.SignatureStatus;
                sigDetail = rv.SignatureDetail;
                if (!string.IsNullOrEmpty(rv.FormatVersion)) formatVersion = rv.FormatVersion;
                if (!string.IsNullOrEmpty(rv.ArchiveSha256)) archiveSha = rv.ArchiveSha256;
            }
            else
            {
                integrityOk = rec.IntegrityOk;
                integrityDetail = rec.IntegrityOk ? "哈希清单校验通过（生成时自校验）" : "生成时完整性自校验未通过";
                sigStatus = rec.SignatureStatus;
                sigDetail = string.Empty;
            }
            string integrityText;
            string integrityDisplay;
            Brush integrityFg = UiBrushes.SuccessFg;
            if (!exists)
            {
                integrityText = "文件缺失";
                integrityDisplay = "文件缺失（归档记录保留；文件不在 Archives/ 目录或已被移动/删除）";
                integrityFg = UiBrushes.DangerFg;
            }
            else if (integrityOk)
            {
                integrityText = "通过";
                integrityDisplay = "通过：" + integrityDetail;
            }
            else
            {
                integrityText = "校验失败";
                integrityDisplay = "失败：" + integrityDetail;
                integrityFg = UiBrushes.DangerFg;
            }

            string sigShort, sigTip, sigDisplay;
            Brush sigFg;
            SignatureDisplay(sigStatus, out sigShort, out sigTip, out sigDisplay, out sigFg);
            if (!exists)
            {
                sigDisplay = "可信来源签名：" + sigShort + "（归档文件缺失" + (string.IsNullOrEmpty(sigDetail) ? "" : "；" + sigDetail) + "）";
            }
            else if (!string.IsNullOrEmpty(sigDetail))
            {
                sigDisplay = "可信来源签名：" + sigShort + "（" + sigDetail + "）";
            }

            User exp;
            users.TryGetValue(rec.ExportedBy ?? string.Empty, out exp);
            string exporter = exp != null ? exp.Name + "（" + exp.EmployeeNo + "）" : (rec.ExportedBy ?? "—");
            var flags = new List<string>();
            if (rec.IsTimeAnomaly) flags.Add("时间异常");
            return new ArchiveRow
            {
                ArchiveId = rec.ArchiveId,
                FileName = rec.FileName,
                FullPath = full,
                TimeText = TimeText.ToLocalDisplay(rec.ExportedAtUtc),
                VersionText = ArchiveVersionText(rec, versionByPdf),
                SizeText = RowFactory.Size(exists ? new FileInfo(full).Length : rec.FileSize),
                IntegrityText = integrityText,
                IntegrityFg = integrityFg,
                IntegrityDetail = integrityDisplay,
                SignatureText = sigShort,
                SignatureTip = sigTip,
                SignatureFg = sigFg,
                SignatureDetail = sigDisplay,
                ArchiveNo = string.IsNullOrEmpty(TaskArchiveNo) ? "—" : TaskArchiveNo,
                ExporterText = exporter,
                ExporterId = rec.ExportedBy ?? "—",
                FormatVersion = string.IsNullOrEmpty(formatVersion) ? "—" : formatVersion,
                ManifestSha256 = string.IsNullOrEmpty(rec.ManifestSha256) ? "—" : rec.ManifestSha256,
                ArchiveSha256 = string.IsNullOrEmpty(archiveSha) ? "—" : archiveSha,
                PdfFileName = string.IsNullOrEmpty(rec.ReportFileName) ? "—" : rec.ReportFileName,
                FlagsText = string.Join("、", flags),
                Exists = exists,
                IsTimeAnomaly = rec.IsTimeAnomaly
            };
        }

        private static string ArchiveVersionText(ArchiveExportRecord rec, Dictionary<string, string> versionByPdf)
        {
            string v;
            if (!string.IsNullOrEmpty(rec.ReportFileName) && versionByPdf.TryGetValue(rec.ReportFileName, out v)) return v;
            var m = System.Text.RegularExpressions.Regex.Match(rec.FileName ?? string.Empty, "_R(\\d+)_");
            return m.Success ? "R" + m.Groups[1].Value : "—";
        }

        private static void SignatureDisplay(string status, out string shortText, out string tip, out string display, out Brush fg)
        {
            switch (status)
            {
                case ArchiveSignatureStatus.Valid:
                    shortText = "有效"; tip = "可信来源签名：有效（已用配置的受信任证书验证）"; fg = UiBrushes.SuccessFg; break;
                case ArchiveSignatureStatus.Invalid:
                    shortText = "无效"; tip = "可信来源签名：无效（签名或清单被篡改）"; fg = UiBrushes.DangerFg; break;
                case ArchiveSignatureStatus.Untrusted:
                    shortText = "不受信任"; tip = "可信来源签名：证书不受信任"; fg = UiBrushes.DangerFg; break;
                case ArchiveSignatureStatus.Expired:
                    shortText = "已过期"; tip = "可信来源签名：证书已过期或尚未生效"; fg = UiBrushes.DangerFg; break;
                case ArchiveSignatureStatus.Error:
                    shortText = "验证失败"; tip = "可信来源签名：验证失败"; fg = UiBrushes.DangerFg; break;
                case ArchiveSignatureStatus.NotProvided:
                default:
                    shortText = "未提供"; tip = "可信来源签名：未提供（未配置公司证书，仅执行哈希完整性校验）"; fg = UiBrushes.Muted; break;
            }
            display = "可信来源签名：" + shortText;
        }

        // ===================== 细节弹窗开关 =====================

        private void ArchiveGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            ShowArchiveDetail(ArchiveGrid.SelectedItem as ArchiveRow);
        }

        private void PdfGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            ShowPdfDetail(PdfGrid.SelectedItem as ExportRow);
        }

        private void DetailOverlay_Click(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, ArchiveOverlay)) CloseDetail_Click(sender, e);
            else if (ReferenceEquals(e.OriginalSource, PdfOverlay)) ClosePdfDetail_Click(sender, e);
            e.Handled = true;
        }

        private void DetailCard_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        private void DetailOverlay_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            if (ArchiveOverlay.Visibility == Visibility.Visible) CloseDetail_Click(sender, e);
            else if (PdfOverlay.Visibility == Visibility.Visible) ClosePdfDetail_Click(sender, e);
            else return;
            e.Handled = true;
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            _suppress = true;
            ArchiveGrid.SelectedItem = null;
            _suppress = false;
            ShowArchiveDetail(null);
        }

        private void ClosePdfDetail_Click(object sender, RoutedEventArgs e)
        {
            _suppress = true;
            PdfGrid.SelectedItem = null;
            _suppress = false;
            ShowPdfDetail(null);
        }

        private static void SetFold(FrameworkElement panel, TextBlock hint, System.Windows.Shapes.Path chevron, bool expand)
        {
            panel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            hint.Text = expand ? "点击收起" : "点击展开";
            chevron.RenderTransform = new RotateTransform(expand ? 0 : -90);
        }

        private void ArchMoreToggle_Click(object sender, MouseButtonEventArgs e)
        {
            SetFold(ArchMorePanel, ArchMoreToggleHint, ArchMoreChevron, ArchMorePanel.Visibility != Visibility.Visible);
            e.Handled = true;
        }

        private void PdfMoreToggle_Click(object sender, MouseButtonEventArgs e)
        {
            SetFold(PdfMorePanel, PdfMoreToggleHint, PdfMoreChevron, PdfMorePanel.Visibility != Visibility.Visible);
            e.Handled = true;
        }

        private void SectionToggle_Click(object sender, MouseButtonEventArgs e)
        {
            bool expand = SectionPanel.Visibility != Visibility.Visible;
            SectionPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            SectionHint.Text = expand ? "点击收起" : "点击展开";
            SectionChevron.RenderTransform = new RotateTransform(expand ? 0 : -90);
            e.Handled = true;
        }

        private static void ResetFold(Grid panel, TextBlock hint, System.Windows.Shapes.Path chevron)
        {
            panel.Visibility = Visibility.Collapsed;
            hint.Text = "点击展开";
            chevron.RenderTransform = new RotateTransform(-90);
        }

        // ===================== 正式归档详情 =====================

        private void ShowArchiveDetail(ArchiveRow row)
        {
            if (row == null)
            {
                ArchiveOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            ArchiveOverlay.Visibility = Visibility.Visible;
            ResetFold(ArchMorePanel, ArchMoreToggleHint, ArchMoreChevron);
            ArchHint.Text = string.Empty;

            ArchTitle.Text = row.FileName;
            ArchStatusBadge.Background = row.Exists && row.IntegrityText == "通过" ? UiBrushes.SuccessBg
                : (row.Exists ? UiBrushes.NeutralBg : UiBrushes.DangerBg);
            ArchStatusText.Text = row.Exists ? (row.IntegrityText == "通过" ? "完整性通过" : "完整性校验失败") : "归档文件缺失";
            ArchStatusText.Foreground = row.Exists && row.IntegrityText == "通过" ? UiBrushes.SuccessFg
                : (row.Exists ? UiBrushes.DangerFg : UiBrushes.DangerFg);
            ArchSub.Text = Dash(row.TimeText) + " · " + Dash(row.ExporterText);
            ArchArchiveNo.Text = Dash(row.ArchiveNo);
            ArchVersion.Text = Dash(row.VersionText);
            ArchExporter.Text = Dash(row.ExporterText) + " · " + Dash(row.TimeText);
            ArchIntegrity.Text = row.IntegrityDetail;
            ArchIntegrity.Foreground = row.IntegrityText == "通过" ? UiBrushes.SuccessFg : UiBrushes.DangerFg;
            ArchSignature.Text = row.SignatureDetail;
            ArchSignature.Foreground = row.SignatureFg;
            ArchSize.Text = Dash(row.SizeText);
            ArchPdfName.Text = Dash(row.PdfFileName);
            ArchFlags.Visibility = string.IsNullOrEmpty(row.FlagsText) ? Visibility.Collapsed : Visibility.Visible;
            ArchFlags.Text = "审计标记：" + row.FlagsText;
            ArchFullPath.Text = row.FullPath;
            ArchId.Text = Dash(row.ArchiveId);
            ArchFormat.Text = Dash(row.FormatVersion);
            ArchManifestSha.Text = Dash(row.ManifestSha256);
            ArchArchiveSha.Text = Dash(row.ArchiveSha256);
            ArchExporterId.Text = Dash(row.ExporterId);
            ArchOpenBtn.IsEnabled = true;
            ArchOpenDirBtn.IsEnabled = true;
            ArchCopyPathBtn.IsEnabled = true;
            ArchReverifyBtn.IsEnabled = row.Exists;
            if (!row.Exists) SetArchHint("归档文件缺失：记录仍保留，可打开归档文件夹检查 Archives/ 目录或从备份恢复。", true);
        }

        private void SetArchHint(string text, bool error, bool success = false)
        {
            ArchHint.Text = text;
            ArchHint.Foreground = error ? UiBrushes.DangerFg : (success ? UiBrushes.SuccessFg : UiBrushes.Muted);
        }

        private void ArchOpen_Click(object sender, RoutedEventArgs e)
        {
            var row = ArchiveGrid.SelectedItem as ArchiveRow;
            if (row == null) return;
            if (!row.Exists)
            {
                SetArchHint("归档文件缺失，无法打开：" + row.FullPath, true);
                return;
            }
            var w = new ArchiveViewerWindow(_ctx.Svc, row.FullPath) { Owner = Owner };
            w.ShowDialog();
            if (w.ImportedResult != null && ArchiveImported != null) ArchiveImported(w.ImportedResult);
        }

        private void ArchOpenDir_Click(object sender, RoutedEventArgs e)
        {
            var row = ArchiveGrid.SelectedItem as ArchiveRow;
            if (row == null) return;
            try
            {
                if (row.Exists) { ShellHelper.RevealFile(row.FullPath); SetArchHint("已在资源管理器中定位归档文件。", false); }
                else { ShellHelper.OpenFolder(_ctx.Svc.Paths.ArchivesDir); SetArchHint("归档文件缺失，已打开归档文件夹。", false); }
            }
            catch (Exception ex)
            {
                SetArchHint("无法打开归档文件夹：" + ex.Message, true);
            }
        }

        private void ArchCopyPath_Click(object sender, RoutedEventArgs e)
        {
            var row = ArchiveGrid.SelectedItem as ArchiveRow;
            if (row == null) return;
            try
            {
                Clipboard.SetText(row.FullPath ?? string.Empty);
                SetArchHint("已复制归档完整路径到剪贴板。", false, true);
            }
            catch (Exception ex)
            {
                SetArchHint("复制失败（剪贴板可能被其他程序占用，请重试）：" + ex.Message, true);
            }
        }

        private void ArchReverify_Click(object sender, RoutedEventArgs e)
        {
            var row = ArchiveGrid.SelectedItem as ArchiveRow;
            if (row == null) return;
            if (!row.Exists)
            {
                SetArchHint("归档文件缺失，无法重新校验：" + row.FullPath, true);
                return;
            }
            try
            {
                var rv = _ctx.Svc.Archives.Verify(row.FullPath);
                _reverify[row.ArchiveId] = rv;
                _pendingSelectArchiveId = row.ArchiveId;
                _pendingArchHint = "已重新校验（只更新校验状态，不修改归档内容）：完整性" + (rv.IntegrityOk ? "通过" : "失败") + "；" + rv.SignatureText +
                                   (rv.Problems != null && rv.Problems.Count > 0 ? "；问题：" + string.Join("；", rv.Problems) : string.Empty);
                _pendingArchHintKind = rv.IntegrityOk ? "ok" : "error";
                Reload();
            }
            catch (Exception ex)
            {
                SetArchHint("重新校验失败：" + ex.Message, true);
            }
        }

        // ===================== 成功结果固定区 =====================

        private void HideSuccessPanel()
        {
            _successTaskId = null;
            _lastArchivePath = null;
            _lastPdfPath = null;
            SuccessPanel.Visibility = Visibility.Collapsed;
        }

        private void ShowSuccessPanel(ReportExport export, ArchiveExportResult arch, string pdfPath, string archiveNote)
        {
            if (_ctx == null || _ctx.Task == null || export == null) return;
            _successTaskId = _ctx.Task.TaskId;
            _lastPdfPath = pdfPath;
            _lastArchivePath = arch != null ? arch.FilePath : null;
            SuccessPanel.Visibility = Visibility.Visible;

            if (arch != null)
            {
                SuccessPanel.Background = (Brush)FindResource("BrushSuccessBg");
                SuccessTitle.Foreground = (Brush)FindResource("BrushSuccess");
                SuccessTitle.Text = "✓ 归档已生成并通过完整性校验";
                string sigShort, sigTip, sigDisplay;
                Brush sigFg;
                SignatureDisplay(arch.SignatureStatus, out sigShort, out sigTip, out sigDisplay, out sigFg);
                SuccessMeta.Text = "任务编号：" + Dash(_ctx.Task.TaskNo) + " ｜ 报告版本：R" + export.ReportVersion + " ｜ 哈希完整性：通过 ｜ " + sigDisplay +
                                   (arch.SignatureStatus == ArchiveSignatureStatus.NotProvided ? "（仅基础哈希完整性，非公司签名）" : string.Empty);
                SuccessFile.Text = "归档文件：" + arch.FileName + "（" + RowFactory.Size(arch.FileSize) + "）";
                SuccessPath.Text = "保存位置：" + Path.GetDirectoryName(arch.FilePath);
                SuccessPath.ToolTip = arch.FilePath;
                SuccessOpenArchiveBtn.IsEnabled = true;
                SuccessOpenArchiveDirBtn.IsEnabled = true;
                SuccessCopyPathBtn.IsEnabled = true;
                SuccessOpenPdfBtn.IsEnabled = !string.IsNullOrEmpty(pdfPath) && File.Exists(pdfPath);
            }
            else
            {
                SuccessPanel.Background = (Brush)FindResource("BrushWarningBg");
                SuccessTitle.Foreground = (Brush)FindResource("BrushWarning");
                SuccessTitle.Text = "归档未生成：PDF 报告已生成，但 .fclogx 正式归档未完成";
                SuccessMeta.Text = "任务编号：" + Dash(_ctx.Task.TaskNo) + " ｜ 报告版本：R" + export.ReportVersion + " ｜ 原因：" + (string.IsNullOrEmpty(archiveNote) ? "未知" : archiveNote);
                SuccessFile.Text = "PDF 文件：" + export.FileName + "（" + RowFactory.Size(export.FileSize) + "）";
                SuccessPath.Text = "PDF 保存位置：" + _ctx.Svc.Paths.ReportsDir + "（归档任务未完成，不能视为正式归档）";
                SuccessPath.ToolTip = pdfPath;
                SuccessOpenArchiveBtn.IsEnabled = false;
                SuccessOpenArchiveDirBtn.IsEnabled = true; // 仍允许打开归档文件夹检查
                SuccessCopyPathBtn.IsEnabled = false;
                SuccessOpenPdfBtn.IsEnabled = !string.IsNullOrEmpty(pdfPath) && File.Exists(pdfPath);
            }
        }

        private void SuccessOpenArchive_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastArchivePath) || !File.Exists(_lastArchivePath))
            {
                DialogService.Warn(Owner, "打开归档", "归档文件缺失：\n" + (_lastArchivePath ?? "（无）") + "\n\n可打开归档文件夹检查或从备份恢复。");
                return;
            }
            var w = new ArchiveViewerWindow(_ctx.Svc, _lastArchivePath) { Owner = Owner };
            w.ShowDialog();
            if (w.ImportedResult != null && ArchiveImported != null) ArchiveImported(w.ImportedResult);
        }

        private void SuccessOpenArchiveDir_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!string.IsNullOrEmpty(_lastArchivePath) && File.Exists(_lastArchivePath)) ShellHelper.RevealFile(_lastArchivePath);
                else ShellHelper.OpenFolder(_ctx.Svc.Paths.ArchivesDir);
            }
            catch (Exception ex)
            {
                DialogService.Error(Owner, "打开归档文件夹", "无法打开归档文件夹：" + ex.Message);
            }
        }

        private void SuccessCopyPath_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastArchivePath))
            {
                Toast("没有可复制的归档路径", true);
                return;
            }
            try
            {
                Clipboard.SetText(_lastArchivePath);
                Toast("已复制归档完整路径");
            }
            catch (Exception ex)
            {
                DialogService.Error(Owner, "复制完整路径", "复制失败（剪贴板可能被其他程序占用，请重试）：" + ex.Message);
            }
        }

        private void SuccessOpenPdf_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastPdfPath) || !File.Exists(_lastPdfPath))
            {
                DialogService.Warn(Owner, "打开 PDF", "本次生成的 PDF 文件缺失：\n" + (_lastPdfPath ?? "（无）"));
                return;
            }
            try
            {
                ShellHelper.OpenFile(_lastPdfPath);
            }
            catch (Exception ex)
            {
                DialogService.Error(Owner, "打开 PDF", "无法打开 PDF：" + ex.Message);
            }
        }

        // ===================== PDF 报告详情（次要区域） =====================

        private static Brush VerifyBg(string verify)
        {
            if (verify == "校验一致") return UiBrushes.SuccessBg;
            if (verify == "文件缺失" || verify == "哈希不一致" || verify == "读取失败") return UiBrushes.DangerBg;
            return UiBrushes.NeutralBg;
        }

        private void ShowPdfDetail(ExportRow row)
        {
            if (row == null)
            {
                PdfOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            PdfOverlay.Visibility = Visibility.Visible;
            ResetFold(PdfMorePanel, PdfMoreToggleHint, PdfMoreChevron);
            PdfHint.Text = string.Empty;
            PdfTitle.Text = row.FileName;
            PdfStatusBadge.Background = VerifyBg(row.VerifyText);
            PdfStatusText.Text = row.VerifyText;
            PdfStatusText.Foreground = row.VerifyFg;
            PdfSub.Text = Dash(row.TimeText) + " · " + Dash(row.ExporterText);
            PdfArchive.Text = Dash(row.ArchiveNo);
            PdfTime.Text = Dash(row.TimeText);
            PdfExporter.Text = Dash(row.ExporterText);
            PdfSize.Text = Dash(row.SizeText);
            PdfPath.Text = Dash(row.RelativePath);
            PdfFileSha.Text = Dash(row.PdfSha256);
            PdfContentSha.Text = Dash(row.ContentSha256);
            PdfFlags.Visibility = string.IsNullOrEmpty(row.FlagsText) ? Visibility.Collapsed : Visibility.Visible;
            PdfFlags.Text = "审计标记：" + row.FlagsText;
            PdfVersion.Text = Dash(row.VersionText);
            PdfSignature.Text = row.SignatureText == "已签署" ? "已签署（" + Dash(row.SignerText) + "，现场手写确认）" : "未签署（报告明确标注“未签署”）";
            PdfCopyShaBtn.IsEnabled = !string.IsNullOrEmpty(row.PdfSha256);
        }

        private void SetPdfHint(string text, bool error, bool success = false)
        {
            PdfHint.Text = text;
            PdfHint.Foreground = error ? UiBrushes.DangerFg : (success ? UiBrushes.SuccessFg : UiBrushes.Muted);
        }

        // ===================== 生成新归档（PDF + .fclogx） =====================

        private void ExportPdf_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            string archive = (ArchiveBox.Text ?? string.Empty).Trim();
            if (archive.Length == 0)
            {
                if (!DialogService.Confirm(Owner, "生成新归档", "尚未填写归档编号。\n\n不填归档编号也可以生成，报告中的“归档编号”将为空。仍要生成吗？", "仍要生成", "取消")) return;
            }
            try
            {
                var w = new ReportPreviewWindow(_ctx.Svc, _ctx.Task.TaskId, _ctx.User, _ctx.SessionId, archive) { Owner = Owner };
                if (w.ShowDialog() != true || w.ResultExport == null) return;
                var export = w.ResultExport;
                var arch = w.ResultArchive;
                _pendingSelectName = export.FileName;
                if (arch != null) _pendingSelectArchiveId = arch.ArchiveId;
                ShowSuccessPanel(export, arch, w.ResultPdfPath, w.ResultArchiveNote);
                ResetArchiveFilters();
                _suppressDetailAfterReload = true;
                _ctx.NotifyChanged();
                Toast(arch != null ? "归档已生成：R" + export.ReportVersion + " · " + arch.FileName : "PDF 已生成，但归档未完成：R" + export.ReportVersion, arch == null);
            }
            catch (Exception ex)
            {
                LogService.Error("生成归档失败", ex);
                DialogService.Error(Owner, "生成新归档", "生成失败：" + ex.Message);
            }
        }

        // ===================== PDF 记录操作 =====================

        private void OpenPdf_Click(object sender, RoutedEventArgs e)
        {
            var row = PdfGrid.SelectedItem as ExportRow;
            if (row == null) return;
            if (string.IsNullOrEmpty(row.AbsolutePath) || !File.Exists(row.AbsolutePath))
            {
                DialogService.Warn(Owner, "打开 PDF", "报告文件缺失：\n" + row.RelativePath + "\n\n导出记录仍保留，可点击「重新校验」刷新状态。");
                Reload();
                SetPdfHint("报告文件缺失：" + row.RelativePath + "（导出记录仍保留；可检查 Reports/ 目录或备份）。", true);
                return;
            }
            try
            {
                ShellHelper.OpenFile(row.AbsolutePath);
                SetPdfHint("已用系统默认 PDF 程序打开：" + row.FileName, false);
            }
            catch (Exception ex)
            {
                SetPdfHint("无法打开 PDF：" + ex.Message, true);
            }
        }

        private void OpenDir_Click(object sender, RoutedEventArgs e)
        {
            var row = PdfGrid.SelectedItem as ExportRow;
            if (row == null) return;
            try
            {
                if (!string.IsNullOrEmpty(row.AbsolutePath) && File.Exists(row.AbsolutePath))
                {
                    ShellHelper.RevealFile(row.AbsolutePath);
                    SetPdfHint("已在资源管理器中定位报告文件。", false);
                }
                else
                {
                    ShellHelper.OpenFolder(_ctx.Svc.Paths.ReportsDir);
                    SetPdfHint("报告文件缺失，已打开 Reports/ 目录。", false);
                }
            }
            catch (Exception ex)
            {
                SetPdfHint("无法打开目录：" + ex.Message, true);
            }
        }

        private void CopySha_Click(object sender, RoutedEventArgs e)
        {
            var row = PdfGrid.SelectedItem as ExportRow;
            if (row == null) return;
            try
            {
                Clipboard.SetText(row.PdfSha256 ?? string.Empty);
                SetPdfHint("已复制 PDF SHA-256 到剪贴板。", false);
            }
            catch (Exception ex)
            {
                SetPdfHint("复制失败（剪贴板可能被其他程序占用，请重试）：" + ex.Message, true);
            }
        }

        private void Reverify_Click(object sender, RoutedEventArgs e)
        {
            var row = PdfGrid.SelectedItem as ExportRow;
            Reload();
            if (row != null)
            {
                _suppress = true;
                PdfGrid.SelectedItem = _exports.FirstOrDefault(x => x.FileName == row.FileName);
                _suppress = false;
                ShowPdfDetail(PdfGrid.SelectedItem as ExportRow);
            }
            SetPdfHint("已重新计算历史导出 PDF 的 SHA-256 并与记录比对。", false);
        }
    }
}
