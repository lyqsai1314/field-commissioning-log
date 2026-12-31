using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;

namespace FieldCommissioningLog.Views
{
    /// <summary>设置页：自动锁定/会话策略、数据目录、备份与恢复、关于。低频系统操作集中在此。</summary>
    public partial class SettingsPage : UserControl
    {
        private sealed class BackupRow
        {
            public string FilePath { get; set; }
            public string FileName { get; set; }
            public string SizeText { get; set; }
            public string TimeText { get; set; }
            public string KindText { get; set; }
            public string AttachmentCountText { get; set; }
            public string ArchiveCountText { get; set; }
            public bool IsFullBackup { get; set; }
        }

        private WorkContext _ctx;
        private string _lastBackupPath;

        /// <summary>已从备份恢复成功（由工作台转发给主窗口，要求重新登录）。</summary>
        public event Action RestoreCompleted;

        public SettingsPage()
        {
            InitializeComponent();
        }

        public void Initialize(WorkContext ctx)
        {
            _ctx = ctx;
        }

        private AppServices Svc { get { return _ctx == null ? null : _ctx.Svc; } }

        private void Toast(string message, bool error = false)
        {
            var mw = Window.GetWindow(this) as MainWindow;
            if (mw != null) mw.ShowToast(message, error);
        }

        public void Reload()
        {
            if (Svc == null) return;
            var svc = Svc;
            DataDirText.Text = svc.Paths.DataDir;
            DataDirText.ToolTip = svc.Paths.DataDir;
            ConfigPathText.Text = SettingsService.ConfigPath;
            ConfigPathText.ToolTip = SettingsService.ConfigPath;
            BackupDirText.Text = "备份目录：" + svc.Paths.BackupsDir;
            BackupDirText.ToolTip = svc.Paths.BackupsDir;
            if (!IdleBox.IsKeyboardFocused) IdleBox.Text = svc.Session.IdleTimeoutMinutes.ToString();
            if (!MaxBox.IsKeyboardFocused) MaxBox.Text = svc.Session.MaxSessionMinutes.ToString();
            LoadBackups(BackupGrid.SelectedItem is BackupRow ? ((BackupRow)BackupGrid.SelectedItem).FilePath : null);
            UpdateRestoreBtn();
        }

        private void LoadBackups(string selectPath)
        {
            if (Svc == null) return;
            try
            {
                var rows = Svc.Backup.ListBackups().Select(b => new BackupRow
                {
                    FilePath = b.FilePath,
                    FileName = b.FileName,
                    SizeText = RowFactory.Size(b.FileSize),
                    TimeText = b.ModifiedLocal.ToString("yyyy-MM-dd HH:mm:ss"),
                    KindText = b.KindText,
                    IsFullBackup = b.IsFullBackup,
                    AttachmentCountText = b.IsFullBackup ? (b.AttachmentCount.HasValue ? b.AttachmentCount.Value.ToString() : "—") : "—（不含附件）",
                    ArchiveCountText = b.IsFullBackup ? (b.ArchiveCount.HasValue ? b.ArchiveCount.Value.ToString() : "—") : "—"
                }).ToList();
                BackupGrid.ItemsSource = rows;
                BackupGrid.SelectedItem = rows.FirstOrDefault(r => r.FilePath == selectPath) ?? rows.FirstOrDefault();

                // 最近一次完整备份（数据库 + 附件 + 正式归档）概览：时间与文件覆盖数量
                var latestFull = rows.FirstOrDefault(r => r.IsFullBackup);
                if (latestFull == null)
                {
                    BackupSummaryText.Text = "尚无完整备份（数据库 + 附件 + 正式归档）：请点击“立即完整备份”";
                    BackupSummaryText.Foreground = UiBrushes.WarningFg;
                }
                else
                {
                    BackupSummaryText.Text = "最近完整备份：" + latestFull.TimeText + " · " + latestFull.AttachmentCountText + " 个附件 · " + latestFull.ArchiveCountText + " 份正式归档 · " + latestFull.SizeText;
                    BackupSummaryText.Foreground = UiBrushes.SuccessFg;
                }
            }
            catch (Exception ex)
            {
                LogService.Error("读取备份列表失败", ex);
                Toast("读取备份列表失败：" + ex.Message, true);
            }
        }

        private void UpdateRestoreBtn()
        {
            RestoreBtn.IsEnabled = BackupGrid.SelectedItem is BackupRow;
        }

        private void BackupGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateRestoreBtn();
        }

