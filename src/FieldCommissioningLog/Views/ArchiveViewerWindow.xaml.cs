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
    /// §4.4 专用查看器：先验证（哈希完整性 + 可信来源签名分层展示），再只读展示任务、清单、历史、人员、更新、问题、附件、PDF 与签名状态。
    /// 原归档不可编辑；“导入为新任务/新副本”会创建新的任务副本，不改变原件。
    /// </summary>
    public partial class ArchiveViewerWindow : Window
    {
        private sealed class AttachmentRowView
        {
            public string FileName { get; set; }
            public string EntryPath { get; set; }
            public string SizeText { get; set; }
            public string StatusText { get; set; }
            public string LinkText { get; set; }
            public bool Missing { get; set; }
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

        public ArchiveImportResult ImportedResult { get; private set; }

        public ArchiveViewerWindow(AppServices svc, string initialArchivePath = null)
        {
            _svc = svc;
            InitializeComponent();
            _archivePath = initialArchivePath;
            Loaded += delegate
            {
                if (!string.IsNullOrEmpty(_archivePath)) LoadArchive(_archivePath);
            };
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
            try
            {
                Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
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
            UpdateStatusUi();
            BindContent();
        }

        private void UpdateStatusUi()
        {
            var v = _verify;
            if (v == null) return;
            ArchiveFileText.Text = Path.GetFileName(_archivePath) + " · " + FormatSize(v.ArchiveSize) + " · " + _archivePath;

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

            var taskFields = _task != null ? _task.TaskFields : new List<KeyValuePair<string, string>>();
            if (taskFields == null || taskFields.Count == 0)
            {
                taskFields = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("任务编号", v.TaskNo ?? string.Empty),
                    new KeyValuePair<string, string>("任务名称", v.TaskName ?? string.Empty),
                    new KeyValuePair<string, string>("归档 ID", v.ArchiveId ?? string.Empty),
                    new KeyValuePair<string, string>("格式版本", v.FormatVersion ?? string.Empty),
                    new KeyValuePair<string, string>("导出时间", v.ExportTimeText ?? string.Empty),
                    new KeyValuePair<string, string>("导出人", v.ExportedByText ?? string.Empty)
                };
            }
            TaskGrid.ItemsSource = taskFields;

            ChecklistGrid.ItemsSource = _checklist != null ? _checklist.Items : new List<ReportItemRow>();
            HistoryGrid.ItemsSource = _history != null ? _history.Events : new List<ReportEventRow>();
            ReviewsGrid.ItemsSource = _history != null ? _history.Reviews : new List<ReportReviewRow>();
            ParticipantsGrid.ItemsSource = _members != null ? _members.Participants : new List<ReportParticipant>();
            SessionsGrid.ItemsSource = _members != null ? _members.Sessions : new List<ReportSessionRow>();
            UpdatesGrid.ItemsSource = _updates != null ? _updates.Updates : new List<ReportUpdateRow>();
            IssuesGrid.ItemsSource = _issues != null ? _issues.Issues : new List<ReportIssueRow>();
            IssueDetailText.Text = (_issues == null || _issues.Issues.Count == 0) ? "（无问题整改记录）" : "（在列表中选中一个问题查看详情与处理日志）";

            // 附件
            _attachRows = new List<AttachmentRowView>();
            if (v.Manifest != null && v.Manifest.Attachments != null)
            {
                foreach (var a in v.Manifest.Attachments)
                {
                    _attachRows.Add(new AttachmentRowView
                    {
                        FileName = a.FileName,
                        EntryPath = a.EntryPath,
                        SizeText = a.Missing ? "—" : FormatSize(a.Length),
                        StatusText = a.Missing ? "缺失（归档时已缺失）" : "原件已归档",
                        LinkText = a.LinkText,
                        Missing = a.Missing
                    });
                }
            }
            AttachGrid.ItemsSource = _attachRows;
            AttachPreviewTitle.Text = "附件预览（只读）";
            AttachImage.Visibility = Visibility.Collapsed;
            AttachTextBox.Visibility = Visibility.Collapsed;
            AttachHint.Visibility = Visibility.Visible;
            AttachHint.Text = _attachRows.Count == 0 ? "归档中没有附件。" : "选择左侧附件以只读预览图片或文本内容。";
            OpenAttachBtn.IsEnabled = false;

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
                string pdfSha = Sha256Helper.ComputeBytes(v.ReportPdf);
                string entrySha = "—";
                if (v.Manifest != null && v.Manifest.Files != null)
                {
                    var fe = v.Manifest.Files.FirstOrDefault(x => x.Path == ArchiveFormat.ReportPath);
                    if (fe != null) entrySha = fe.Sha256;
                }
                PdfInfoText.Text = "文件：report.pdf ｜ 大小：" + FormatSize(v.ReportPdf.Length) + " ｜ 页数：" + pages +
                                   "\nPDF SHA-256：" + pdfSha +
                                   "\n清单登记 SHA-256：" + entrySha + "（" + (string.Equals(pdfSha, entrySha, StringComparison.OrdinalIgnoreCase) ? "一致" : "不一致") + "）" +
                                   "\n报告版本：R" + (v.Manifest != null ? v.Manifest.ReportVersion : 0) + " ｜ 现场手写签名：" +
                                   (v.Manifest != null && v.Manifest.Signed ? "已签署" : "未签署") +
                                   "\n完整性校验：" + (v.IntegrityOk ? "通过" : "失败") + " ｜ " + v.SignatureText;
                OpenPdfBtn.IsEnabled = true;
            }
            else
            {
                PdfInfoText.Text = "归档中不包含 report.pdf（文件缺失）。";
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
                                   "\n签署时间：" + (hm.SignedAtTimeText ?? string.Empty) + "\n签名记录 ID：" + (hm.SignatureId ?? string.Empty) +
                                   "\n报告版本：R" + hm.ReportVersion + "\n预览数据摘要：" + (hm.SnapshotSha256 ?? string.Empty) +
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
                sb.AppendLine("清单摘要（manifest.json 的 SHA-256）：" + (v.ManifestDigest ?? "—"));
                sb.AppendLine("签名者：" + (v.SignerSubject ?? "—"));
                sb.AppendLine("证书指纹：" + (v.SignerThumbprint ?? "—"));
                sb.AppendLine("证书有效期（UTC）：" + (v.CertNotBefore ?? "—") + " ~ " + (v.CertNotAfter ?? "—"));
                sb.AppendLine("吊销状态：未在线检查（离线环境）");
                sb.AppendLine("说明：哈希完整性证明内容与清单一致，不证明来源身份；数字签名验证签名主体及签名后内容完整性，与本页手写签名无关。");
            }
            else
            {
                sb.AppendLine("未配置/未提供公司证书签名：仅执行哈希完整性校验；不得将哈希通过等同于公司签名有效。");
            }
            DigitalSigText.Text = sb.ToString();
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

        private void IssuesGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var iss = IssuesGrid.SelectedItem as ReportIssueRow;
            if (iss == null)
            {
                IssueDetailText.Text = "（未选择问题）";
                return;
            }
            var sb = new StringBuilder();
            sb.AppendLine("【" + iss.Title + "】" + (iss.IsClosed ? "（已关闭）" : "（处理中）"));
            sb.AppendLine("基本信息: " + iss.MetaText);
            if (!string.IsNullOrWhiteSpace(iss.Description)) sb.AppendLine("问题描述: " + iss.Description);
            if (!string.IsNullOrWhiteSpace(iss.ProcessText)) sb.AppendLine("处理过程: " + iss.ProcessText);
            sb.AppendLine("复测: " + iss.RetestText);
            if (!string.IsNullOrWhiteSpace(iss.CloseText)) sb.AppendLine(iss.CloseText);
            if (iss.Logs != null && iss.Logs.Count > 0)
            {
                sb.AppendLine("处理日志：");
                foreach (var l in iss.Logs)
                {
                    sb.AppendLine("  · " + l.TimeText + " | " + l.ActionText + " | " + l.OperatorText + (string.IsNullOrEmpty(l.FlagsText) ? "" : " | " + l.FlagsText));
                    if (!string.IsNullOrWhiteSpace(l.Detail)) sb.AppendLine("      " + l.Detail.Replace("\n", " "));
                }
            }
            IssueDetailText.Text = sb.ToString();
        }

        private void AttachGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var row = AttachGrid.SelectedItem as AttachmentRowView;
            AttachImage.Visibility = Visibility.Collapsed;
            AttachTextBox.Visibility = Visibility.Collapsed;
            AttachHint.Visibility = Visibility.Visible;
            AttachImage.Source = null;
            OpenAttachBtn.IsEnabled = false;
            if (row == null) return;
            AttachPreviewTitle.Text = "附件预览（只读）：" + row.FileName;
            byte[] bytes;
            if (row.Missing || string.IsNullOrEmpty(row.EntryPath) || !_verify.Files.TryGetValue(row.EntryPath, out bytes))
            {
                AttachHint.Text = "归档中缺少该附件原件（导出归档时源文件已缺失），仅保留索引信息。";
                return;
            }
            string ext = (Path.GetExtension(row.FileName) ?? string.Empty).ToLowerInvariant();
            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".gif")
            {
                try
                {
                    AttachImage.Source = ToBitmap(bytes);
                    AttachImage.Visibility = Visibility.Visible;
                    AttachHint.Visibility = Visibility.Collapsed;
                    OpenAttachBtn.IsEnabled = true;
                    return;
                }
                catch
                {
                }
            }
            if (ext == ".txt" || ext == ".log" || ext == ".csv")
            {
                string text = DecodeText(bytes);
                if (text.Length > 20000) text = text.Substring(0, 20000) + "\n…（内容过长，仅预览前 20000 字符）";
                AttachTextBox.Text = text;
                AttachTextBox.Visibility = Visibility.Visible;
                AttachHint.Visibility = Visibility.Collapsed;
                OpenAttachBtn.IsEnabled = true;
                return;
            }
            AttachHint.Text = "该类型（" + ext + "）不支持内嵌预览，可点击下方按钮用系统程序打开只读临时副本。";
            OpenAttachBtn.IsEnabled = true;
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
            if (!_verify.Files.TryGetValue(entryPath, out bytes)) return null;
            string safe = ArchiveService.SafeFileName(Path.GetFileName(fileName));
            string p = Path.Combine(EnsureTempDir(), safe);
            File.WriteAllBytes(p, bytes);
            return p;
        }

        private void OpenAttach_Click(object sender, RoutedEventArgs e)
        {
            var row = AttachGrid.SelectedItem as AttachmentRowView;
            if (row == null || row.Missing) return;
            try
            {
                string p = ExtractToTemp(row.EntryPath, row.FileName);
                if (p == null) return;
                ShellHelper.OpenFile(p);
            }
            catch (Exception ex)
            {
                DialogService.Error(this, "打开附件", "无法打开附件：" + ex.Message);
            }
        }

        private void OpenPdf_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                string p = ExtractToTemp(ArchiveFormat.ReportPath, "report.pdf");
                if (p == null) return;
                ShellHelper.OpenFile(p);
            }
            catch (Exception ex)
            {
                DialogService.Error(this, "打开 PDF", "无法打开归档内 PDF：" + ex.Message);
            }
        }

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
                Mouse.OverrideCursor = System.Windows.Input.Cursors.Wait;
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
