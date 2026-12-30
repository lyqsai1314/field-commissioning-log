using System;
using System.Windows;
using System.Windows.Threading;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);

            if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
            {
                int code = Diagnostics.Stage0SelfTest.Run(e.Args[1]);
                Shutdown(code);
                return;
            }

            DispatcherUnhandledException += OnDispatcherUnhandledException;
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs args)
            {
                LogService.Error("未处理的异常: " + (args.ExceptionObject != null ? args.ExceptionObject.ToString() : "(null)"));
            };

            try
            {
                AppSettings settings = SettingsService.Load();
                string error;
                AppPaths paths = DataPathService.Resolve(settings, AskFolder, out error);
                if (paths == null)
                {
                    MessageBox.Show(
                        "无法确定可写的数据目录：" + (error ?? string.Empty) + "\n\n请把程序放到可写目录（例如 D:\\FieldLog\\）后重新运行，或在提示时选择可写目录。",
                        "现场调试履历助手", MessageBoxButton.OK, MessageBoxImage.Error);
                    Shutdown(2);
                    return;
                }

                LogService.Init(paths.LogsDir);
                LogService.Info("启动：数据目录 " + paths.DataDir);

                AppServices svc = AppServices.Create(paths, settings);
                svc.InitializeDatabase();

                var win = new MainWindow();
                MainWindow = win;
                win.Initialize(svc);
                win.Show();

                if (svc.StartupCheck != null && svc.StartupCheck.IsAnomaly)
                {
                    MessageBox.Show(win,
                        "检测到系统时间异常：\n上次业务记录时间：" + TimeText.ToLocalDisplay(svc.StartupCheck.LastEventUtc)
                        + "\n当前系统时间：" + TimeText.ToLocalDisplay(svc.StartupCheck.CurrentUtc)
                        + "\n回拨约 " + svc.StartupCheck.DiffSeconds + " 秒。\n\n不会阻止使用；本次运行期间新增的业务记录、事件与导出的 PDF 将自动标记为「时间异常」，工作台顶部也会显示提示条。",
                        "系统时间异常提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                LogService.Error("启动失败", ex);
                MessageBox.Show("程序启动失败：" + ex.Message + "\n\n日志文件位于数据目录的 Logs/ 下。", "现场调试履历助手", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(3);
            }
        }

        private string AskFolder(string prompt)
        {
            using (var dlg = new System.Windows.Forms.FolderBrowserDialog())
            {
                dlg.Description = prompt;
                dlg.ShowNewFolderButton = true;
                return dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dlg.SelectedPath : null;
            }
        }

        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            LogService.Error("界面线程未处理异常", e.Exception);
            try
            {
                MessageBox.Show("操作过程中发生未预期的错误：" + e.Exception.Message + "\n\n已记录到 Logs 日志。可以继续操作；如反复出现请把日志文件提供给维护人员。",
                    "现场调试履历助手", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch { }
            e.Handled = true;
        }
    }
}