        private void SavePolicy_Click(object sender, RoutedEventArgs e)
        {
            if (Svc == null) return;
            int idle, max;
            if (!int.TryParse((IdleBox.Text ?? string.Empty).Trim(), out idle)
                || idle < SettingsService.MinIdleMinutes || idle > SettingsService.MaxIdleMinutes)
            {
                Toast("空闲自动锁屏时长需为 " + SettingsService.MinIdleMinutes + "–" + SettingsService.MaxIdleMinutes + " 分钟", true);
                IdleBox.Focus();
                return;
            }
            if (!int.TryParse((MaxBox.Text ?? string.Empty).Trim(), out max)
                || max < SettingsService.MinSessionMinutes || max > SettingsService.MaxSessionMinutes)
            {
                Toast("最长会话时长需为 " + SettingsService.MinSessionMinutes + "–" + SettingsService.MaxSessionMinutes + " 分钟", true);
                MaxBox.Focus();
                return;
            }
            Svc.Settings.IdleTimeoutMinutes = idle;
            Svc.Settings.MaxSessionMinutes = max;
            Svc.Session.IdleTimeoutMinutes = idle;
            Svc.Session.MaxSessionMinutes = max;
            SettingsService.Save(Svc.Settings);
            Toast("会话策略已保存，立即生效");
        }

        private void OpenDataDir_Click(object sender, RoutedEventArgs e)
        {
            if (Svc == null) return;
            try
            {
                ShellHelper.OpenFolder(Svc.Paths.DataDir);
            }
            catch (Exception ex)
            {
                Toast("无法打开数据目录：" + ex.Message, true);
            }
        }

        private void OpenBackupDir_Click(object sender, RoutedEventArgs e)
        {
            if (Svc == null) return;
            try
            {
                ShellHelper.OpenFolder(Svc.Paths.BackupsDir);
            }
            catch (Exception ex)
            {
                Toast("无法打开备份目录：" + ex.Message, true);
            }
        }

        private void ShowBackupResult(bool success, string title, string detail, string path)
        {
            _lastBackupPath = path;
            BackupResultBar.Visibility = Visibility.Visible;
            BackupResultBar.Background = success ? (Brush)FindResource("BrushSuccessBg") : (Brush)FindResource("BrushWarningBg");
            BackupResultTitle.Foreground = success ? (Brush)FindResource("BrushSuccess") : (Brush)FindResource("BrushWarning");
            BackupResultTitle.Text = title;
            BackupResultDetail.Text = detail;
            BackupResultPath.Text = path ?? string.Empty;
            BackupResultPath.ToolTip = path;
            OpenBackupFileBtn.IsEnabled = !string.IsNullOrEmpty(path) && File.Exists(path);
        }

        private void BackupNow_Click(object sender, RoutedEventArgs e)
        {
            if (Svc == null) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var res = Svc.Backup.CreateFullBackup("manual", Svc.Session.CurrentUser, Svc.Session.SessionId);
                Mouse.OverrideCursor = null;
                LoadBackups(res.FilePath);
                UpdateRestoreBtn();
                ShowBackupResult(true,
                    "完整备份成功：数据库 + 附件库（" + res.AttachmentCount + " 个附件）+ 正式归档库（" + res.ArchiveCount + " 份归档）已通过完整性校验",
                    "数据库一致性快照 + 完整附件库 + 正式 .fclogx 归档库，逐文件完整性校验通过 · " + RowFactory.Size(res.FileSize),
                    res.FilePath);
                Toast("完整备份完成：" + res.FileName);
            }
            catch (Exception ex)
            {
                LogService.Error("创建完整备份失败", ex);
                DialogService.Error(Window.GetWindow(this), "完整备份", "完整备份失败：" + ex.Message +
                    "\n\n未生成“完整备份成功”的备份包；如提示附件库异常，请先核对附件文件后再备份，或先使用“仅数据库备份”。");
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        /// <summary>旧格式：仅数据库备份（明确标注不含附件）。</summary>
        private void LegacyBackup_Click(object sender, RoutedEventArgs e)
        {
            if (Svc == null) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                string path = Svc.Backup.CreateBackup("manual", Svc.Session.CurrentUser, Svc.Session.SessionId);
                Mouse.OverrideCursor = null;
                LoadBackups(path);
                UpdateRestoreBtn();
                ShowBackupResult(false,
                    "仅数据库备份完成（旧格式 .db，不包含附件）",
                    "该备份只包含数据库，不含 Attachments/ 附件文件；日常请优先使用“立即完整备份”。",
                    path);
                Toast("仅数据库备份完成：" + Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                LogService.Error("创建备份失败", ex);
                DialogService.Error(Window.GetWindow(this), "数据备份", "备份失败：" + ex.Message);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void OpenBackupFile_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastBackupPath) || !File.Exists(_lastBackupPath))
            {
                Toast("备份文件已不存在", true);
                return;
            }
            try
            {
                ShellHelper.RevealFile(_lastBackupPath);
            }
            catch (Exception ex)
            {
                Toast("无法定位备份文件：" + ex.Message, true);
            }
        }

