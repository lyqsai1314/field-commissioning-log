using System;
using System.Linq;
using System.Windows;

namespace FieldCommissioningLog.Views
{
    public enum DialogTone
    {
        Info,
        Success,
        Warning,
        Error,
        Question
    }

    /// <summary>
    /// 统一对话框入口：应用中所有提示、确认、错误反馈都必须经过这里（统一使用 MessageDialog 的视觉、按钮、键盘行为）。
    /// 仅系统文件打开/保存/选择目录对话框保留 Windows 原生样式。
    /// </summary>
    public static class DialogService
    {
        public static void Info(Window owner, string title, string message, string okText = "确定")
        {
            Show(owner, title, message, DialogTone.Info, okText, null, false);
        }

        public static void Success(Window owner, string title, string message, string okText = "确定")
        {
            Show(owner, title, message, DialogTone.Success, okText, null, false);
        }

        public static void Warn(Window owner, string title, string message, string okText = "知道了")
        {
            Show(owner, title, message, DialogTone.Warning, okText, null, false);
        }

        public static void Error(Window owner, string title, string message, string okText = "关闭")
        {
            Show(owner, title, message, DialogTone.Error, okText, null, false);
        }

        /// <summary>确认对话框：返回 true 表示用户点击主按钮；取消、Esc、关闭窗口均返回 false。</summary>
        public static bool Confirm(Window owner, string title, string message, string okText = "确定", string cancelText = "取消", bool danger = false)
        {
            return Show(owner, title, message, danger ? DialogTone.Warning : DialogTone.Question, okText, cancelText, danger);
        }

        public static bool ConfirmDanger(Window owner, string title, string message, string okText = "确定", string cancelText = "取消")
        {
            return Show(owner, title, message, DialogTone.Warning, okText, cancelText, true);
        }

        public static bool Show(Window owner, string title, string message, DialogTone tone, string okText, string cancelText, bool danger)
        {
            var dlg = new MessageDialog();
            var target = ResolveOwner(owner);
            if (target != null && target.IsVisible && !ReferenceEquals(target, dlg))
            {
                dlg.Owner = target;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            dlg.Configure(title, message, tone, okText, cancelText, danger);
            return dlg.ShowDialog() == true;
        }

        public static Window ResolveOwner(Window owner)
        {
            if (owner != null && owner.IsVisible) return owner;
            var app = Application.Current;
            if (app == null) return null;
            Window active = null;
            try
            {
                active = app.Windows.Cast<Window>().FirstOrDefault(w => w.IsActive && w.IsVisible);
            }
            catch
            {
            }
            if (active != null) return active;
            return app.MainWindow != null && app.MainWindow.IsVisible ? app.MainWindow : null;
        }

        /// <summary>在主窗口底部显示轻提示（Toast）。</summary>
        public static void Toast(DependencyObject source, string message, bool error = false)
        {
            try
            {
                Window w = source as Window;
                if (w == null && source != null) w = Window.GetWindow(source);
                if (w == null) w = ResolveOwner(null);
                var mw = w as MainWindow;
                if (mw == null && w != null) mw = w.Owner as MainWindow;
                if (mw != null) mw.ShowToast(message, error);
            }
            catch
            {
            }
        }
    }
}
