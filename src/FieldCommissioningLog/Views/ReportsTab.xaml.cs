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
            _exports = exports.Select(e => RowFactory.ExportRow(e, svc.Attachments.GetFullPath(e.RelativePath), users)).ToList();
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
                DetailPanel.Visibility = Visibility.Collapsed;
                return;
            }
            DetailPanel.Visibility = Visibility.Visible;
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
                var ans = MessageBox.Show(Owner, "尚未填写归档编号。\n\n不填归档编号也可以导出，报告中的“归档编号”将为空。仍要导出吗？",
                    "生成任务 PDF", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
                if (ans != MessageBoxResult.Yes) return;
            }
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                string pdfPath;
                var export = _ctx.Svc.Reports.Export(_ctx.Task.TaskId, _ctx.User, archive, _ctx.SessionId, out pdfPath);
                Mouse.OverrideCursor = null;
                _pendingSelectName = export.FileName;
                _ctx.NotifyChanged();
                SetHint("导出成功：" + export.FileName + "（" + RowFactory.Size(export.FileSize) + "）已保存到 Reports/ 目录。", false, true);
                Toast("PDF 报告已生成：" + export.FileName);
            }
            catch (Exception ex)
            {
                LogService.Error("导出 PDF 失败", ex);
                SetHint("导出 PDF 失败：" + ex.Message, true);
                MessageBox.Show(Owner, "导出 PDF 失败：" + ex.Message, "生成任务 PDF", MessageBoxButton.OK, MessageBoxImage.Error);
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
                MessageBox.Show(Owner, "报告文件缺失：\n" + row.RelativePath + "\n\n导出记录仍保留，可点击「重新校验」刷新状态。", "打开 PDF", MessageBoxButton.OK, MessageBoxImage.Warning);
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
