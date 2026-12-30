using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;

namespace FieldCommissioningLog.Views
{
    /// <summary>软件更新履历页签：版本/型号/结果列表 + 右侧详情（路径、文件、SHA-256、打开目录/复制路径）。</summary>
    public partial class UpdatesTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;
        private List<UpdateRow> _rows = new List<UpdateRow>();
        private bool _suppress;
        private string _pendingSelectId;

        public UpdatesTab()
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
            string selId = UpdateGrid.SelectedItem is UpdateRow ? ((UpdateRow)UpdateGrid.SelectedItem).UpdateId : _pendingSelectId;
            _pendingSelectId = null;
            if (_ctx == null || _ctx.Task == null)
            {
                _rows = new List<UpdateRow>();
                UpdateGrid.ItemsSource = null;
                CountText.Text = string.Empty;
                EmptyHint.Visibility = Visibility.Collapsed;
                ShowDetail(null);
                return;
            }
            var svc = _ctx.Svc;
            var users = svc.Tasks.UserMap();
            var updates = svc.Tasks.ListUpdates(_ctx.Task.TaskId);
            _rows = updates.Select(u => RowFactory.UpdateRow(u, users)).ToList();
            _suppress = true;
            UpdateGrid.ItemsSource = _rows;
            UpdateGrid.SelectedItem = _rows.FirstOrDefault(r => r.UpdateId == selId);
            _suppress = false;
            CountText.Text = "共 " + _rows.Count + " 条";
            EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowDetail(UpdateGrid.SelectedItem as UpdateRow);
        }

        private void UpdateGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            ShowDetail(UpdateGrid.SelectedItem as UpdateRow);
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            _suppress = true;
            UpdateGrid.SelectedItem = null;
            _suppress = false;
            ShowDetail(null);
        }

        private static string Dash(string s)
        {
            return string.IsNullOrEmpty(s) ? "—" : s;
        }

        private void ShowDetail(UpdateRow row)
        {
            if (row == null)
            {
                DetailPanel.Visibility = Visibility.Collapsed;
                return;
            }
            DetailPanel.Visibility = Visibility.Visible;
            DetailHint.Text = string.Empty;
            DTitle.Text = row.SoftwareName;
            DSub.Text = "记录时间 " + Dash(row.TimeText) + " · 操作人 " + Dash(row.OperatorText);
            DVersion.Text = Dash(row.VersionText);
            DModel.Text = Dash(row.ModelText);
            DResult.Text = Dash(row.ResultText);
            DContent.Text = Dash(row.Content);
            DInstall.Text = Dash(row.InstallPath);
            DBackup.Text = Dash(row.BackupPath);
            DFile.Text = Dash(row.FileText);
            DSha.Text = Dash(row.Sha256);
            DRemark.Text = Dash(row.Remark);
            DFlags.Visibility = string.IsNullOrEmpty(row.FlagsText) ? Visibility.Collapsed : Visibility.Visible;
            DFlags.Text = "审计标记：" + row.FlagsText;
            OpenDirBtn.IsEnabled = !string.IsNullOrEmpty(row.SourceFilePath);
            CopyPathBtn.IsEnabled = !string.IsNullOrEmpty(row.SourceFilePath) || !string.IsNullOrEmpty(row.InstallPath);
            CopyShaBtn.IsEnabled = !string.IsNullOrEmpty(row.Sha256);
        }

        private void SetHint(string text, bool error)
        {
            DetailHint.Text = text;
            DetailHint.Foreground = error ? UiBrushes.DangerFg : UiBrushes.Muted;
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var w = new SoftwareUpdateWindow { Owner = Owner };
            if (w.ShowDialog() != true) return;
            try
            {
                var rec = _ctx.Svc.Updates.Add(_ctx.User, _ctx.SessionId, _ctx.Task.TaskId, w.Input, w.SourceFilePath);
                _pendingSelectId = rec.UpdateId;
                _ctx.NotifyChanged();
                Toast("已保存软件更新记录：" + rec.SoftwareName);
            }
            catch (Exception ex)
            {
                LogService.Error("保存软件更新记录失败", ex);
                Toast("保存失败：" + ex.Message, true);
            }
        }

        private void OpenDir_Click(object sender, RoutedEventArgs e)
        {
            var row = UpdateGrid.SelectedItem as UpdateRow;
            if (row == null) return;
            string path = row.SourceFilePath;
            if (string.IsNullOrEmpty(path)) { SetHint("该记录未关联更新文件。", true); return; }
            try
            {
                if (File.Exists(path))
                {
                    ShellHelper.RevealFile(path);
                    SetHint("已在资源管理器中定位更新文件：" + Path.GetFileName(path), false);
                }
                else
                {
                    string dir = Path.GetDirectoryName(path);
                    if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    {
                        ShellHelper.OpenFolder(dir);
                        SetHint("原文件已不在该路径，已打开所在目录：" + dir, false);
                    }
                    else
                    {
                        SetHint("更新文件及其目录不存在：" + path, true);
                    }
                }
            }
            catch (Exception ex)
            {
                SetHint("无法打开目录：" + ex.Message, true);
            }
        }

        private void CopyPath_Click(object sender, RoutedEventArgs e)
        {
            var row = UpdateGrid.SelectedItem as UpdateRow;
            if (row == null) return;
            string path = !string.IsNullOrEmpty(row.SourceFilePath) ? row.SourceFilePath : row.InstallPath;
            if (string.IsNullOrEmpty(path)) { SetHint("该记录未填写路径。", true); return; }
            CopyToClipboard(path, "路径");
        }

        private void CopySha_Click(object sender, RoutedEventArgs e)
        {
            var row = UpdateGrid.SelectedItem as UpdateRow;
            if (row == null) return;
            if (string.IsNullOrEmpty(row.Sha256)) { SetHint("该记录未关联文件，没有 SHA-256。", true); return; }
            CopyToClipboard(row.Sha256, " SHA-256");
        }

        private void CopyToClipboard(string text, string what)
        {
            try
            {
                Clipboard.SetText(text ?? string.Empty);
                SetHint("已复制" + what + "到剪贴板。", false);
            }
            catch (Exception ex)
            {
                SetHint("复制失败（剪贴板可能被其他程序占用，请重试）：" + ex.Message, true);
            }
        }
    }
}
