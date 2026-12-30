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
    /// <summary>问题整改页签：发现 → 处理 → 附件 → 复测 → 关闭 的闭环记录与日志。</summary>
    public partial class IssuesTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;
        private string _selectedIssueId;
        private string _pendingSelectId;
        private List<TaskItem> _items = new List<TaskItem>();
        private List<IssueRow> _rows = new List<IssueRow>();
        private bool _loading;

        public IssuesTab()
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

        private void SetHint(string text, bool error)
        {
            DetailHint.Text = text;
            DetailHint.Foreground = error ? UiBrushes.DangerFg : UiBrushes.SuccessFg;
        }

        public void Reload()
        {
            if (_ctx == null || _ctx.Task == null)
            {
                _rows = new List<IssueRow>();
                _items = new List<TaskItem>();
                _loading = true;
                IssueGrid.ItemsSource = null;
                _loading = false;
                _selectedIssueId = null;
                CountText.Text = string.Empty;
                EmptyHint.Visibility = Visibility.Collapsed;
                ShowSelected();
                return;
            }
            string wantId = _selectedIssueId ?? _pendingSelectId;
            _pendingSelectId = null;
            var svc = _ctx.Svc;
            string taskId = _ctx.Task.TaskId;
            var users = svc.Tasks.UserMap();
            _items = svc.Tasks.ListItems(taskId);
            var itemMap = _items.ToDictionary(i => i.TaskItemId);
            var issues = svc.Tasks.ListIssues(taskId);
            _rows = issues.Select(i => RowFactory.IssueRow(i, itemMap, users)).ToList();

            _loading = true;
            IssueGrid.ItemsSource = _rows;
            IssueGrid.SelectedItem = _rows.FirstOrDefault(r => r.IssueId == wantId);
            _loading = false;
            _selectedIssueId = IssueGrid.SelectedItem is IssueRow ? ((IssueRow)IssueGrid.SelectedItem).IssueId : null;
            CountText.Text = "共 " + _rows.Count + " 条";
            EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowSelected();
        }

        private void IssueGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            var row = IssueGrid.SelectedItem as IssueRow;
            _selectedIssueId = row == null ? null : row.IssueId;
            ShowSelected();
        }

        /// <summary>点击遮罩（卡片以外区域）关闭详情；卡片内部点击由 DetailCard_Click 拦截。</summary>
        private void DetailOverlay_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, DetailOverlay)) CloseDetail_Click(sender, e);
            e.Handled = true;
        }

        private void DetailCard_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        /// <summary>Esc 关闭详情（不干扰弹框内输入框的键盘操作）。</summary>
        private void DetailOverlay_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            if (DetailOverlay.Visibility != Visibility.Visible) return;
            CloseDetail_Click(sender, e);
            e.Handled = true;
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            _loading = true;
            IssueGrid.SelectedItem = null;
            _loading = false;
            _selectedIssueId = null;
            ShowSelected();
        }

        private void ShowSelected()
        {
            var row = IssueGrid.SelectedItem as IssueRow;
            if (row == null)
            {
                DetailOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            DetailOverlay.Visibility = Visibility.Visible;
            DetailHint.Text = string.Empty;
            _selectedIssueId = row.IssueId;
            var iss = row.Raw;
            DetailTitle.Text = iss.Title;
            DetailStatusBadge.Background = row.StatusBg;
            DetailStatusText.Text = row.StatusText;
            DetailStatusText.Foreground = row.StatusFg;
            DetailLink.Text = "关联检查项：" + row.LinkText;

            var meta = new List<string>();
            meta.Add("发现：" + row.FoundText);
            meta.Add("负责人：" + row.Owner);
            if (iss.RetestAtUtc != null) meta.Add("复测：" + iss.RetestResult + "（" + iss.RetestBy + "，" + RowFactory.LocalTime(iss.RetestAtUtc) + "）");
            else meta.Add("复测：未复测");
            if (iss.IsClosed) meta.Add("关闭：" + row.ClosedText);
            DetailMeta.Text = string.Join(" ｜ ", meta);

            DetailDesc.Text = string.IsNullOrEmpty(iss.Description) ? "（无问题描述）" : iss.Description;
            DetailProcess.Text = string.IsNullOrEmpty(iss.Process) ? "（暂无处理过程记录）" : iss.Process;

            var users = _ctx.Svc.Tasks.UserMap();
            var logs = _ctx.Svc.Issues.ListLogs(iss.IssueId);
            LogList.ItemsSource = logs.Select(l => RowFactory.IssueLogRow(l, users)).ToList();
            LogTitle.Text = "闭环日志（" + logs.Count + "）";
            SetActions(true, !iss.IsClosed);
        }

        private void SetActions(bool hasSelection, bool open)
        {
            ProcessBtn.IsEnabled = hasSelection && open;
            AttachBtn.IsEnabled = hasSelection && open;
            RetestBtn.IsEnabled = hasSelection && open;
            CloseBtn.IsEnabled = hasSelection && open;
        }

        private void AddIssue_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var w = new IssueCreateWindow(_items.Where(i => i.IsActive), _ctx.User.Name) { Owner = Owner };
            if (w.ShowDialog() != true) return;
            try
            {
                var issue = _ctx.Svc.Issues.CreateIssue(_ctx.User, _ctx.SessionId, _ctx.Task.TaskId, w.TaskItemId, w.IssueTitle, w.Description, w.IssueOwner);
                _selectedIssueId = issue.IssueId;
                _pendingSelectId = issue.IssueId;
                _ctx.NotifyChanged();
                Toast("已登记问题：" + issue.Title);
            }
            catch (Exception ex)
            {
                LogService.Error("登记问题失败", ex);
                DialogService.Warn(Owner, "问题整改", "登记问题失败：" + ex.Message);
            }
        }

        private void Process_Click(object sender, RoutedEventArgs e)
        {
            var row = IssueGrid.SelectedItem as IssueRow;
            if (row == null) return;
            string detail = PromptWindow.Show(Owner, "添加处理过程",
                "问题：" + row.Title + "\n请填写处理过程说明（必填；可多次添加，每次都会写入闭环日志与审计）：", null, true, true);
            if (detail == null) return;
            try
            {
                _ctx.Svc.Issues.AddProcess(_ctx.User, _ctx.SessionId, row.IssueId, detail);
                _ctx.NotifyChanged();
                Toast("已添加处理过程记录");
            }
            catch (Exception ex)
            {
                LogService.Error("添加处理过程失败", ex);
                DialogService.Warn(Owner, "问题整改", "添加处理过程失败：" + ex.Message);
            }
        }

        private void Attach_Click(object sender, RoutedEventArgs e)
        {
            var row = IssueGrid.SelectedItem as IssueRow;
            if (row == null) return;
            var dlg = new OpenFileDialog
            {
                Title = "选择问题整改附件（JPG / PNG / TXT / LOG / CSV）",
                Filter = "允许的附件 (*.jpg;*.jpeg;*.png;*.txt;*.log;*.csv)|*.jpg;*.jpeg;*.png;*.txt;*.log;*.csv|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(Owner) != true) return;
            try
            {
                var att = _ctx.Svc.Attachments.AddAttachment(_ctx.User, _ctx.SessionId, _ctx.Task.TaskId, dlg.FileName, null, null, row.IssueId, "问题整改附件");
                _ctx.NotifyChanged();
                Toast("已添加问题附件：" + att.FileName);
            }
            catch (Exception ex)
            {
                LogService.Error("添加问题附件失败", ex);
                DialogService.Warn(Owner, "问题整改", "添加附件失败：" + ex.Message);
            }
        }

        private void Retest_Click(object sender, RoutedEventArgs e)
        {
            var row = IssueGrid.SelectedItem as IssueRow;
            if (row == null) return;
            var w = new RetestWindow(_ctx.User.Name) { Owner = Owner };
            if (w.ShowDialog() != true) return;
            try
            {
                _ctx.Svc.Issues.AddRetest(_ctx.User, _ctx.SessionId, row.IssueId, w.RetestBy, w.Result, w.Detail);
                _ctx.NotifyChanged();
                Toast("已记录复测：" + w.Result + "（复测人：" + w.RetestBy + "）");
            }
            catch (Exception ex)
            {
                LogService.Error("记录复测失败", ex);
                DialogService.Warn(Owner, "问题整改", "记录复测失败：" + ex.Message);
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e)
        {
            var row = IssueGrid.SelectedItem as IssueRow;
            if (row == null) return;
            var iss = row.Raw;
            if (iss.IsClosed) return;
            string ask = iss.RetestAtUtc == null
                ? "该问题尚未记录复测。仍要直接关闭吗？\n\n关闭后不能再添加处理、附件或复测记录（历史与日志仍保留）。"
                : "确定关闭该问题吗？\n\n关闭后不能再添加处理、附件或复测记录（历史与日志仍保留）。";
            if (!DialogService.Confirm(Owner, "关闭问题", ask, "关闭问题", "取消", true)) return;
            string detail = PromptWindow.Show(Owner, "关闭问题", "关闭说明（可选，例如：复测通过，问题关闭）：", null, true, false);
            if (detail == null) return;
            try
            {
                _ctx.Svc.Issues.CloseIssue(_ctx.User, _ctx.SessionId, row.IssueId, detail);
                _ctx.NotifyChanged();
                Toast("问题已关闭：" + row.Title);
            }
            catch (Exception ex)
            {
                LogService.Error("关闭问题失败", ex);
                DialogService.Warn(Owner, "问题整改", "关闭问题失败：" + ex.Message);
            }
        }
    }
}