        private void CopyBackupPath_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastBackupPath))
            {
                Toast("没有可复制的备份路径", true);
                return;
            }
            try
            {
                Clipboard.SetText(_lastBackupPath);
                Toast("已复制备份完整路径");
            }
            catch (Exception ex)
            {
                Toast("复制失败（剪贴板可能被其他程序占用，请重试）：" + ex.Message, true);
            }
        }

        private void Restore_Click(object sender, RoutedEventArgs e)
        {
            if (Svc == null) return;
            var row = BackupGrid.SelectedItem as BackupRow;
            if (row == null) return;
            var owner = Window.GetWindow(this);
            string confirmText = row.IsFullBackup
                ? "将用以下完整备份覆盖当前数据库与附件库：\n" + row.FileName + "（修改时间 " + row.TimeText + "，" + row.SizeText + "，" + row.KindText + "）\n\n" +
                  "· 恢复前会完整校验备份包（结构、文件完整性与数据库完整性），并自动对当前数据创建保护性完整备份；\n" +
                  "· 恢复成功后会核对数据库附件记录与附件文件实体；\n" +
                  "· 任一阶段失败都会自动回滚到恢复前的数据库与附件库；\n" +
                  "· 恢复成功后需要重新登录。\n\n确定恢复吗？"
                : "将用以下旧格式备份恢复数据库：\n" + row.FileName + "（修改时间 " + row.TimeText + "，" + row.SizeText + "）\n\n" +
                  "⚠ 该文件为“仅数据库备份”，不包含附件！恢复后数据库中的附件记录可能找不到对应文件（Attachments/ 不会回滚）。\n" +
                  "· 恢复前会校验备份完整性，并自动对当前数据库做保护性备份；\n" +
                  "· 恢复成功后需要重新登录。\n\n确定仅恢复数据库吗？";
            bool sure = DialogService.ConfirmDanger(owner, row.IsFullBackup ? "恢复完整备份" : "恢复旧格式数据库备份",
                confirmText, "确认恢复", "取消");
            if (!sure) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var res = row.IsFullBackup
                    ? Svc.Backup.RestoreFullBackupEx(row.FilePath, Svc.Session.CurrentUser, Svc.Session.SessionId)
                    : Svc.Backup.RestoreBackupEx(row.FilePath, Svc.Session.CurrentUser, Svc.Session.SessionId);
                Mouse.OverrideCursor = null;
                if (res.Success)
                {
                    string okText = row.IsFullBackup
                        ? "恢复成功：已从完整备份恢复数据库、附件库（" + res.RestoredAttachmentCount + " 个附件）与正式归档库（" + res.RestoredArchiveCount + " 份归档）并通过完整性校验。\n\n" +
                          (string.IsNullOrEmpty(res.AttachmentCheckText) ? "" : res.AttachmentCheckText + "\n\n") +
                          (string.IsNullOrEmpty(res.ArchiveCheckText) ? "" : res.ArchiveCheckText + "\n\n") +
                          "恢复前保护性完整备份：" + Path.GetFileName(res.ProtectiveBackupPath)
                        : "恢复成功并通过完整性校验（仅数据库）。\n\n注意：该备份不包含附件，附件库未回滚。\n恢复前保护性备份：" + Path.GetFileName(res.ProtectiveBackupPath);
                    DialogService.Success(owner, "恢复备份", okText + "\n\n点击「确定」后将返回登录界面，请重新登录。");
                    if (RestoreCompleted != null) RestoreCompleted();
                }
                else
                {
                    LogService.Error("恢复备份失败：" + res.ErrorMessage);
                    if (!res.RollbackSucceeded && res.RollbackAttempted)
                    {
                        LogService.Error("回滚失败：" + res.RollbackError);
                    }
                    // 失败反馈包含：回滚结果、保护性备份路径、当前数据状态与手工恢复步骤（统一对话框支持复制内容）
                    DialogService.Error(owner, "恢复备份", res.UserMessage);
                    LoadBackups(row.FilePath);
                }
            }
            catch (Exception ex)
            {
                LogService.Error("恢复备份失败", ex);
                DialogService.Error(owner, "恢复备份", "恢复失败：" + ex.Message + "\n\n当前数据未受影响，请刷新备份列表后重试。");
                LoadBackups(row.FilePath);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }
    }
}
