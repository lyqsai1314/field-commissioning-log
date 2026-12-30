using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

namespace FieldCommissioningLog.Views
{
    /// <summary>附件页签：JPG/PNG/TXT/LOG/CSV 拷入 Attachments/，记录相对路径与 SHA-256；缺失时优雅提示。</summary>
    public partial class AttachmentsTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;
        private List<AttachmentRow> _rows = new List<AttachmentRow>();
        private bool _suppress;
        private string _pendingSelectId;

        public AttachmentsTab()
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
            DetailHint.Foreground = error ? UiBrushes.DangerFg : UiBrushes.Muted;
        }

        public void Reload()
        {
            string selId = AttGrid.SelectedItem is AttachmentRow ? ((AttachmentRow)AttGrid.SelectedItem).AttachmentId : _pendingSelectId;
            _pendingSelectId = null;
            if (_ctx == null || _ctx.Task == null)
            {
                _rows = new List<AttachmentRow>();
                _suppress = true;
                AttGrid.ItemsSource = null;
                _suppress = false;
                CountText.Text = string.Empty;
                EmptyHint.Visibility = Visibility.Collapsed;
                ShowDetail(null);
                return;
            }
            var svc = _ctx.Svc;
            string taskId = _ctx.Task.TaskId;
            var users = svc.Tasks.UserMap();
            var items = svc.Tasks.ListItems(taskId).ToDictionary(i => i.TaskItemId);
            var updates = svc.Tasks.ListUpdates(taskId).ToDictionary(u => u.UpdateId);
            var issues = svc.Tasks.ListIssues(taskId).ToDictionary(i => i.IssueId);
            var atts = svc.Tasks.ListAttachments(taskId);
            _rows = atts.Select(a => RowFactory.AttachmentRow(a, svc.Attachments.GetFullPath(a), items, updates, issues, users)).ToList();

            _suppress = true;
            AttGrid.ItemsSource = _rows;
            AttGrid.SelectedItem = _rows.FirstOrDefault(r => r.AttachmentId == selId);
            _suppress = false;

            int missing = _rows.Count(r => r.StatusText == "缺失");
            CountText.Text = "共 " + _rows.Count + " 个" + (missing > 0 ? "（缺失 " + missing + " 个）" : string.Empty);
            CountText.Foreground = missing > 0 ? UiBrushes.DangerFg : UiBrushes.Muted;
            EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowDetail(AttGrid.SelectedItem as AttachmentRow);
        }

        private void AttGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            ShowDetail(AttGrid.SelectedItem as AttachmentRow);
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

        private void MoreToggle_Click(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            bool expand = MorePanel.Visibility != Visibility.Visible;
            MorePanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            MoreToggleHint.Text = expand ? "点击收起" : "点击展开";
            MoreChevron.RenderTransform = new RotateTransform(expand ? 0 : -90);
            e.Handled = true;
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            _suppress = true;
            AttGrid.SelectedItem = null;
            _suppress = false;
            ShowDetail(null);
        }

        private static string Dash(string s)
        {
            return string.IsNullOrEmpty(s) ? "—" : s;
        }

        private void ShowDetail(AttachmentRow row)
        {
            if (row == null)
            {
                DetailOverlay.Visibility = Visibility.Collapsed;
                return;
            }
            DetailOverlay.Visibility = Visibility.Visible;
            MorePanel.Visibility = Visibility.Collapsed;
            MoreToggleHint.Text = "点击展开";
            MoreChevron.RenderTransform = new RotateTransform(-90);
            DetailHint.Text = string.Empty;
            DTitle.Text = row.FileName;
            DStatusBadge.Background = row.StatusBg;
            DStatusText.Text = row.StatusText;
            DStatusText.Foreground = row.StatusFg;
            DSub.Text = Dash(row.ExtText) + " · " + Dash(row.SizeText);
            bool missing = row.StatusText == "缺失";
            DMissingNote.Visibility = missing ? Visibility.Visible : Visibility.Collapsed;
            DLink.Text = Dash(row.LinkText);
            DTypeSize.Text = Dash(row.ExtText) + " / " + Dash(row.SizeText);
            DAddedBy.Text = Dash(row.AddedByText);
            DTime.Text = Dash(row.TimeText);
            DPath.Text = Dash(row.RelativePath);
            DSha.Text = Dash(row.Sha256);
            OpenBtn.IsEnabled = true;
            OpenDirBtn.IsEnabled = true;
            VerifyBtn.IsEnabled = true;
            CopyShaBtn.IsEnabled = !string.IsNullOrEmpty(row.Sha256);
        }

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            Reload();
            if (_ctx != null && _ctx.Task != null) Toast("已刷新附件列表");
        }

        private void Add_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null || _ctx.Task == null) return;
            var dlg = new OpenFileDialog
            {
                Title = "选择附件（可多选；JPG / PNG / TXT / LOG / CSV）",
                Multiselect = true,
                Filter = "允许的附件 (*.jpg;*.jpeg;*.png;*.txt;*.log;*.csv)|*.jpg;*.jpeg;*.png;*.txt;*.log;*.csv|所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(Owner) != true) return;
            // 任务级资料必须明确用途：确认后写入附件说明，避免产生来历不明的无关联文件
            string note = PromptWindow.Show(Owner, "添加任务级资料",
                "用途/说明（必填，用于说明为什么保存这些任务级资料，例如通信表、工程说明、交付资料）：",
                "任务级资料", false, true);
            if (note == null) return;
            int ok = 0;
            var errs = new List<string>();
            foreach (var f in dlg.FileNames)
            {
                try
                {
                    _ctx.Svc.Attachments.AddAttachment(_ctx.User, _ctx.SessionId, _ctx.Task.TaskId, f, null, null, null, note.Trim());
                    ok++;
                }
                catch (Exception ex)
                {
                    LogService.Error("添加附件失败: " + f, ex);
                    errs.Add(Path.GetFileName(f) + "：" + ex.Message);
                }
            }
            if (errs.Count > 0)
            {
                DialogService.Warn(Owner, "添加附件", "成功添加 " + ok + " 个附件；以下 " + errs.Count + " 个文件未添加：\n" + string.Join("\n", errs.Take(10)));
            }
            if (ok > 0)
            {
                _ctx.NotifyChanged();
                Toast("已添加 " + ok + " 个附件");
            }
        }

        private string FullPathOf(AttachmentRow row)
        {
            return _ctx.Svc.Attachments.GetFullPath(row.Raw);
        }

        private void Open_Click(object sender, RoutedEventArgs e)
        {
            var row = AttGrid.SelectedItem as AttachmentRow;
            if (row == null) return;
            string full = FullPathOf(row);
            if (string.IsNullOrEmpty(full) || !File.Exists(full))
            {
                SetHint("附件文件缺失：" + row.RelativePath + "（记录与 SHA-256 仍保留，不会删除记录）。", true);
                DialogService.Warn(Owner, "附件缺失", "附件文件缺失：\n" + row.RelativePath + "\n\n可能已被移动或删除。原始附件记录与 SHA-256 仍保留，可从备份恢复 Attachments 目录中的对应文件。");
                Reload();
                return;
            }
            try
            {
                ShellHelper.OpenFile(full);
                SetHint("已用系统默认程序打开：" + row.FileName, false);
            }
            catch (Exception ex)
            {
                SetHint("无法打开附件：" + ex.Message, true);
            }
        }

        private void OpenDir_Click(object sender, RoutedEventArgs e)
        {
            var row = AttGrid.SelectedItem as AttachmentRow;
            if (row == null) return;
            string full = FullPathOf(row);
            try
            {
                if (!string.IsNullOrEmpty(full) && File.Exists(full))
                {
                    ShellHelper.RevealFile(full);
                    SetHint("已在资源管理器中定位附件：" + row.FileName, false);
                    return;
                }
                string dir = string.IsNullOrEmpty(full) ? null : Path.GetDirectoryName(full);
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                {
                    ShellHelper.OpenFolder(dir);
                    SetHint("附件文件缺失，已打开其所在目录。", false);
                    return;
                }
                SetHint("附件文件及其所在目录不存在：" + row.RelativePath, true);
            }
            catch (Exception ex)
            {
                SetHint("无法打开目录：" + ex.Message, true);
            }
        }

        private void Verify_Click(object sender, RoutedEventArgs e)
        {
            var row = AttGrid.SelectedItem as AttachmentRow;
            if (row == null) return;
            var r = _ctx.Svc.Attachments.Check(row.Raw);
            string msg; bool error;
            if (!r.Exists)
            {
                msg = "校验结果：文件缺失（" + (r.Error ?? string.Empty) + "）。记录仍保留。";
                error = true;
                DialogService.Warn(Owner, "校验 SHA-256", "校验结果：附件文件缺失。\n" + row.RelativePath + "\n\n" + (r.Error ?? string.Empty));
            }
            else if (r.ShaMatches)
            {
                msg = "校验结果：一致，文件 SHA-256 与记录一致。";
                error = false;
                DialogService.Info(Owner, "校验 SHA-256", "校验一致：文件内容与记录的 SHA-256 完全一致。\n\n记录值：" + row.Sha256 + "\n实际值：" + r.ActualSha256);
            }
            else
            {
                msg = "校验结果：不一致！文件内容已被修改或替换。";
                error = true;
                DialogService.Warn(Owner, "校验 SHA-256", "校验不一致：文件内容与记录的 SHA-256 不同！\n\n记录值：" + row.Sha256 + "\n实际值：" + r.ActualSha256);
            }
            Reload();
            SetHint(msg, error);
        }

        private void CopySha_Click(object sender, RoutedEventArgs e)
        {
            var row = AttGrid.SelectedItem as AttachmentRow;
            if (row == null) return;
            try
            {
                Clipboard.SetText(row.Sha256 ?? string.Empty);
                SetHint("已复制 SHA-256 到剪贴板。", false);
            }
            catch (Exception ex)
            {
                SetHint("复制失败（剪贴板可能被其他程序占用，请重试）：" + ex.Message, true);
            }
        }
    }
}
