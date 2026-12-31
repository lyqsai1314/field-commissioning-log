using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;
using Microsoft.Win32;

namespace FieldCommissioningLog.Views
{
    /// <summary>新增软件更新记录：版本/型号/路径/结果 + 文件选择或拖拽自动 SHA-256。</summary>
    public partial class SoftwareUpdateWindow : Window
    {
        private string _filePath = string.Empty;
        private readonly SoftwareUpdate _existing;

        public SoftwareUpdate Input { get; private set; }
        public string SourceFilePath { get { return _filePath; } }
        public string Reason { get; private set; }
        public string Supplement { get; private set; }

        public SoftwareUpdateWindow()
        {
            InitializeComponent();
            OperationCombo.ItemsSource = SoftwareUpdateOperations.All;
            ResultCombo.ItemsSource = SoftwareUpdateOperations.Results;
            OperationCombo.SelectedItem = SoftwareUpdateOperations.Upgrade;
            ResultCombo.Text = "成功";
            UpdateConditionalFields();
            Loaded += delegate { NameBox.Focus(); };
        }

        /// <summary>§7.6 更正 / 补充已有软件更新记录（原文件/SHA-256 与原始操作人、时间保持不变）。</summary>
        public SoftwareUpdateWindow(SoftwareUpdate existing) : this()
        {
            if (existing == null) return;
            _existing = existing;
            Title = "更正 / 补充软件更新记录";
            NameBox.Text = existing.SoftwareName ?? string.Empty;
            ResultCombo.Text = string.IsNullOrWhiteSpace(existing.Result) ? "成功" : existing.Result;
            OperationCombo.SelectedItem = SoftwareUpdateOperations.IsValid(existing.OperationType) ? existing.OperationType : null;
            OldVerBox.Text = existing.OldVersion ?? string.Empty;
            NewVerBox.Text = existing.NewVersion ?? string.Empty;
            OldModelBox.Text = existing.OldProductModel ?? string.Empty;
            NewModelBox.Text = existing.NewProductModel ?? string.Empty;
            InstallPathBox.Text = existing.InstallPath ?? string.Empty;
            BackupPathBox.Text = existing.BackupPath ?? string.Empty;
            ContentBox.Text = existing.UpdateContent ?? string.Empty;
            RemarkBox.Text = existing.Remark ?? string.Empty;
            // 更新文件在更正时保持原记录不变，不提供替换入口
            FileToggle.Visibility = Visibility.Collapsed;
            FilePanel.Visibility = Visibility.Collapsed;
            // 已有型号/路径值时默认展开，便于核对（空值保持折叠）
            if (!string.IsNullOrEmpty(OldModelBox.Text) || !string.IsNullOrEmpty(NewModelBox.Text)) Expand(ModelToggle, ModelPanel, ModelToggleHint, ModelChevron);
            if (!string.IsNullOrEmpty(InstallPathBox.Text) || !string.IsNullOrEmpty(BackupPathBox.Text)) Expand(PathToggle, PathPanel, PathToggleHint, PathChevron);
            EditExtraPanel.Visibility = Visibility.Visible;
            SaveButton.Content = "保存修改 / 补充";
            UpdateConditionalFields();
            Loaded += delegate { NameBox.Focus(); NameBox.SelectAll(); };
        }

        private void OperationCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateConditionalFields();
        }

        /// <summary>操作类型驱动条件字段：仅安装/升级/降级显示版本变化。</summary>
        private void UpdateConditionalFields()
        {
            if (VersionSection == null) return;
            string op = OperationCombo.SelectedItem as string;
            VersionSection.Visibility = SoftwareUpdateOperations.HasVersionChange(op) ? Visibility.Visible : Visibility.Collapsed;
        }

        private static void Expand(Border toggle, FrameworkElement panel, System.Windows.Controls.TextBlock hint, System.Windows.Shapes.Path chevron)
        {
            panel.Visibility = Visibility.Visible;
            hint.Text = "点击收起";
            chevron.RenderTransform = new RotateTransform(0);
        }

        private static void ToggleFold(Border toggle, FrameworkElement panel, System.Windows.Controls.TextBlock hint, System.Windows.Shapes.Path chevron)
        {
            bool expand = panel.Visibility != Visibility.Visible;
            panel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            hint.Text = expand ? "点击收起" : "点击展开";
            chevron.RenderTransform = new RotateTransform(expand ? 0 : -90);
        }

        private void ModelToggle_Click(object sender, MouseButtonEventArgs e)
        {
            ToggleFold(ModelToggle, ModelPanel, ModelToggleHint, ModelChevron);
            e.Handled = true;
        }

        private void PathToggle_Click(object sender, MouseButtonEventArgs e)
        {
            ToggleFold(PathToggle, PathPanel, PathToggleHint, PathChevron);
            e.Handled = true;
        }

        private void FileToggle_Click(object sender, MouseButtonEventArgs e)
        {
            ToggleFold(FileToggle, FilePanel, FileToggleHint, FileChevron);
            e.Handled = true;
        }

