using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 现场执行汇总页签：任务概览 + 按检测大类的总数 / 默认检查 / 默认必加 / 四态 / 未记录统计，
    /// 点击检测大类行直接进入检查清单并按该大类筛选；可一键导出「现场执行汇总 XLSX」。
    /// 统计口径由 SummaryCalculator 统一提供，界面与导出共用同一计算结果。
    /// </summary>
    public partial class SummaryTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;
        private ExecutionSummary _summary;
        private bool _suppress;

        /// <summary>用户点击某个检测大类，请求跳转到检查清单并按该大类筛选（空字符串表示“未分类”）。</summary>
        public event Action<string> CategoryRequested;

        public SummaryTab()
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
            if (_ctx == null || _ctx.Task == null || _ctx.Svc == null)
            {
                _summary = null;
                _suppress = true;
                CategoryGrid.ItemsSource = null;
                _suppress = false;
                SubTitle.Text = string.Empty;
                OverviewLine.Text = string.Empty;
                StatsLine.Text = string.Empty;
                EmptyHint.Visibility = Visibility.Collapsed;
                MineDoneText.Text = MineNotDoneText.Text = MineAbnormalText.Text = MineNaText.Text = MineUnrecordedText.Text = "—";
                MineDonut.SetData(null, "—", "本人完成率");
                return;
            }
            var s = _ctx.Svc.Summary.Build(_ctx.Task.TaskId, _ctx.User.UserId);
            _summary = s;
            SubTitle.Text = s.Task.TaskNo + " · " + s.Task.TaskName;
            OverviewLine.Text = "检查项 " + s.ActiveCount + " 项（默认检查 " + s.DefaultCheckCount + " · 默认必加 " + s.DefaultRequiredCount + "）"
                + "　｜　问题 " + s.IssueTotal + " 条（待处理 " + s.IssueOpen + "）"
                + "　｜　软件更新 " + s.UpdateCount + " 条　｜　附件 " + s.AttachmentCount + " 个"
                + (s.VoidedCount > 0 ? "　｜　已撤销 " + s.VoidedCount + " 条（不计入统计）" : string.Empty);
            StatsLine.Text = "本人（" + _ctx.User.Name + "）执行记录：完成 " + s.Completed + "　·　未完成 " + s.NotCompleted + "　·　异常 " + s.Abnormal
                + "　·　不适用 " + s.NotApplicable + "　·　未记录 " + s.Unrecorded;
            MineDoneText.Text = s.Completed.ToString();
            MineNotDoneText.Text = s.NotCompleted.ToString();
            MineAbnormalText.Text = s.Abnormal.ToString();
            MineNaText.Text = s.NotApplicable.ToString();
            MineUnrecordedText.Text = s.Unrecorded.ToString();
            double active = s.ActiveCount;
            int rate = active > 0 ? (int)Math.Round(s.Completed * 100.0 / active) : 0;
            MineDonut.SetData(
                new List<DonutSegment>
                {
                    new DonutSegment { Value = s.Completed, Brush = UiBrushes.SuccessFg },
                    new DonutSegment { Value = s.NotCompleted, Brush = UiBrushes.WarningFg },
                    new DonutSegment { Value = s.Abnormal, Brush = UiBrushes.DangerFg },
                    new DonutSegment { Value = s.NotApplicable, Brush = UiBrushes.Accent },
                    new DonutSegment { Value = s.Unrecorded, Brush = UiBrushes.MutedLight }
                },
                active > 0 ? rate + "%" : "—", "本人完成率");
            _suppress = true;
            CategoryGrid.ItemsSource = s.Categories;
            CategoryGrid.SelectedItem = null;
            _suppress = false;
            EmptyHint.Visibility = s.Categories.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void CategoryGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var row = CategoryGrid.SelectedItem as CategorySummaryRow;
            if (row == null) return;
            _suppress = true;
            CategoryGrid.SelectedItem = null;
            _suppress = false;
            string cat = row.Category == SummaryCalculator.Uncategorized ? string.Empty : row.Category;
            if (CategoryRequested != null) CategoryRequested(cat);
        }

        private void Export_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null || _ctx.User == null) return;
            var dlg = new SaveFileDialog
            {
                Title = "导出执行汇总 XLSX",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                FileName = SafeName(_ctx.Task.TaskNo) + "_现场执行汇总_" + DateTime.Now.ToString("yyyyMMdd_HHmm") + ".xlsx",
                AddExtension = true,
                OverwritePrompt = true
            };
            if (dlg.ShowDialog(Owner) != true) return;
            try
            {
                string path = _ctx.Svc.ExcelExport.ExportExecutionSummaryXlsx(_ctx.Task.TaskId, _ctx.User, dlg.FileName);
                Toast("执行汇总已导出：" + System.IO.Path.GetFileName(path));
                if (DialogService.Confirm(Owner, "导出完成", "执行汇总已导出：\n" + path + "\n\n是否打开所在文件夹？", "打开文件夹", "关闭"))
                    OpenFolder(System.IO.Path.GetDirectoryName(path));
            }
            catch (Exception ex)
            {
                LogService.Error("导出执行汇总失败", ex);
                DialogService.Warn(Owner, "导出执行汇总", "导出失败：" + ex.Message);
            }
        }

        private void OpenFolder(string dir)
        {
            try
            {
                if (string.IsNullOrEmpty(dir)) return;
                System.Diagnostics.Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex)
            {
                LogService.Error("打开导出目录失败", ex);
                Toast("打开目录失败：" + ex.Message, true);
            }
        }

        private static string SafeName(string s)
        {
            if (string.IsNullOrWhiteSpace(s)) return "任务";
            foreach (var ch in System.IO.Path.GetInvalidFileNameChars()) s = s.Replace(ch, '_');
            return s.Trim();
        }
    }
}
