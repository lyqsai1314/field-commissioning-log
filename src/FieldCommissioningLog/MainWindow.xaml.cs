using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.Views;
using Microsoft.Win32;

namespace FieldCommissioningLog
{
    /// <summary>
    /// 主窗口壳：登录/注册（AuthView）↔ 工作台（WorkbenchView）↔ 锁屏层（LockLayer）+ 轻提示 Toast。
    /// 负责会话生命周期、双超时（由 SessionManager 定时器驱动）、休眠/唤醒重新计时与关闭前草稿保存。
    /// </summary>
    public partial class MainWindow : Window
    {
        private AppServices _svc;
        private bool _closing;
        private readonly DispatcherTimer _toastTimer;
        private DispatcherTimer _unlockWaitTimer;
        private int _unlockWaitRemain;

        public MainWindow()
        {
            InitializeComponent();
            _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.2) };
            _toastTimer.Tick += delegate { _toastTimer.Stop(); ToastBorder.Visibility = Visibility.Collapsed; };
        }

        public void Initialize(AppServices svc)
        {
            _svc = svc;
            AuthHost.Initialize(svc);
            AuthHost.LoggedIn += OnLoggedIn;
            WorkHost.LockRequested += OnLockRequested;
            WorkHost.LogoutRequested += OnLogoutRequested;
            WorkHost.SwitchUserRequested += OnSwitchUserRequested;
            WorkHost.RestoreCompleted += OnRestoreCompleted;
            _svc.Session.StateChanged += OnSessionStateChanged;
            _svc.Session.ForcedLogout += OnForcedLogout;
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            ShowAuth(string.Empty, null);
        }

        /// <summary>轻提示：底部居中短暂显示，不阻塞操作。</summary>
        public void ShowToast(string message, bool error = false)
        {
            if (string.IsNullOrEmpty(message)) return;
            try
            {
                ToastText.Text = message;
                ToastBorder.Background = error
                    ? new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DC4C4C"))
                    : new SolidColorBrush((Color)ColorConverter.ConvertFromString("#172B4D"));
                ToastBorder.Visibility = Visibility.Visible;
                _toastTimer.Stop();
                _toastTimer.Start();
            }
            catch { }
        }

        private static void ToastHelper(DependencyObject source, string message, bool error = false)
        {
            var mw = Application.Current != null ? Application.Current.MainWindow as MainWindow : null;
            if (mw != null) mw.ShowToast(message, error);
        }

        // ============ 视图切换 ============

        private void ShowAuth(string employeeNo, string message)
        {
            ToastBorder.Visibility = Visibility.Collapsed;
            LockLayer.Visibility = Visibility.Collapsed;
            WorkHost.Visibility = Visibility.Collapsed;
            AuthHost.Visibility = Visibility.Visible;
            AuthHost.SwitchToLogin(employeeNo, message);
        }

        private void ShowWorkbench()
        {
            if (_svc == null || !_svc.Session.IsLoggedIn) return;
            LockLayer.Visibility = Visibility.Collapsed;
            AuthHost.Visibility = Visibility.Collapsed;
            WorkHost.Visibility = Visibility.Visible;
            try
            {
                WorkHost.Bind(_svc);
            }
            catch (Exception ex)
            {
                LogService.Error("加载工作台失败", ex);
                DialogService.Error(this, "现场调试台账", "加载工作台失败：" + ex.Message);
            }
        }

        private void ShowLock()
        {
            var s = _svc.Session;
            string name = s.CurrentUser.Name ?? string.Empty;
            LockAvatarText.Text = name.Length > 0 ? name.Substring(0, 1) : "?";
            LockUserText.Text = name + "（" + s.CurrentUser.EmployeeNo + "）"
                                + (string.IsNullOrEmpty(s.CurrentUser.DepartmentPosition) ? "" : " ｜ " + s.CurrentUser.DepartmentPosition);
            LockReasonText.Text = s.LockReason ?? "会话已锁定。";
            UnlockMsg.Text = string.Empty;
            UnlockPwdBox.Clear();

            // 锁定期间关闭所有已打开的对话框，防止在锁屏状态下继续操作
            var owned = OwnedWindows.Cast<Window>().Where(w => w != null && w.IsVisible).ToList();
            foreach (var w in owned)
            {
                try { w.Close(); } catch (Exception ex) { LogService.Error("锁定时关闭对话框失败", ex); }
            }

            ToastBorder.Visibility = Visibility.Collapsed;
            WorkHost.Visibility = Visibility.Collapsed;
            AuthHost.Visibility = Visibility.Collapsed;
            LockLayer.Visibility = Visibility.Visible;
            UnlockPwdBox.Focus();
            SyncUnlockWait();
        }

        /// <summary>按数据库中的真实节流状态恢复解锁等待倒计时。</summary>
        private void SyncUnlockWait()
        {
            if (_svc == null || !_svc.Session.IsLoggedIn) { ClearUnlockWait(false); return; }
            int remain = 0;
            try { remain = _svc.Session.GetUnlockWaitSeconds(); }
            catch (Exception ex) { LogService.Error("读取解锁等待状态失败", ex); }
            if (remain > 0) BeginUnlockWait(remain);
            else ClearUnlockWait(false);
        }

        private void BeginUnlockWait(int seconds)
        {
            _unlockWaitRemain = seconds;
            UnlockBtn.IsEnabled = false;
            UnlockPwdBox.IsEnabled = false;
            UnlockPwdBox.Clear();
            ShowUnlockWaitText();
            if (_unlockWaitTimer == null)
            {
                _unlockWaitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _unlockWaitTimer.Tick += UnlockWaitTimer_Tick;
            }
            _unlockWaitTimer.Start();
        }

        private void ShowUnlockWaitText()
        {
            UnlockMsg.Text = "请稍后重试，" + _unlockWaitRemain + " 秒后可再次解锁。";
        }

        private void UnlockWaitTimer_Tick(object sender, EventArgs e)
        {
            _unlockWaitRemain--;
            if (_unlockWaitRemain <= 0)
            {
                ClearUnlockWait(true);
                return;
            }
            ShowUnlockWaitText();
        }

        private void ClearUnlockWait(bool finished)
        {
            if (_unlockWaitTimer != null) _unlockWaitTimer.Stop();
            _unlockWaitRemain = 0;
            UnlockBtn.IsEnabled = true;
            UnlockPwdBox.IsEnabled = true;
            if (finished)
            {
                UnlockMsg.Text = "等待结束，可以重新解锁。";
                UnlockPwdBox.Focus();
            }
        }

        // ============ 会话事件 ============

        private void OnSessionStateChanged()
        {
            if (_svc == null) return;
            try
            {
                if (_svc.Session.IsLocked)
                {
                    WorkHost.FlushDrafts();
                    ShowLock();
                }
                else if (_svc.Session.IsLoggedIn)
                {
                    ShowWorkbench();
                }
                else
                {
                    ShowAuth(null, null);
                }
            }
            catch (Exception ex)
            {
                LogService.Error("会话状态切换异常", ex);
            }
        }

        private void OnLoggedIn(User user, string sessionId)
        {
            try
            {
                // StartSession 触发 StateChanged → OnSessionStateChanged → ShowWorkbench → Bind
                _svc.Session.StartSession(user, sessionId);
                _svc.Session.StartTimer();
            }
            catch (Exception ex)
            {
                LogService.Error("启动会话失败", ex);
                try { _svc.Session.Logout("login_error"); } catch { }
                ShowAuth(user != null ? user.EmployeeNo : null, "启动会话失败：" + ex.Message);
            }
        }

        private void OnLockRequested()
        {
            if (_svc == null || !_svc.Session.IsLoggedIn || _svc.Session.IsLocked) return;
            WorkHost.FlushDrafts();
            try
            {
                _svc.Session.Lock("用户手动锁定。");
            }
            catch (Exception ex)
            {
                LogService.Error("手动锁定失败", ex);
                DialogService.Warn(this, "锁定", "锁定失败：" + ex.Message);
            }
        }

        private void OnLogoutRequested()
        {
            if (_svc == null || !_svc.Session.IsLoggedIn) return;
            if (!DialogService.Confirm(this, "退出登录", "确定退出登录吗？\n未提交的编辑内容会保存为您的草稿（仅您本人可见）。", "退出登录", "取消")) return;
            DoLogout("logout", "已退出登录。草稿已保存（仅原账号可见）。");
        }

        private void OnSwitchUserRequested()
        {
            if (_svc == null || !_svc.Session.IsLoggedIn) return;
            DoLogout("switch_user", "已退出登录，请输入要切换的账号。");
        }

        private void DoLogout(string reason, string message)
        {
            WorkHost.FlushDrafts();
            string no = _svc.Session.CurrentUser != null ? _svc.Session.CurrentUser.EmployeeNo : null;
            try
            {
                _svc.Session.Logout(reason);
            }
            catch (Exception ex)
            {
                LogService.Error("退出登录写入失败（本地状态已清除）", ex);
            }
            ShowAuth(reason == "logout" ? no : string.Empty, message);
        }

        private void OnForcedLogout(string message)
        {
            try { WorkHost.FlushDrafts(); } catch (Exception ex) { LogService.Error("强制退出前保存草稿失败", ex); }
            try { WorkHost.Unbind(); } catch (Exception ex) { LogService.Error("强制退出清理界面失败", ex); }
            ShowAuth(string.Empty, message ?? "会话已超时，请重新登录。");
        }

        private void OnRestoreCompleted()
        {
            try { _svc.Session.StopTimer(); } catch { }
            try
            {
                if (_svc.Session.IsLoggedIn) _svc.Session.Logout("restore");
            }
            catch (Exception ex)
            {
                LogService.Error("恢复后退出登录写入失败（已忽略）", ex);
            }
            try { WorkHost.Unbind(); } catch { }
            ShowAuth(string.Empty, "数据已从备份恢复，请重新登录。");
        }

        // ============ 锁屏解锁 ============

        private void Unlock_Click(object sender, RoutedEventArgs e)
        {
            DoUnlock();
        }

        private void UnlockPwdBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) DoUnlock();
        }

        private void DoUnlock()
        {
            if (_svc == null || !_svc.Session.IsLoggedIn) return;
            if (_unlockWaitRemain > 0)
            {
                ShowUnlockWaitText();
                return;
            }
            try
            {
                string err;
                int retry;
                if (_svc.Session.Unlock(UnlockPwdBox.Password, out err, out retry))
                {
                    ClearUnlockWait(false);
                    UnlockPwdBox.Clear();
                    return; // StateChanged → ShowWorkbench
                }
                if (retry > 0)
                {
                    BeginUnlockWait(retry);
                    return;
                }
                UnlockMsg.Text = err ?? "解锁失败。";
                UnlockPwdBox.SelectAll();
                UnlockPwdBox.Focus();
            }
            catch (Exception ex)
            {
                LogService.Error("解锁失败", ex);
                UnlockMsg.Text = "解锁失败：" + ex.Message;
            }
        }

        private void LockSwitchUser_Click(object sender, RoutedEventArgs e)
        {
            if (_svc == null || !_svc.Session.IsLoggedIn) return;
            DoLogout("switch_user", "已退出登录，请输入要切换的账号。未提交草稿已保存，仅原账号可见。");
        }

        // ============ 电源事件与关闭 ============

        private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
        {
            if (_svc == null) return;
            try
            {
                if (e.Mode == PowerModes.Suspend) _svc.Session.OnPowerSuspend();
                else if (e.Mode == PowerModes.Resume) _svc.Session.OnPowerResume(_svc.Time.UtcNow);
            }
            catch (Exception ex)
            {
                LogService.Error("处理电源事件失败", ex);
            }
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            if (!_closing && _svc != null)
            {
                _closing = true;
                try
                {
                    if (_svc.Session.IsLoggedIn)
                    {
                        WorkHost.FlushDrafts();
                        _svc.Session.Logout("app_close");
                    }
                }
                catch (Exception ex)
                {
                    LogService.Error("关闭时保存草稿/登出失败（已忽略）", ex);
                }
                try { _svc.Session.StopTimer(); } catch { }
                try { SystemEvents.PowerModeChanged -= OnPowerModeChanged; } catch { }
                try { _toastTimer.Stop(); } catch { }
                try { if (_unlockWaitTimer != null) _unlockWaitTimer.Stop(); } catch { }
            }
            base.OnClosing(e);
        }
    }
}
