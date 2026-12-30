using System;
using System.IO;
using System.Windows;
using System.Windows.Input;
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

        public SoftwareUpdate Input { get; private set; }
        public string SourceFilePath { get { return _filePath; } }

        public SoftwareUpdateWindow()
        {
            InitializeComponent();
            ResultBox.Text = "成功";
            Loaded += delegate { NameBox.Focus(); };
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
            string result = Clean(ResultBox.Text);
            Input = new SoftwareUpdate
            {
                SoftwareName = name,
                OldVersion = Clean(OldVerBox.Text),
                NewVersion = Clean(NewVerBox.Text),
                OldProductModel = Clean(OldModelBox.Text),
                NewProductModel = Clean(NewModelBox.Text),
                UpdateContent = Clean(ContentBox.Text),
                InstallPath = Clean(InstallPathBox.Text),
                BackupPath = Clean(BackupPathBox.Text),
                Result = result.Length == 0 ? "成功" : result,
                Remark = Clean(RemarkBox.Text),
                SourceFilePath = _filePath
            };
            DialogResult = true;
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
