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
    /// <summary>报告与批次页签：生成完整任务 PDF（归档编号、SHA-256、斜向水印、页码/总页数），查看导出记录与导入批次。</summary>
    public partial class ReportsTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;
        private List<ExportRow> _exports = new List<ExportRow>();
        private bool _suppress;
        private string _pendingSelectName;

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

        public void Reload()
        {
            if (_ctx == null || _ctx.Task == null)
            {
                _exports = new List<ExportRow>();
                _suppress = true;
                ExportGrid.ItemsSource = null;
                _suppress = false;
                BatchGrid.ItemsSource = null;
                BatchCountText.Text = string.Empty;
                CountText.Text = string.Empty;
                EmptyHint.Visibility = Visibility.Collapsed;
                ShowDetail(null);
                return;
            }
            var svc = _ctx.Svc;
            string taskId = _ctx.Task.TaskId;
            string taskArchive = _ctx.Task.ArchiveNo ?? string.Empty;
            if (string.IsNullOrEmpty(ArchiveBox.Text) || !string.IsNullOrEmpty(taskArchive)) ArchiveBox.Text = taskArchive;
            ArchiveBox.ToolTip = "可选；填写后写入任务与导出记录。当前任务的归档编号：" + (taskArchive.Length == 0 ? "（未归档）" : taskArchive);

            string selName = ExportGrid.SelectedItem is ExportRow ? ((ExportRow)ExportGrid.SelectedItem).FileName : _pendingSelectName;
            _pendingSelectName = null;
            var users = svc.Tasks.UserMap();
            var exports = svc.Tasks.ListExports(taskId);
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
            ExportGrid.ItemsSource = _exports;
            ExportGrid.SelectedItem = _exports.FirstOrDefault(r => r.FileName == selName);
            _suppress = false;
            CountText.Text = "共 " + _exports.Count + " 份";
            EmptyHint.Visibility = _exports.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowDetail(ExportGrid.SelectedItem as ExportRow);

            var batches = svc.Tasks.ListBatches(taskId);
            var batchRows = batches.Select(b => RowFactory.BatchRow(b, users)).ToList();
            BatchGrid.ItemsSource = batchRows;
            BatchCountText.Text = "共 " + batchRows.Count + " 个批次";
        }

        private void ExportGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            ShowDetail(ExportGrid.SelectedItem as ExportRow);
        }

        /// <summary>点击遮罩（卡片以外区域）关闭详情；卡片内部点击由 DetailCard_Click 拦截。</summary>
        private void DetailOverlay_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, DetailOverlay)) CloseDetail_Click(sender, e);
            e.Handled = true;
        }

        private void DetailCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        /// <summary>Esc 关闭详情（不干扰弹框内输入框的键盘操作）。</summary>
        private void DetailOverlay_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            if (DetailOverlay.Visibility != Visibility.Visible) return;
            CloseDetail_Click(sender, e);
            e.Handled = true;
        }

        private void MoreToggle_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            bool expand = MorePanel.Visibility != Visibility.Visible;
            MorePanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            MoreToggleHint.Text = expand ? "点击收起" : "点击展开";
            MoreChevron.RenderTransform = new RotateTransform(expand ? 0 : -90);
            e.Handled = true;
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            _suppress = true;
            ExportGrid.SelectedItem = null;
            _suppress = false;
            ShowDetail(null);
        }

        private static string Dash(string s)
        {
            return string.IsNullOrEmpty(s) ? "—" : s;
        }

        private static Brush VerifyBg(string verify)
        {
            if (verify == "校验一致") return UiBrushes.SuccessBg;
            if (verify == "文件缺失" || verify == "哈希不一致" || verify == "读取失败") return UiBrushes.DangerBg;
            return UiBrushes.NeutralBg;
        }

        private void ShowDetail(ExportRow row)
        {
            if (row == null)
            {
                DetailOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            DetailOverlay.Visibility = Visibility.Visible;
            MorePanel.Visibility = Visibility.Collapsed;
            MoreToggleHint.Text = "点击展开";
            MoreChevron.RenderTransform = new RotateTransform(-90);
            DetailHint.Text = string.Empty;
            DTitle.Text = row.FileName;
            DStatusBadge.Background = VerifyBg(row.VerifyText);
            DStatusText.Text = row.VerifyText;
            DStatusText.Foreground = row.VerifyFg;
            DSub.Text = Dash(row.TimeText) + " · " + Dash(row.ExporterText);
            DArchive.Text = Dash(row.ArchiveNo);
            DTime.Text = Dash(row.TimeText);
            DExporter.Text = Dash(row.ExporterText);
            DSize.Text = Dash(row.SizeText);
            DPath.Text = Dash(row.RelativePath);
            DPdfSha.Text = Dash(row.PdfSha256);
            DContentSha.Text = Dash(row.ContentSha256);
            DFlags.Visibility = string.IsNullOrEmpty(row.FlagsText) ? Visibility.Collapsed : Visibility.Visible;
            DFlags.Text = "审计标记：" + row.FlagsText;
            DVersion.Text = Dash(row.VersionText);
            DSignature.Text = row.SignatureText == "已签署" ? "已签署（" + Dash(row.SignerText) + "，现场手写确认）" : "未签署（报告明确标注“未签署”）";
            CopyShaBtn.IsEnabled = !string.IsNullOrEmpty(row.PdfSha256);
        }

        private void SetHint(string text, bool error, bool success = false)
        {
            DetailHint.Text = text;
            DetailHint.Foreground = error ? UiBrushes.DangerFg : (success ? UiBrushes.SuccessFg : UiBrushes.Muted);
        }

        private void ExportPdf_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            string archive = (ArchiveBox.Text ?? string.Empty).Trim();
            if (archive.Length == 0)
            {
                if (!DialogService.Confirm(Owner, "生成任务 PDF", "尚未填写归档编号。\n\n不填归档编号也可以导出，报告中的“归档编号”将为空。仍要导出吗？", "仍要导出", "取消")) return;
            }
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                Mouse.OverrideCursor = null;
                // §6 真实数据预览 → 浏览报告 → 末页手写签名 → 确认生成 → 最终 PDF 与 .fclogx
                var w = new ReportPreviewWindow(_ctx.Svc, _ctx.Task.TaskId, _ctx.User, _ctx.SessionId, archive) { Owner = Owner };
                if (w.ShowDialog() != true || w.ResultExport == null) return;
                var export = w.ResultExport;
                Mouse.OverrideCursor = null;
                _pendingSelectName = export.FileName;
                _ctx.NotifyChanged();
                string msg = "报告已生成并校验通过：R" + export.ReportVersion + "（" + (string.IsNullOrEmpty(export.SignatureId) ? "未签署" : "已签署") + "）· " +
                             export.FileName + "（" + RowFactory.Size(export.FileSize) + "）";
                if (!string.IsNullOrEmpty(w.ResultArchivePath)) msg += " · 归档 Archives\\" + Path.GetFileName(w.ResultArchivePath);
                SetHint(msg + " · 保存位置：" + _ctx.Svc.Paths.ReportsDir, false, true);
                Toast("报告已生成：R" + export.ReportVersion + " · " + export.FileName);
            }
            catch (Exception ex)
            {
                LogService.Error("导出 PDF 失败", ex);
                SetHint("导出 PDF 失败：" + ex.Message, true);
                DialogService.Error(Owner, "生成任务 PDF", "导出 PDF 失败：" + ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void OpenPdf_Click(object sender, RoutedEventArgs e)
        {
            var row = ExportGrid.SelectedItem as ExportRow;
            if (row == null) return;
            if (string.IsNullOrEmpty(row.AbsolutePath) || !File.Exists(row.AbsolutePath))
            {
                DialogService.Warn(Owner, "打开 PDF", "报告文件缺失：\n" + row.RelativePath + "\n\n导出记录仍保留，可点击「重新校验」刷新状态。");
                Reload();
                SetHint("报告文件缺失：" + row.RelativePath + "（导出记录仍保留；可检查 Reports/ 目录或备份）。", true);
                return;
            }
            try
            {
                ShellHelper.OpenFile(row.AbsolutePath);
                SetHint("已用系统默认 PDF 程序打开：" + row.FileName, false);
            }
            catch (Exception ex)
            {
                SetHint("无法打开 PDF：" + ex.Message, true);
            }
        }

        private void OpenDir_Click(object sender, RoutedEventArgs e)
        {
            var row = ExportGrid.SelectedItem as ExportRow;
            if (row == null) return;
            try
            {
                if (!string.IsNullOrEmpty(row.AbsolutePath) && File.Exists(row.AbsolutePath))
                {
                    ShellHelper.RevealFile(row.AbsolutePath);
                    SetHint("已在资源管理器中定位报告文件。", false);
                }
                else
                {
                    ShellHelper.OpenFolder(_ctx.Svc.Paths.ReportsDir);
                    SetHint("报告文件缺失，已打开 Reports/ 目录。", false);
                }
            }
            catch (Exception ex)
            {
                SetHint("无法打开目录：" + ex.Message, true);
            }
        }

        private void CopySha_Click(object sender, RoutedEventArgs e)
        {
            var row = ExportGrid.SelectedItem as ExportRow;
            if (row == null) return;
            try
            {
                Clipboard.SetText(row.PdfSha256 ?? string.Empty);
                SetHint("已复制 PDF SHA-256 到剪贴板。", false);
            }
            catch (Exception ex)
            {
                SetHint("复制失败（剪贴板可能被其他程序占用，请重试）：" + ex.Message, true);
            }
        }

        private void Reverify_Click(object sender, RoutedEventArgs e)
        {
            Reload();
            SetHint("已重新计算历史导出 PDF 的 SHA-256 并与记录比对。", false);
        }
    }
}
