using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// §6 导出前浏览确认与手写签名：
    /// 真实数据快照预览（分页）→ 末页手写签名 → 确认生成 → 最终 PDF（+ .fclogx）→ 校验并显示保存位置。
    /// 预览绑定数据快照摘要：预览后业务数据变化会提示刷新并暂停生成，避免签署与最终导出内容不一致。
    /// </summary>
    public partial class ReportPreviewWindow : Window
    {
        private readonly AppServices _svc;
        private readonly string _taskId;
        private readonly User _user;
        private readonly string _sessionId;
        private readonly string _archive;
        private ReportPreview _preview;
        private readonly List<FrameworkElement> _pages = new List<FrameworkElement>();
        private int _currentPage;
        private bool _stale;
        private bool _busy;

        private InkCanvas _sigPad;
        private TextBlock _sigStateText;

        /// <summary>生成成功后的导出记录；取消/返回时为 null。</summary>
        public ReportExport ResultExport { get; private set; }
        public string ResultPdfPath { get; private set; }
        public string ResultArchivePath { get; private set; }
        /// <summary>本次生成的 .fclogx 归档结果（含哈希完整性、签名状态、自校验结论）；未生成时为 null。</summary>
        public ArchiveExportResult ResultArchive { get; private set; }
        /// <summary>归档未生成或生成失败时的原因说明。</summary>
        public string ResultArchiveNote { get; private set; }

        public ReportPreviewWindow(AppServices svc, string taskId, User user, string sessionId, string archiveNo)
        {
            if (svc == null) throw new ArgumentNullException(nameof(svc));
            if (user == null) throw new ArgumentNullException(nameof(user));
            _svc = svc;
            _taskId = taskId;
            _user = user;
            _sessionId = sessionId;
            _archive = (archiveNo ?? string.Empty).Trim();
            InitializeComponent();
            Loaded += delegate
            {
                try
                {
                    BuildFreshPreview();
                }
                catch (Exception ex)
                {
                    LogService.Error("打开报告预览失败", ex);
                    DialogService.Error(this, "报告预览", "无法生成预览：" + ex.Message);
                    Close();
                }
            };
            Activated += delegate { CheckStaleOnActivate(); };
        }

        private void BuildFreshPreview()
        {
            _preview = _svc.Reports.BuildPreview(_taskId, _user, _archive);
            _stale = false;
            StaleBanner.Visibility = Visibility.Collapsed;
            ConfirmBtn.IsEnabled = true;
            UnsignedBtn.IsEnabled = true;
            RenderPreview();
            UpdateHeader();
        }

        private void DoRefresh()
        {
            if (_busy) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                BuildFreshPreview();
                Mouse.OverrideCursor = null;
                BottomHint.Text = "已刷新预览 · " + DateTime.Now.ToString("HH:mm:ss") + " · 数据快照 " + ShortSha(_preview.SnapshotSha256);
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                LogService.Error("刷新报告预览失败", ex);
                DialogService.Error(this, "刷新预览", "刷新预览失败：" + ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private static string ShortSha(string sha)
        {
            if (string.IsNullOrEmpty(sha)) return "—";
            return sha.Length > 12 ? sha.Substring(0, 12) + "…" : sha;
        }

        private void UpdateHeader()
        {
            if (_preview == null || _preview.Data == null) return;
            var d = _preview.Data;
            MetaText.Text = "任务编号 " + d.TaskNo + " · " + d.TaskName + " · 报告版本 R" + d.ReportVersion +
                            " · 导出人 " + d.ExporterName + "（" + d.ExporterEmployeeNo + "）" +
                            " · 归档编号 " + (d.ArchiveNo.Length > 0 ? d.ArchiveNo : "未填写") +
                            (_preview.IsTimeAnomaly ? " · 时间异常" : string.Empty);
            SnapshotBadgeText.Text = _stale ? "快照已过期" : "数据快照已绑定";
            SnapshotBadge.Background = _stale ? Res("BrushDangerBg") : Res("BrushAccentSoft");
            SnapshotBadgeText.Foreground = _stale ? Res("BrushDanger") : Res("BrushAccent");
            SnapshotBadge.ToolTip = "预览数据快照摘要（SHA-256）：\n" + _preview.SnapshotSha256 + "\n签署与导出均绑定此摘要";
        }

        private static Brush Res(string key)
        {
            return (Brush)Application.Current.FindResource(key);
        }

        // ===================== 快照变化检测 =====================

        private bool ComputeStale()
        {
            try
            {
                var cur = _svc.Reports.BuildPreview(_taskId, _user, _archive);
                return !string.Equals(cur.SnapshotSha256, _preview.SnapshotSha256, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private void CheckStaleOnActivate()
        {
            if (_busy || _stale || _preview == null) return;
            if (ComputeStale()) MarkStale();
        }

        private void MarkStale()
        {
            if (_stale) return;
            _stale = true;
            ClearSignature();
            StaleBanner.Visibility = Visibility.Visible;
            ConfirmBtn.IsEnabled = false;
            UnsignedBtn.IsEnabled = false;
            UpdateHeader();
        }

        private bool OfferRefresh()
        {
            if (!DialogService.Confirm(this, "预览已过期", "业务数据在预览后发生了变化，不能按当前预览签署或导出。\n\n是否立即刷新预览？（刷新后需重新签名）", "刷新预览", "取消"))
            {
                return false;
            }
            DoRefresh();
            return !_stale;
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            DoRefresh();
        }

        private void Back_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            Close();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && !_busy)
            {
                Close();
            }
        }

        // ===================== 手写签名 =====================

        private void ClearSignature()
        {
            if (_sigPad != null)
            {
                _sigPad.Strokes.Clear();
            }
            UpdateSigState();
        }

        private void UpdateSigState()
        {
            if (_sigStateText == null) return;
            bool has = _sigPad != null && _sigPad.Strokes.Count > 0;
            _sigStateText.Text = has ? "已签名（可清除重签）" : "未签名";
            _sigStateText.Foreground = has ? UiBrushes.SuccessFg : Res("BrushTextMuted");
        }

        private void ClearSign_Click(object sender, RoutedEventArgs e)
        {
            ClearSignature();
            BottomHint.Text = "已清除签名笔迹，可在末页签名区重新签署。";
        }

        /// <summary>把 InkCanvas 笔迹渲染为白底 PNG（透明区域铺白，便于嵌入 PDF）。</summary>
        private byte[] ExportSignaturePng()
        {
            if (_sigPad == null || _sigPad.Strokes.Count == 0) return null;
            int w = (int)Math.Ceiling(_sigPad.ActualWidth);
            int h = (int)Math.Ceiling(_sigPad.ActualHeight);
            if (w < 10 || h < 10) return null;
            try
            {
                var dv = new DrawingVisual();
                using (DrawingContext dc = dv.RenderOpen())
                {
                    dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));
                }
                var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
                rtb.Render(dv);
                rtb.Render(_sigPad);
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(rtb));
                using (var ms = new MemoryStream())
                {
                    enc.Save(ms);
                    return ms.ToArray();
                }
            }
            catch
            {
                return null;
            }
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (_sigPad == null || _sigPad.Strokes.Count == 0)
            {
                ScrollToPage(_pages.Count - 1);
                DialogService.Warn(this, "尚未签名", "请先在末页“现场确认签名”区域手写签名。\n\n如不需要手写签名，请点击「无签名导出」，生成的文件将明确标注“未签署”。");
                return;
            }
            RunExport(true);
        }

        private void Unsigned_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            RunExport(false);
        }

        private void RunExport(bool signed)
        {
            if (_busy || _preview == null) return;
            if (_stale || ComputeStale())
            {
                MarkStale();
                OfferRefresh();
                return;
            }

            byte[] png = null;
            if (signed)
            {
                png = ExportSignaturePng();
                if (png == null)
                {
                    DialogService.Warn(this, "签名读取失败", "无法读取手写笔迹，请点击「清除重签」后重新签署。");
                    return;
                }
            }
            else
            {
                if (!DialogService.Confirm(this, "无签名导出", "当前未手写签名。将生成在报告与归档中明确标注“未签署”的文件，确定继续吗？", "无签名导出", "返回签名"))
                {
                    return;
                }
            }

            _busy = true;
            ConfirmBtn.IsEnabled = false;
            UnsignedBtn.IsEnabled = false;
            RefreshBtn.IsEnabled = false;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                string pdfPath;
                ReportData usedData;
                ReportExport exp = signed
                    ? _svc.Reports.ExportSigned(_taskId, _user, _archive, _sessionId, png, _preview.SnapshotSha256, out pdfPath, out usedData)
                    : _svc.Reports.Export(_taskId, _user, _archive, _sessionId, out pdfPath, out usedData);
                Mouse.OverrideCursor = null;

                ResultExport = exp;
                ResultPdfPath = pdfPath;

                // 生成 .fclogx 专用归档（哈希完整性始终校验；配置证书时才可签名）
                string archivePath = null;
                string archiveNote = null;
                try
                {
                    archivePath = CreateArchiveForExport(exp, pdfPath, usedData, out archiveNote);
                }
                catch (Exception aex)
                {
                    LogService.Error("生成 .fclogx 归档失败", aex);
                    archiveNote = "归档生成失败：" + aex.Message;
                }
                ResultArchiveNote = archiveNote;
                ResultArchivePath = archivePath;

                // 生成后校验：文件存在、长度一致、SHA-256 与记录一致、.sha256 校验文件存在
                bool pdfExists = File.Exists(pdfPath);
                string actualSha = pdfExists ? Sha256Helper.ComputeFile(pdfPath) : string.Empty;
                bool pdfOk = pdfExists && string.Equals(actualSha, exp.PdfSha256, StringComparison.OrdinalIgnoreCase) && File.Exists(pdfPath + ".sha256");

                var sb = new StringBuilder();
                sb.AppendLine(pdfOk ? "报告已生成并通过校验。" : "报告已生成，但生成后校验异常！");
                sb.AppendLine();
                sb.AppendLine("报告版本：R" + exp.ReportVersion + "　签名：" + (!string.IsNullOrEmpty(exp.SignatureId) ? "已签署（" + _user.Name + "）" : "未签署"));
                sb.AppendLine("PDF：Reports\\" + exp.FileName + "（" + RowFactory.Size(exp.FileSize) + "）");
                sb.AppendLine("PDF SHA-256：" + exp.PdfSha256);
                sb.AppendLine("校验：" + (pdfOk ? "文件哈希与记录一致 · 同目录 .sha256 校验文件已生成" : "文件哈希与记录不一致或校验文件缺失"));
                if (!string.IsNullOrEmpty(archivePath))
                {
                    sb.AppendLine("归档：Archives\\" + Path.GetFileName(archivePath) + "（重新打开校验通过）");
                }
                else if (archiveNote != null)
                {
                    sb.AppendLine("归档：" + archiveNote);
                }
                sb.AppendLine();
                sb.AppendLine("保存位置：" + Path.GetDirectoryName(pdfPath));

                if (pdfOk)
                {
                    DialogService.Success(this, "生成报告", sb.ToString());
                    DialogResult = true;
                }
                else
                {
                    DialogService.Error(this, "生成报告", sb.ToString());
                }
            }
            catch (PreviewChangedException ex)
            {
                Mouse.OverrideCursor = null;
                MarkStale();
                DialogService.Warn(this, "预览已过期", ex.Message);
                DoRefresh();
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                LogService.Error("生成报告失败", ex);
                DialogService.Error(this, "生成报告", "生成失败：" + ex.Message + "\n\n未完成的临时文件与待完成记录已按可恢复状态机清理，可重试或点击「刷新预览」。");
            }
            finally
            {
                Mouse.OverrideCursor = null;
                _busy = false;
                RefreshBtn.IsEnabled = true;
                if (!_stale)
                {
                    ConfirmBtn.IsEnabled = true;
                    UnsignedBtn.IsEnabled = true;
                }
            }
        }
    }
}
