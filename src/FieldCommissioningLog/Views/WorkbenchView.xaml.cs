using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 工作台外壳：顶部应用栏（产品标识 + 用户头像菜单）+ 左侧导航/任务列表（新建任务、导入菜单）+ 右侧工作区（任务摘要 + 二级导航页签 / 设置页）。
    /// </summary>
    public partial class WorkbenchView : UserControl
    {
        private readonly WorkContext _ctx = new WorkContext();
        private readonly List<ITaskTab> _tabs = new List<ITaskTab>();
        private AppServices _svc;
        private string _selectedTaskId;
        private bool _suppressTaskSelection;
        private bool _showSettings;
        private DispatcherTimer _sessionTimer;
        private StatsCenterWindow _statsWindow;

        public event Action LockRequested;
        public event Action LogoutRequested;
        public event Action SwitchUserRequested;
        public event Action RestoreCompleted;

        public WorkbenchView()
        {
            InitializeComponent();
            _ctx.Workbench = this;
            TabChecklist.Initialize(_ctx);
            TabHistory.Initialize(_ctx);
            TabUpdates.Initialize(_ctx);
            TabIssues.Initialize(_ctx);
            TabAttachments.Initialize(_ctx);
            TabSummary.Initialize(_ctx);
            TabSummary.CategoryRequested += OnSummaryCategoryRequested;
            TabSummary.ItemRequested += OnSummaryItemRequested;
            TabSummary.StatusRequested += OnSummaryStatusRequested;
            TabReports.Initialize(_ctx);
            TabReports.ArchiveImported += res =>
            {
                RefreshTasks(res.TaskId);
                Toast("已从归档导入新任务副本：" + res.TaskNo + "（" + res.ItemCount + " 条检查项）");
            };
            TabExports.Initialize(_ctx);
            _tabs.Add(TabChecklist);
            _tabs.Add(TabHistory);
            _tabs.Add(TabUpdates);
            _tabs.Add(TabIssues);
            _tabs.Add(TabAttachments);
            _tabs.Add(TabSummary);
            _tabs.Add(TabReports);
            _tabs.Add(TabExports);
            PageSettings.Initialize(_ctx);
            PageSettings.RestoreCompleted += delegate
            {
                if (RestoreCompleted != null) RestoreCompleted();
            };
        }

        /// <summary>执行汇总页点击某检测大类：切到「现场记录 · 检查清单」并按该大类筛选（空字符串 = 未分类）。</summary>
        private void OnSummaryCategoryRequested(string category)
        {
            Tabs.SelectedItem = RecordTabItem;
            RecordTabs.SelectedItem = ChecklistTabItem;
            TabChecklist.FocusCategory(string.IsNullOrEmpty(category) ? "__NONE__" : category);
        }

        /// <summary>执行汇总页点击统计大数字（完成/未完成/异常/全部）：切到「现场记录 · 检查清单」并按该状态筛选。</summary>
        private void OnSummaryStatusRequested(string statusTag)
        {
            Tabs.SelectedItem = RecordTabItem;
            RecordTabs.SelectedItem = ChecklistTabItem;
            TabChecklist.FocusStatus(statusTag);
        }

        /// <summary>执行汇总页点击某条待处理项目（异常 / 未完成）：切到「现场记录 · 检查清单」并打开该条目详情。</summary>
        private void OnSummaryItemRequested(string taskItemId)
        {
            Tabs.SelectedItem = RecordTabItem;
            RecordTabs.SelectedItem = ChecklistTabItem;
            TabChecklist.FocusItem(taskItemId);
        }

        private Window Owner { get { return Window.GetWindow(this); } }

        private void Toast(string message, bool error = false)
        {
            var mw = Window.GetWindow(this) as MainWindow;
            if (mw != null) mw.ShowToast(message, error);
        }

        /// <summary>登录成功后绑定当前会话（同一会话内重复调用不会丢失当前任务选择）。</summary>
        public void Bind(AppServices svc)
        {
            _svc = svc;
            _ctx.Svc = svc;
            var session = svc.Session;
            var user = session.CurrentUser;
            bool newSession = _ctx.User == null || !ReferenceEquals(_ctx.User, user) || _ctx.SessionId != session.SessionId;
            _ctx.User = user;
            _ctx.SessionId = session.SessionId;
            if (newSession)
            {
                _ctx.Task = null;
                _selectedTaskId = null;
            }
            string name = user.Name ?? string.Empty;
            string initial = name.Length > 0 ? name.Substring(0, 1) : "?";
            UserInitialText.Text = initial;
            UserNameText.Text = name;
            MenuUserName.Text = name + "（" + user.EmployeeNo + "）";
            MenuUserMeta.Text = "工号 " + user.EmployeeNo + (string.IsNullOrEmpty(user.DepartmentPosition) ? string.Empty : " · " + user.DepartmentPosition);
            UserMenuPopup.IsOpen = false;
            ImportMenuPopup.IsOpen = false;
            ShowSettings(false);
            StartSessionClock();
            RefreshTasks(null);
        }

        /// <summary>启动顶部会话状态倒计时（每秒刷新空闲锁定与会话剩余时间）。</summary>
        private void StartSessionClock()
        {
            if (_sessionTimer == null)
            {
                _sessionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _sessionTimer.Tick += delegate { UpdateSessionStatus(); };
            }
            UpdateSessionStatus();
            if (!_sessionTimer.IsEnabled) _sessionTimer.Start();
        }

        private void StopSessionClock()
        {
            if (_sessionTimer != null) _sessionTimer.Stop();
            SessionChip.Visibility = Visibility.Collapsed;
        }

        internal static string FormatRemain(int seconds)
        {
            if (seconds < 0) return "—";
            int h = seconds / 3600;
            int m = (seconds % 3600) / 60;
            int s = seconds % 60;
            return h > 0 ? h.ToString("00") + ":" + m.ToString("00") + ":" + s.ToString("00")
                         : m.ToString("00") + ":" + s.ToString("00");
        }

        /// <summary>刷新顶部栏「已登录 · 空闲锁定 mm:ss · 会话剩余 mm:ss」，进入最后 1 分钟标红提醒。</summary>
        private void UpdateSessionStatus()
        {
            var session = _svc == null ? null : _svc.Session;
            if (session == null || !session.IsLoggedIn)
            {
                SessionChip.Visibility = Visibility.Collapsed;
                return;
            }
            uint idleMs = 0;
            try { idleMs = IdleMonitor.GetIdleMilliseconds(); } catch { }
            int idle = session.GetIdleRemainingSeconds(idleMs);
            int max = session.GetMaxSessionRemainingSeconds();
            var parts = new List<string>();
            if (idle >= 0) parts.Add("空闲锁定 " + FormatRemain(idle));
            if (max >= 0) parts.Add("会话剩余 " + FormatRemain(max));
            SessionStatusText.Text = parts.Count > 0
                ? "已登录 · " + string.Join(" · ", parts)
                : "已登录 · 未启用自动锁定";
            bool low = (idle >= 0 && idle <= 60) || (max >= 0 && max <= 60);
            SessionDot.Fill = low ? UiBrushes.DangerFg : UiBrushes.SuccessFg;
            SessionStatusText.Foreground = low ? UiBrushes.DangerFg : UiBrushes.Muted;
            SessionChip.ToolTip = "当前登录：" + session.CurrentUser.DisplayName
                + "\n登录时间：" + TimeText.ToLocalDisplay(session.LoginAtUtc)
                + "\n空闲 " + session.IdleTimeoutMinutes + " 分钟自动锁定；最长会话 " + session.MaxSessionMinutes + " 分钟";
        }

        /// <summary>清空工作台状态（恢复备份 / 强制退出后调用）。</summary>
        public void Unbind()
        {
            FlushDrafts();
            StopSessionClock();
            if (_statsWindow != null)
            {
                try { _statsWindow.Close(); } catch { }
                _statsWindow = null;
            }
            _ctx.Task = null;
            _selectedTaskId = null;
            _suppressTaskSelection = true;
            TaskList.ItemsSource = null;
            _suppressTaskSelection = false;
            TaskListLabel.Text = "任务列表";
            TaskListEmpty.Visibility = Visibility.Visible;
            ShowSettings(false);
            ApplyTaskState();
            foreach (var tab in _tabs) tab.Reload();
        }

        /// <summary>把检查清单编辑区未提交的更改保存为当前用户草稿（锁定/切换/关闭前调用）。</summary>
        public void FlushDrafts()
        {
            try { TabChecklist.FlushDrafts(); }
            catch (Exception ex) { LogService.Error("保存草稿失败", ex); }
        }

        private void ShowSettings(bool settings)
        {
            _showSettings = settings;
            NavTasksBtn.IsChecked = !settings;
            NavSettingsBtn.IsChecked = settings;
            TaskWorkspace.Visibility = settings ? Visibility.Collapsed : Visibility.Visible;
            PageSettings.Visibility = settings ? Visibility.Visible : Visibility.Collapsed;
            if (settings && _svc != null) PageSettings.Reload();
        }

        private void NavTasks_Click(object sender, RoutedEventArgs e)
        {
            ShowSettings(false);
        }

        private void NavSettings_Click(object sender, RoutedEventArgs e)
        {
            ShowSettings(true);
        }

        /// <summary>重新加载任务列表并选中指定任务（默认保持当前选择）；随后刷新全部页签。</summary>
        public void RefreshTasks(string selectTaskId)
        {
            if (_svc == null) return;
            var tasks = _svc.Tasks.ListTasks();
            var users = _svc.Tasks.UserMap();
            var rows = new List<TaskRow>();
            foreach (var t in tasks)
            {
                int active = _svc.Tasks.ListItems(t.TaskId).Count(i => i.IsActive);
                rows.Add(RowFactory.TaskRow(t, users, active));
            }
            string wantId = selectTaskId ?? _selectedTaskId;
            _suppressTaskSelection = true;
            TaskList.ItemsSource = rows;
            var sel = rows.FirstOrDefault(r => r.TaskId == wantId) ?? rows.FirstOrDefault();
            TaskList.SelectedItem = sel;
            _suppressTaskSelection = false;
            TaskListLabel.Text = rows.Count > 0 ? "任务列表（" + rows.Count + "）" : "任务列表";
            TaskListEmpty.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (sel != null)
            {
                _selectedTaskId = sel.TaskId;
                _ctx.Task = _svc.Tasks.GetTask(sel.TaskId);
            }
            else
            {
                _selectedTaskId = null;
                _ctx.Task = null;
            }
            ApplyTaskState();
            ReloadTask();
            PageSettings.Reload();
        }

        private void TaskList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppressTaskSelection || _svc == null) return;
            var row = TaskList.SelectedItem as TaskRow;
            string newId = row == null ? null : row.TaskId;
            if (newId == _selectedTaskId) return;
            TabChecklist.FlushDrafts();
            _selectedTaskId = newId;
            _ctx.Task = row == null ? null : _svc.Tasks.GetTask(row.TaskId);
            if (_showSettings) ShowSettings(false);
            ApplyTaskState();
            ReloadTask();
        }

        private void ApplyTaskState()
        {
            var task = _ctx.Task;
            bool has = task != null;
            NoTaskPanel.Visibility = has ? Visibility.Collapsed : Visibility.Visible;
            TaskHost.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            ImportMenuBtn.IsEnabled = has;
            ImportMenuPopup.IsOpen = false;
            if (!has)
            {
                TaskTitleText.Text = string.Empty;
                TaskMetaText.Text = string.Empty;
                return;
            }
            TaskTitleText.Text = task.TaskName;
            TaskTitleText.ToolTip = task.TaskName;
            var meta = new List<string>();
            meta.Add(task.TaskNo);
            if (!string.IsNullOrEmpty(task.ProjectName)) meta.Add("项目 " + task.ProjectName);
            if (!string.IsNullOrEmpty(task.Equipment)) meta.Add(task.Equipment);
            if (!string.IsNullOrEmpty(task.ProductModelText)) meta.Add("产品型号 " + task.ProductModelText);
            if (!string.IsNullOrEmpty(task.ListVersion)) meta.Add("清单版本 " + task.ListVersion);
            bool archived = task.IsArchived || !string.IsNullOrEmpty(task.ArchiveNo);
            if (archived && !string.IsNullOrEmpty(task.ArchiveNo)) meta.Add("归档编号 " + task.ArchiveNo);
            TaskMetaText.Text = string.Join(" · ", meta);
            TaskMetaText.ToolTip = TaskMetaText.Text + (string.IsNullOrEmpty(task.Remark) ? "" : "\n备注：" + task.Remark);
            TaskStatusBadge.Background = archived ? UiBrushes.NeutralBg : UiBrushes.DraftBg;
            TaskStatusText.Text = archived ? "已归档" : "执行中";
            TaskStatusText.Foreground = archived ? UiBrushes.NeutralFg : UiBrushes.Accent;
        }

        /// <summary>刷新当前任务对象的头部信息并让全部页签重新加载（保持选择与草稿）。</summary>
        public void ReloadTask()
        {
            if (_svc == null) return;
            if (_ctx.Task != null)
            {
                var fresh = _svc.Tasks.GetTask(_ctx.Task.TaskId);
                if (fresh != null) _ctx.Task = fresh;
                ApplyTaskState();
            }
            foreach (var tab in _tabs) tab.Reload();
        }

        // ============ 用户菜单 ============

        private void UserMenu_Click(object sender, RoutedEventArgs e)
        {
            ImportMenuPopup.IsOpen = false;
            UserMenuPopup.HorizontalOffset = UserMenuBtn.ActualWidth - 248;
            UserMenuPopup.IsOpen = true;
        }

        private void MenuSettings_Click(object sender, RoutedEventArgs e)
        {
            UserMenuPopup.IsOpen = false;
            ShowSettings(true);
        }

        private void MenuLock_Click(object sender, RoutedEventArgs e)
        {
            UserMenuPopup.IsOpen = false;
            if (LockRequested != null) LockRequested();
        }

        private void MenuSwitchUser_Click(object sender, RoutedEventArgs e)
        {
            UserMenuPopup.IsOpen = false;
            if (SwitchUserRequested != null) SwitchUserRequested();
        }

        private void MenuLogout_Click(object sender, RoutedEventArgs e)
        {
            UserMenuPopup.IsOpen = false;
            if (LogoutRequested != null) LogoutRequested();
        }

        // ============ 左侧任务与导入 ============

        private void ImportMenu_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx.Task == null) return;
            ImportMenuPopup.IsOpen = !ImportMenuPopup.IsOpen;
        }

        private void NewTask_Click(object sender, RoutedEventArgs e)
        {
            if (_svc == null) return;
            ImportMenuPopup.IsOpen = false;
            string file = PickExcelFile("选择用于新建任务的 Excel 清单");
            if (file == null) return;
            OpenImportWindow(file, null, ImportModes.NewTask);
        }

        private void AppendImport_Click(object sender, RoutedEventArgs e)
        {
            ImportMenuPopup.IsOpen = false;
            if (_svc == null || _ctx.Task == null) return;
            if (!ConfirmIfArchived(_ctx.Task, "新增导入")) return;
            string file = PickExcelFile("选择要新增导入的 Excel 清单");
            if (file == null) return;
            OpenImportWindow(file, _ctx.Task, ImportModes.AppendImport);
        }

        // 只增不删：不再提供会撤销旧条目的「替换清单」入口，导入一律以新批次追加。
        private string PickExcelFile(string title)
        {
            var dlg = new OpenFileDialog
            {
                Title = title,
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            return dlg.ShowDialog(Owner) == true ? dlg.FileName : null;
        }

        private bool ConfirmIfArchived(CommissioningTask task, string action)
        {
            bool archived = task.IsArchived || !string.IsNullOrEmpty(task.ArchiveNo);
            if (!archived) return true;
            return DialogService.ConfirmDanger(Owner, "已归档任务",
                "当前任务已归档（归档编号 " + (string.IsNullOrEmpty(task.ArchiveNo) ? "—" : task.ArchiveNo) + "）。\n\n继续「" + action + "」会在已归档任务上追加/变更数据（事件与审计会记录操作人与时间）。确定继续吗？", "继续", "取消");
        }

        private void OpenStatistics_Click(object sender, RoutedEventArgs e)
        {
            if (_svc == null) return;
            if (_statsWindow != null)
            {
                if (_statsWindow.WindowState == WindowState.Minimized)
                    _statsWindow.WindowState = WindowState.Normal;
                _statsWindow.Activate();
                return;
            }
            _statsWindow = new StatsCenterWindow(_svc) { Owner = Owner };
            _statsWindow.ArchiveImported += res =>
            {
                RefreshTasks(res.TaskId);
                Toast("已从归档导入新任务副本：" + res.TaskNo + "（" + res.ItemCount + " 条检查项）");
            };
            _statsWindow.Closed += delegate { _statsWindow = null; };
            _statsWindow.Show();
        }

        private void OpenArchive_Click(object sender, RoutedEventArgs e)
        {
            if (_svc == null) return;
            var w = new ArchiveLibraryWindow(_svc) { Owner = Owner };
            w.ShowDialog();
            if (w.ImportedResult != null)
            {
                var imp = w.ImportedResult;
                RefreshTasks(imp.TaskId);
                Toast("已从归档导入新任务副本：" + imp.TaskNo + "（" + imp.ItemCount + " 条检查项）");
            }
        }

        private void OpenImportWindow(string filePath, CommissioningTask targetTask, string mode)
        {
            try
            {
                var w = new ExcelImportWindow(_svc, _ctx.User, _ctx.SessionId, filePath, targetTask, mode) { Owner = Owner };
                if (w.ShowDialog() != true) return;
                var res = w.Result;
                if (res == null) return;
                ShowSettings(false);
                RefreshTasks(res.TaskId);
                Toast("导入完成（" + ImportModes.Display(res.Mode) + "）：" + res.Summary);
            }
            catch (Exception ex)
            {
                LogService.Error("打开导入窗口失败", ex);
                DialogService.Error(Owner, "Excel 导入", "导入失败：" + ex.Message);
            }
        }
    }
}
