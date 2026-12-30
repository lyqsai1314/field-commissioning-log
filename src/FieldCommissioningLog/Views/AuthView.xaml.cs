using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Views
{
    public partial class AuthView : UserControl
    {
        private AppServices _svc;
        private DispatcherTimer _waitTimer;
        private int _waitRemain;

        /// <summary>登录成功（携带用户与会话 ID）。</summary>
        public event Action<User, string> LoggedIn;

        public AuthView()
        {
            InitializeComponent();
            LoginNoBox.LostFocus += delegate { if (_waitRemain <= 0) SyncWaitState(); };
        }

        public void Initialize(AppServices svc)
        {
            _svc = svc;
            LoginNoBox.Focus();
        }

        public void SwitchToLogin(string employeeNo, string message)
        {
            LoginPanel.Visibility = Visibility.Visible;
            RegisterPanel.Visibility = Visibility.Collapsed;
            if (employeeNo != null) LoginNoBox.Text = employeeNo;
            LoginMsg.Text = message ?? string.Empty;
            LoginPwdBox.Clear();
            SyncWaitState();
            LoginPwdBox.Focus();
        }

        /// <summary>按数据库中的真实节流状态恢复等待倒计时（重开界面/切回登录页不能绕过等待期）。</summary>
        private void SyncWaitState()
        {
            if (_svc == null) return;
            int remain = 0;
            try { remain = _svc.Auth.GetLoginWaitSeconds(LoginNoBox.Text); }
            catch (Exception ex) { LogService.Error("读取登录等待状态失败", ex); }
            if (remain > 0) BeginWait(remain);
            else ClearWait(false);
        }

        private void BeginWait(int seconds)
        {
            _waitRemain = seconds;
            LoginBtn.IsEnabled = false;
            LoginPwdBox.IsEnabled = false;
            LoginPwdBox.Clear();
            ShowWaitText();
            if (_waitTimer == null)
            {
                _waitTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _waitTimer.Tick += WaitTimer_Tick;
            }
            _waitTimer.Start();
        }

        private void ShowWaitText()
        {
            LoginMsg.Text = "请稍后重试，" + _waitRemain + " 秒后可再次登录。";
        }

        private void WaitTimer_Tick(object sender, EventArgs e)
        {
            _waitRemain--;
            if (_waitRemain <= 0)
            {
                ClearWait(true);
                return;
            }
            ShowWaitText();
        }

        private void ClearWait(bool finished)
        {
            if (_waitTimer != null) _waitTimer.Stop();
            _waitRemain = 0;
            LoginBtn.IsEnabled = true;
            LoginPwdBox.IsEnabled = true;
            if (finished) LoginMsg.Text = "等待结束，可以重新登录。";
        }

        private void Login_Click(object sender, RoutedEventArgs e)
        {
            if (_waitRemain > 0)
            {
                ShowWaitText();
                return;
            }
            LoginMsg.Text = string.Empty;
            try
            {
                var res = _svc.Auth.Login(LoginNoBox.Text, LoginPwdBox.Password);
                if (!res.Success)
                {
                    if (res.Throttled && res.RetryAfterSeconds > 0)
                    {
                        BeginWait(res.RetryAfterSeconds);
                        return;
                    }
                    LoginMsg.Text = res.Error;
                    return;
                }
                ClearWait(false);
                LoginPwdBox.Clear();
                LoggedIn?.Invoke(res.User, res.SessionId);
            }
            catch (Exception ex)
            {
                LogService.Error("登录异常", ex);
                LoginMsg.Text = "登录失败：" + ex.Message;
            }
        }

        private void Register_Click(object sender, RoutedEventArgs e)
        {
            RegMsg.Text = string.Empty;
            try
            {
                var res = _svc.Auth.Register(RegNameBox.Text, RegNoBox.Text, RegDeptBox.Text, RegPosBox.Text,
                    RegPwdBox.Password, RegPwd2Box.Password);
                if (res.EmployeeNoExists)
                {
                    // 重复工号：提示已存在并引导直接登录，禁止覆盖原账号
                    string no = (RegNoBox.Text ?? string.Empty).Trim();
                    RegisterPanel.Visibility = Visibility.Collapsed;
                    LoginPanel.Visibility = Visibility.Visible;
                    LoginNoBox.Text = no;
                    LoginMsg.Text = res.Error;
                    SyncWaitState();
                    LoginPwdBox.Focus();
                    return;
                }
                if (!res.Success)
                {
                    RegMsg.Text = res.Error;
                    return;
                }
                var login = _svc.Auth.Login(res.User.EmployeeNo, RegPwdBox.Password);
                if (!login.Success)
                {
                    RegMsg.Text = "注册成功，但自动登录失败：" + login.Error + "，请返回登录。";
                    return;
                }
                RegPwdBox.Clear();
                RegPwd2Box.Clear();
                LoggedIn?.Invoke(login.User, login.SessionId);
            }
            catch (Exception ex)
            {
                LogService.Error("注册异常", ex);
                RegMsg.Text = "注册失败：" + ex.Message;
            }
        }

        private void ShowRegister_Click(object sender, RoutedEventArgs e)
        {
            LoginMsg.Text = string.Empty;
            LoginPanel.Visibility = Visibility.Collapsed;
            RegisterPanel.Visibility = Visibility.Visible;
            RegNameBox.Focus();
        }

        private void ShowLogin_Click(object sender, RoutedEventArgs e)
        {
            RegMsg.Text = string.Empty;
            RegisterPanel.Visibility = Visibility.Collapsed;
            LoginPanel.Visibility = Visibility.Visible;
            SyncWaitState();
            LoginNoBox.Focus();
        }

        private void LoginPwdBox_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Login_Click(sender, e);
        }

        private void RegPwd2Box_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter) Register_Click(sender, e);
        }
    }
}
