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
        }

        private WorkContext _ctx;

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
                    KindText = b.FileName.Contains("pre-restore") ? "恢复前保护性备份" : (b.FileName.Contains("pre-migrate") ? "迁移前备份" : "手动 / 常规备份")
                }).ToList();
                BackupGrid.ItemsSource = rows;
                BackupGrid.SelectedItem = rows.FirstOrDefault(r => r.FilePath == selectPath) ?? rows.FirstOrDefault();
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

        private void BackupNow_Click(object sender, RoutedEventArgs e)
        {
            if (Svc == null) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                string path = Svc.Backup.CreateBackup("manual", Svc.Session.CurrentUser, Svc.Session.SessionId);
                Mouse.OverrideCursor = null;
                LoadBackups(path);
                UpdateRestoreBtn();
                Toast("备份完成并通过完整性校验：" + Path.GetFileName(path));
            }
            catch (Exception ex)
            {
                LogService.Error("创建备份失败", ex);
                Toast("备份失败：" + ex.Message, true);
                MessageBox.Show(Window.GetWindow(this), "备份失败：" + ex.Message, "数据备份", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void Restore_Click(object sender, RoutedEventArgs e)
        {
            if (Svc == null) return;
            var row = BackupGrid.SelectedItem as BackupRow;
            if (row == null) return;
            var confirm = MessageBox.Show(Window.GetWindow(this),
                "将用以下备份覆盖当前数据库：\n" + row.FileName + "（修改时间 " + row.TimeText + "，" + row.SizeText + "）\n\n" +
                "· 恢复前会校验备份完整性，并自动对当前数据库做保护性备份；\n" +
                "· 恢复成功后需要重新登录；\n" +
                "· Attachments/、Reports/ 中的文件不会回滚，仅数据库内容恢复。\n\n确定恢复吗？",
                "恢复备份", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                string protective = Svc.Backup.RestoreBackup(row.FilePath, Svc.Session.CurrentUser, Svc.Session.SessionId);
                Mouse.OverrideCursor = null;
                MessageBox.Show(Window.GetWindow(this),
                    "恢复成功并通过完整性校验。\n\n恢复前保护性备份：" + Path.GetFileName(protective) + "\n\n点击「确定」后将返回登录界面，请重新登录。",
                    "恢复备份", MessageBoxButton.OK, MessageBoxImage.Information);
                if (RestoreCompleted != null) RestoreCompleted();
            }
            catch (Exception ex)
            {
                LogService.Error("恢复备份失败", ex);
                MessageBox.Show(Window.GetWindow(this), "恢复失败：" + ex.Message, "恢复备份", MessageBoxButton.OK, MessageBoxImage.Error);
                LoadBackups(row.FilePath);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }
    }
}
