using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Views
{
    public partial class AuthView : UserControl
    {
        private AppServices _svc;

        /// <summary>登录成功（携带用户与会话 ID）。</summary>
        public event Action<User, string> LoggedIn;

        public AuthView()
        {
            InitializeComponent();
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
            LoginPwdBox.Focus();
        }

        private void Login_Click(object sender, RoutedEventArgs e)
        {
            LoginMsg.Text = string.Empty;
            try
            {
                var res = _svc.Auth.Login(LoginNoBox.Text, LoginPwdBox.Password);
                if (!res.Success)
                {
                    LoginMsg.Text = res.Error;
                    return;
                }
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