        private void PickFile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "选择更新文件 / 安装包（自动计算 SHA-256）",
                Filter = "所有文件 (*.*)|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog(this) == true) SetFile(dlg.FileName);
        }

        private void SetFile(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                if (!File.Exists(path))
                {
                    Msg.Text = "文件不存在：" + path;
                    return;
                }
                var fi = new FileInfo(path);
                string sha = Sha256Helper.ComputeFile(path);
                _filePath = path;
                FileBox.Text = path;
                FileInfoText.Text = "文件名：" + fi.Name + " ｜ 大小：" + RowFactory.Size(fi.Length) + "\nSHA-256：" + sha;
                Msg.Text = string.Empty;
            }
            catch (Exception ex)
            {
                _filePath = string.Empty;
                FileBox.Text = string.Empty;
                FileInfoText.Text = "未选择文件";
                Msg.Text = "读取文件失败：" + ex.Message;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void ClearFile_Click(object sender, RoutedEventArgs e)
        {
            _filePath = string.Empty;
            FileBox.Text = string.Empty;
            FileInfoText.Text = "未选择文件";
        }

        private void DropZone_DragOver(object sender, DragEventArgs e)
        {
            bool ok = e.Data.GetDataPresent(DataFormats.FileDrop) || e.Data.GetDataPresent(DataFormats.UnicodeText)
                      || e.Data.GetDataPresent(DataFormats.Text);
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        }

        private void DropZone_Drop(object sender, DragEventArgs e)
        {
            e.Handled = true;
            try
            {
                if (e.Data.GetDataPresent(DataFormats.FileDrop))
                {
                    var files = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (files != null && files.Length > 0)
                    {
                        SetFile(files[0]);
                        return;
                    }
                }
                if (e.Data.GetDataPresent(DataFormats.UnicodeText) || e.Data.GetDataPresent(DataFormats.Text))
                {
                    object raw = e.Data.GetDataPresent(DataFormats.UnicodeText)
                        ? e.Data.GetData(DataFormats.UnicodeText)
                        : e.Data.GetData(DataFormats.Text);
                    string text = (Convert.ToString(raw) ?? string.Empty).Trim().Trim('"');
                    if (text.Length > 0 && File.Exists(text)) SetFile(text);
                    else Msg.Text = "拖入的内容不是有效的本地文件路径。";
                }
            }
            catch (Exception ex)
            {
                Msg.Text = "拖拽读取失败：" + ex.Message;
            }
        }

        private static string Clean(string s)
        {
            return (s ?? string.Empty).Trim();
        }

        private void Ok_Click(object sender, RoutedEventArgs e)
        {
            string name = Clean(NameBox.Text);
            if (name.Length == 0)
            {
                Msg.Text = "软件名称不能为空。";
                NameBox.Focus();
                return;
            }
            string op = OperationCombo.SelectedItem as string;
            if (!SoftwareUpdateOperations.IsValid(op))
            {
                Msg.Text = "请选择操作类型（安装 / 升级 / 降级 / 回滚 / 配置变更）。";
                OperationCombo.Focus();
                return;
            }
            string result = Clean(ResultCombo.Text);
            if (result.Length == 0) result = "成功";
            bool hasVersion = SoftwareUpdateOperations.HasVersionChange(op);
            string oldVer = hasVersion ? Clean(OldVerBox.Text) : string.Empty;
            string newVer = hasVersion ? Clean(NewVerBox.Text) : string.Empty;
            string sup = Clean(SupplementBox.Text);
            string rs = Clean(ReasonBox.Text);
            if (_existing != null)
            {
                bool same = name == (_existing.SoftwareName ?? string.Empty).Trim()
                    && op == SoftwareUpdateOperations.Display(_existing.OperationType)
                    && oldVer == (_existing.OldVersion ?? string.Empty).Trim()
                    && newVer == (_existing.NewVersion ?? string.Empty).Trim()
                    && Clean(OldModelBox.Text) == (_existing.OldProductModel ?? string.Empty).Trim()
                    && Clean(NewModelBox.Text) == (_existing.NewProductModel ?? string.Empty).Trim()
                    && Clean(InstallPathBox.Text) == (_existing.InstallPath ?? string.Empty).Trim()
                    && Clean(BackupPathBox.Text) == (_existing.BackupPath ?? string.Empty).Trim()
                    && Clean(ContentBox.Text) == (_existing.UpdateContent ?? string.Empty).Trim()
                    && Clean(RemarkBox.Text) == (_existing.Remark ?? string.Empty).Trim()
                    && result == (_existing.Result ?? string.Empty).Trim();
                if (same && sup.Length == 0)
                {
                    Msg.Text = "未修改任何字段，请填写补充说明后再保存。";
                    SupplementBox.Focus();
                    return;
                }
            }
            Input = new SoftwareUpdate
            {
                SoftwareName = name,
                OperationType = op,
                OldVersion = oldVer,
                NewVersion = newVer,
                OldProductModel = Clean(OldModelBox.Text),
                NewProductModel = Clean(NewModelBox.Text),
                UpdateContent = Clean(ContentBox.Text),
                InstallPath = Clean(InstallPathBox.Text),
                BackupPath = Clean(BackupPathBox.Text),
                Result = result,
                Remark = Clean(RemarkBox.Text),
                SourceFilePath = _filePath
            };
            Reason = rs;
            Supplement = sup;
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
