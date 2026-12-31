using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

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
            var histories = svc.Tasks.ListUpdateHistory(_ctx.Task.TaskId);
            var historyByUpdate = new Dictionary<string, List<FieldCommissioningLog.Models.SoftwareUpdateHistory>>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in histories)
            {
                List<FieldCommissioningLog.Models.SoftwareUpdateHistory> list;
                if (!historyByUpdate.TryGetValue(h.UpdateId, out list)) { list = new List<FieldCommissioningLog.Models.SoftwareUpdateHistory>(); historyByUpdate[h.UpdateId] = list; }
                list.Add(h);
            }
            _rows = updates.Select(u =>
            {
                List<FieldCommissioningLog.Models.SoftwareUpdateHistory> hs;
                historyByUpdate.TryGetValue(u.UpdateId, out hs);
                return RowFactory.UpdateRow(u, users, hs);
            }).ToList();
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
                DetailOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            DetailOverlay.Visibility = Visibility.Visible;
            MorePanel.Visibility = Visibility.Collapsed;
            MoreToggleHint.Text = "点击展开";
            MoreChevron.RenderTransform = new RotateTransform(-90);
            DetailHint.Text = string.Empty;
            DTitle.Text = row.SoftwareName;
            DSub.Text = "记录时间 " + Dash(row.TimeText) + " · 操作人 " + Dash(row.OperatorText);
            DOperation.Text = Dash(row.OperationText);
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
            bool hasHistory = row.ChangeCount > 0 && !string.IsNullOrEmpty(row.HistoryText);
            DHistoryTitle.Visibility = hasHistory ? Visibility.Visible : Visibility.Collapsed;
            DHistory.Visibility = hasHistory ? Visibility.Visible : Visibility.Collapsed;
            DHistory.Text = hasHistory ? row.HistoryText : string.Empty;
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

        /// <summary>上下文上传更新文件/日志：自动关联当前软件更新记录（UpdateId）。</summary>
        private void AddUpdateFile_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var row = UpdateGrid.SelectedItem as UpdateRow;
            if (row == null) return;
            var dlg = new OpenFileDialog
            {
                Title = "选择更新文件/日志（JPG / PNG / TXT / LOG / CSV）",
                Filter = "允许的附件 (*.jpg;*.jpeg;*.png;*.txt;*.log;*.csv)|*.jpg;*.jpeg;*.png;*.txt;*.log;*.csv|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(Owner) != true) return;
            string note = PromptWindow.Show(Owner, "添加更新文件", "用途/说明（可选，例如安装日志、版本截图）：", "软件更新文件", false, false);
            if (note == null) return;
            try
            {
                var att = _ctx.Svc.Attachments.AddAttachment(_ctx.User, _ctx.SessionId, _ctx.Task.TaskId, dlg.FileName, null, row.UpdateId, null,
                    string.IsNullOrWhiteSpace(note) ? "软件更新文件：" + row.SoftwareName : note.Trim());
                _ctx.NotifyChanged();
                Toast("已添加更新文件：" + att.FileName + "（关联 " + row.SoftwareName + "）");
            }
            catch (Exception ex)
            {
                LogService.Error("添加上下文更新文件失败", ex);
                Toast("添加失败：" + ex.Message, true);
            }
        }

        private void EditUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var row = UpdateGrid.SelectedItem as UpdateRow;
            if (row == null) return;
            var rec = _ctx.Svc.Tasks.ListUpdates(_ctx.Task.TaskId).FirstOrDefault(x => x.UpdateId == row.UpdateId);
            if (rec == null) { SetHint("该更新记录已不存在。", true); return; }
            var w = new SoftwareUpdateWindow(rec) { Owner = Owner };
            if (w.ShowDialog() != true) return;
            try
            {
                bool changed = _ctx.Svc.Updates.Update(_ctx.User, _ctx.SessionId, rec.UpdateId, w.Input, w.Reason, w.Supplement);
                if (!changed) { Toast("未修改任何字段，也未填写补充说明", false); return; }
                _pendingSelectId = rec.UpdateId;
                _ctx.NotifyChanged();
                Toast("已保存修改/补充历史（原记录操作人与时间保留；本机所有账号可见）");
            }
            catch (Exception ex)
            {
                LogService.Error("保存软件更新履历修改失败", ex);
                Toast("保存失败：" + ex.Message, true);
            }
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
