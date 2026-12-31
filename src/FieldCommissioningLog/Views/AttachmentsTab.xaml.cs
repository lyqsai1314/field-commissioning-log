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
        private BackupInfo _latestBackup;
        /// <summary>最近一次完整备份包内的 manifest（逐附件相对路径 + SHA256），用于可靠核对覆盖情况；读取失败为 null。</summary>
        private BackupManifest _backupManifest;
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
                LibraryInfoText.Text = string.Empty;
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
            _latestBackup = svc.Backup.GetLatestFullBackup();
            _backupManifest = _latestBackup != null ? svc.Backup.ReadFullBackupManifest(_latestBackup.FilePath) : null;

            _suppress = true;
            AttGrid.ItemsSource = _rows;
            AttGrid.SelectedItem = _rows.FirstOrDefault(r => r.AttachmentId == selId);
            _suppress = false;

            int missing = _rows.Count(r => r.StatusText == "缺失");
            CountText.Text = "共 " + _rows.Count + " 个" + (missing > 0 ? "（缺失 " + missing + " 个）" : string.Empty);
            CountText.Foreground = missing > 0 ? UiBrushes.DangerFg : UiBrushes.Muted;
            UpdateLibraryInfo();
            EmptyHint.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowDetail(AttGrid.SelectedItem as AttachmentRow);
        }

        /// <summary>
        /// 附件是否已被最近一次完整备份覆盖。
        /// 首选：核对备份包 manifest 中的 RelativePath + SHA256（与入库时记录一致即证明备份包含该文件内容）；
        /// manifest 不可读时回退保守判断：附件入库时间早于备份包完成时间（不再使用源文件修改时间，
        /// 因为复制入库可能保留原文件的旧修改时间，按文件时间判断会把新导入的附件误判为已备份）。
        /// </summary>
        private bool IsCoveredByLatestBackup(AttachmentRow row)
        {
            if (_latestBackup == null || row == null) return false;
            try
            {
                // 1) 可靠路径：备份 manifest 逐条核对相对路径 + 哈希
                if (_backupManifest != null && _backupManifest.Attachments != null)
                {
                    string rel = row.Raw != null ? row.Raw.RelativePath : null;
                    string sha = row.Raw != null ? row.Raw.Sha256 : null;
                    if (!string.IsNullOrEmpty(rel) && !string.IsNullOrEmpty(sha))
                    {
                        return _backupManifest.Attachments.Any(e =>
                            string.Equals(e.RelativePath, rel, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(e.Sha256, sha, StringComparison.OrdinalIgnoreCase));
                    }
                }
                // 2) 回退路径：附件入库时间早于备份包文件完成时间（入库时间为记录字段，不受源文件修改时间影响）
                if (row.Raw != null && !string.IsNullOrEmpty(row.Raw.AddedAtUtc))
                {
                    DateTime addedLocal = DateTime.Parse(row.Raw.AddedAtUtc, System.Globalization.CultureInfo.InvariantCulture,
                        System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal).ToLocalTime();
                    return addedLocal <= _latestBackup.ModifiedLocal;
                }
                return false;
            }
            catch
            {
                return false;
            }
        }

        private void UpdateLibraryInfo()
        {
            if (_ctx == null || _ctx.Task == null)
            {
                LibraryInfoText.Text = string.Empty;
                return;
            }
            string dir = _ctx.Svc.Paths.AttachmentsDir;
            // 常态只保留一行简短提示；备份细节与库目录放入 ToolTip（悬停可见）
            string text = "附件库：共 " + _rows.Count + " 个，已集中入库";
            string tip = "集中附件库：附件已统一复制入库（移动或删除源文件不影响软件内打开）\n受管附件库目录：" + dir;
            bool warn = false;
            if (_latestBackup == null)
            {
                text += "　·　尚无完整备份";
                tip += "\n尚无完整备份：请到“设置 → 备份与恢复”执行“立即完整备份”（同时备份数据库与附件库）";
                warn = true;
            }
            else
            {
                int covered = _rows.Count(r => IsCoveredByLatestBackup(r));
                tip += "\n最近完整备份：" + _latestBackup.ModifiedLocal.ToString("yyyy-MM-dd HH:mm")
                    + "（含 " + (_latestBackup.AttachmentCount.HasValue ? _latestBackup.AttachmentCount.Value + " 个附件" : "附件数未知") + "）"
                    + "；当前任务已覆盖 " + covered + " / " + _rows.Count + " 个附件";
                if (_rows.Count > 0 && covered < _rows.Count)
                {
                    text += "　·　" + (_rows.Count - covered) + " 个新增待备份";
                    tip += "\n其中 " + (_rows.Count - covered) + " 个为备份后新增，请再次执行完整备份";
                    warn = true;
                }
            }
            LibraryInfoText.Text = text;
            LibraryInfoText.ToolTip = tip;
            LibraryInfoText.Foreground = warn ? UiBrushes.WarningFg : UiBrushes.Muted;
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
            string full = FullPathOf(row);
            string relDir = (Path.GetDirectoryName((row.RelativePath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar)) ?? string.Empty).Replace('\\', '/');
            DStorage.Text = "集中附件库 · " + relDir + "/（受管副本" + (missing ? "，文件缺失" : string.Empty) + "）";
            DStorage.ToolTip = full;
            if (missing)
            {
                DBackupCoverage.Text = "附件文件缺失，无法判断备份覆盖；可从完整备份恢复附件库后重新校验。";
                DBackupCoverage.Foreground = UiBrushes.DangerFg;
            }
            else if (_latestBackup == null)
            {
                DBackupCoverage.Text = "尚未做过完整备份（仅数据库备份不包含附件）；请到“设置 → 备份与恢复”执行“立即完整备份”。";
                DBackupCoverage.Foreground = UiBrushes.WarningFg;
            }
            else if (IsCoveredByLatestBackup(row))
            {
                DBackupCoverage.Text = "已纳入最近完整备份（已核对备份清单中的路径与哈希）：" + _latestBackup.ModifiedLocal.ToString("yyyy-MM-dd HH:mm")
                    + "（" + (_latestBackup.AttachmentCount.HasValue ? _latestBackup.AttachmentCount.Value + " 个附件" : "附件数未知") + "）";
                DBackupCoverage.Foreground = UiBrushes.SuccessFg;
            }
            else
            {
                DBackupCoverage.Text = "未被最近完整备份覆盖：该附件添加于 " + _latestBackup.ModifiedLocal.ToString("yyyy-MM-dd HH:mm") + " 的备份之后，请重新执行完整备份。";
                DBackupCoverage.Foreground = UiBrushes.WarningFg;
            }
            DPath.Text = Dash(row.RelativePath);
            OpenBtn.IsEnabled = true;
            OpenDirBtn.IsEnabled = true;
            VerifyBtn.IsEnabled = true;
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
                SetHint("附件文件缺失：" + row.RelativePath + "（记录仍保留，不会删除）。", true);
                DialogService.Warn(Owner, "附件缺失", "附件文件缺失：\n" + row.RelativePath + "\n\n可能已被移动或删除。原始附件记录仍保留，可从备份恢复附件库中的对应文件。");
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

        private void OpenLibraryDir_Click(object sender, RoutedEventArgs e)
        {
            if (_ctx == null) return;
            try
            {
                string dir = _ctx.Svc.Paths.AttachmentsDir;
                if (!Directory.Exists(dir))
                {
                    SetHint("附件库目录不存在：" + dir, true);
                    return;
                }
                ShellHelper.OpenFolder(dir);
                SetHint("已打开集中附件库目录：" + dir, false);
            }
            catch (Exception ex)
            {
                SetHint("无法打开附件库目录：" + ex.Message, true);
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
                msg = "校验结果：附件文件缺失，记录仍保留。";
                error = true;
                DialogService.Warn(Owner, "校验文件", "附件文件缺失：\n" + row.RelativePath + "\n\n可能已被移动或删除，可从备份恢复附件库中的对应文件。");
            }
            else if (r.ShaMatches)
            {
                msg = "校验结果：文件完整，与入库时一致。";
                error = false;
                DialogService.Info(Owner, "校验文件", "文件完整：附件内容与入库时一致，未被修改或替换。");
            }
            else
            {
                msg = "校验结果：文件内容已被修改或替换。";
                error = true;
                DialogService.Warn(Owner, "校验文件", "文件内容已被修改或替换，与入库时不一致。\n\n请确认文件来源；如需恢复，可从完整备份还原。");
            }
            Reload();
            SetHint(msg, error);
        }

    }
}
