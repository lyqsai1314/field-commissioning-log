using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

namespace FieldCommissioningLog.Views
{
    /// <summary>导出页签：两类 XLSX 导出（清单模板 / 执行明细），简洁操作页。</summary>
    public partial class ExportsTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;
        private string _lastPath;

        public ExportsTab()
        {
            InitializeComponent();
        }

        public void Initialize(WorkContext ctx)
        {
            _ctx = ctx;
        }

        public void Reload()
        {
            if (_ctx == null || _ctx.Task == null)
            {
                ContextText.Text = string.Empty;
                return;
            }
            ContextText.Text = "当前任务 " + _ctx.Task.TaskNo + " · " + _ctx.Task.TaskName;
        }

        private Window Owner { get { return Window.GetWindow(this); } }

        private void Toast(string text, bool error = false)
        {
            var mw = Owner as MainWindow;
            if (mw != null) mw.ShowToast(text, error);
        }

        private void OnLayoutChanged(object sender, SizeChangedEventArgs e)
        {
            bool narrow = e.NewSize.Width < 760;
            if (narrow)
            {
                ColB.Width = new GridLength(0);
                Grid.SetRow(CardDetail, 1);
                Grid.SetColumn(CardDetail, 0);
                CardDetail.Margin = new Thickness(0, 16, 0, 0);
            }
            else
            {
                ColB.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetRow(CardDetail, 0);
                Grid.SetColumn(CardDetail, 1);
                CardDetail.Margin = new Thickness(16, 0, 0, 0);
            }
        }

        private static string SafeName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "task";
            foreach (var ch in Path.GetInvalidFileNameChars()) name = name.Replace(ch, '_');
            return name;
        }

        private string DesktopDir()
        {
            string d = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return Directory.Exists(d) ? d : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        }

        private void ExportTemplate_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var dlg = new SaveFileDialog
            {
                Title = "导出清单模板 XLSX",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = SafeName(_ctx.Task.TaskNo) + "_检查清单_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx",
                InitialDirectory = DesktopDir()
            };
            if (dlg.ShowDialog(Owner) != true) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                string path = _ctx.Svc.ExcelExport.ExportTemplateXlsx(_ctx.Task.TaskId, _ctx.User, dlg.FileName);
                Mouse.OverrideCursor = null;
                ShowResult("已导出清单模板", path);
            }
            catch (Exception ex)
            {
                LogService.Error("导出当前清单 XLSX 失败", ex);
                Toast("导出失败：" + ex.Message + "（如目标文件已在 Excel 中打开，请关闭后重试）", true);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void ExportDetail_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var dlg = new SaveFileDialog
            {
                Title = "导出执行明细 XLSX",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = SafeName(_ctx.Task.TaskNo) + "_执行明细_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx",
                InitialDirectory = DesktopDir()
            };
            if (dlg.ShowDialog(Owner) != true) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                string path = _ctx.Svc.ExcelExport.ExportExecutionDetailXlsx(_ctx.Task.TaskId, _ctx.User, dlg.FileName);
                Mouse.OverrideCursor = null;
                ShowResult("已导出执行明细", path);
            }
            catch (Exception ex)
            {
                LogService.Error("导出执行明细 XLSX 失败", ex);
                Toast("导出失败：" + ex.Message + "（如目标文件已在 Excel 中打开，请关闭后重试）", true);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void ShowResult(string title, string path)
        {
            _lastPath = path;
            ResultTitle.Text = title + "：" + Path.GetFileName(path);
            ResultPath.Text = path;
            ResultBar.Visibility = Visibility.Visible;
            Toast(title + "：" + Path.GetFileName(path));
        }

        private void OpenFile_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ShellHelper.OpenFile(_lastPath);
            }
            catch (Exception ex)
            {
                Toast("无法打开文件：" + ex.Message, true);
            }
        }

        private void OpenDir_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                ShellHelper.RevealFile(_lastPath);
            }
            catch (Exception ex)
            {
                Toast("无法打开目录：" + ex.Message, true);
            }
        }

        private void CopyPath_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_lastPath)) return;
            try
            {
                Clipboard.SetText(_lastPath);
                Toast("已复制文件路径");
            }
            catch (Exception ex)
            {
                Toast("复制失败：" + ex.Message, true);
            }
        }
    }
}
