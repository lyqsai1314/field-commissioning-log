using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.ViewModels;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// Excel 导入预览与确认：显示解析结果、文件 SHA-256、差异分类（新增/重复/变更/冲突/移除）、
    /// 阻止性错误、待移除条目；新建任务模式可补填任务信息；确认后在单个 SQLite 事务内提交。
    /// </summary>
    public partial class ExcelImportWindow : Window
    {
        private sealed class PreviewVm
        {
            public int RowNo { get; set; }
            public string CheckCode { get; set; }
            public string StatusText { get; set; }
            public Brush StatusFg { get; set; }
            public Brush StatusBg { get; set; }
            public string Post { get; set; }
            public string Category { get; set; }
            public string ItemName { get; set; }
            public string CheckStandard { get; set; }
            public string RequiredText { get; set; }
            public string DefaultCheckText { get; set; }
            public string DefaultRequiredText { get; set; }
            public string DefaultRemark { get; set; }
            public string DiffText { get; set; }
        }

        private sealed class RemovedVm
        {
            public string CheckCode { get; set; }
            public string ItemName { get; set; }
            public string StatusText { get; set; }
        }

        private readonly AppServices _svc;
        private readonly User _user;
        private readonly string _sessionId;
        private readonly string _mode;
        private readonly CommissioningTask _targetTask;
        private ImportPreview _preview;
        private string _filePath;
        private bool _viaExcelCom;

        /// <summary>确认导入成功后的结果。</summary>
        public ImportResult Result { get; private set; }

        public ExcelImportWindow(AppServices svc, User user, string sessionId, string filePath,
            CommissioningTask targetTask, string mode)
        {
            InitializeComponent();
            _svc = svc;
            _user = user;
            _sessionId = sessionId;
            _targetTask = targetTask;
            _mode = mode;
            _filePath = filePath;
            Title = "Excel 导入预览 — " + ImportModes.Display(mode);
            ConfigureModeUi();
            LoadPreview(filePath, false);
        }

        private void ConfigureModeUi()
        {
            ModeTitle.Text = "导入方式：" + ImportModes.Display(_mode);
            if (_mode == ImportModes.NewTask)
            {
                ModeHint.Text = "以新任务导入：文件中的全部有效行写入一个新任务（新任务与条目主键均为自动生成的 UUID；空检查编号已在预览阶段生成临时编号）。";
                TaskInfoPanel.Visibility = Visibility.Visible;
                TargetPanel.Visibility = Visibility.Collapsed;
                AppendConflictsCheck.Visibility = Visibility.Collapsed;
                AppendConflictsHint.Visibility = Visibility.Collapsed;
                VoidManualCheck.Visibility = Visibility.Collapsed;
                VoidManualHint.Visibility = Visibility.Collapsed;
                ConfirmBtn.Content = "确认导入（新建任务）";
            }
            else if (_mode == ImportModes.AppendImport)
            {
                ModeHint.Text = "向当前任务新增导入：与现有有效条目按检查编号比对，仅「新增」行写入；「重复」行跳过；「变更」与「文件内重复」默认跳过，可勾选下方选项作为新条目追加。";
                TaskInfoPanel.Visibility = Visibility.Collapsed;
                TargetPanel.Visibility = Visibility.Visible;
                VoidManualCheck.Visibility = Visibility.Collapsed;
                VoidManualHint.Visibility = Visibility.Collapsed;
                ConfirmBtn.Content = "确认导入（新增导入）";
            }
            else
            {
                ModeHint.Text = "替换当前任务清单：现有有效条目全部置为撤销（is_active=0，保留历史），文件中的行以新 UUID 写入为有效条目；旧条目的历史记录不会关联到新条目。";
                TaskInfoPanel.Visibility = Visibility.Collapsed;
                TargetPanel.Visibility = Visibility.Visible;
                AppendConflictsCheck.Visibility = Visibility.Collapsed;
                AppendConflictsHint.Visibility = Visibility.Collapsed;
                ConfirmBtn.Content = "确认替换清单";
            }

            if (_targetTask != null && _mode != ImportModes.NewTask)
            {
                TargetText.Text = "任务：" + _targetTask.TaskNo + " ｜ " + _targetTask.TaskName
                                  + (string.IsNullOrEmpty(_targetTask.Equipment) ? "" : " ｜ 设备：" + _targetTask.Equipment);
            }
        }

        private void ShowParseError(string filePath, string message, string hint = null)
        {
            FileInfoText.Text = "无法读取文件：" + Path.GetFileName(filePath);
            FileInfoText.ToolTip = filePath;
            ConfirmBtn.IsEnabled = false;
            ErrorPanel.Visibility = Visibility.Visible;
            ErrorsText.Text = message + "\n提示：" + (hint ??
                "如该文件受公司加密系统保护，请点击上方「用 Excel 只读打开（公司加密文档）」（需要当前 Windows 用户已授权的 Excel 正常打开该文件）。本程序不绕过任何 DRM/权限，不执行宏、不刷新外部链接、不修改原文件。");
        }

        private void UseExcelCom_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_filePath)) return;
            LoadPreview(_filePath, true);
        }

        private void LoadPreview(string filePath, bool viaExcelCom)
        {
            _filePath = filePath;
            _viaExcelCom = viaExcelCom;
            ErrorPanel.Visibility = Visibility.Collapsed;
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                _preview = viaExcelCom ? _svc.ExcelImport.ParseFileWithExcelCom(filePath) : _svc.ExcelImport.ParseFile(filePath);
            }
            catch (ExcelComException ex)
            {
                Mouse.OverrideCursor = null;
                LogService.Error("Excel COM 读取失败（" + ex.Kind + "）", ex);
                _preview = null;
                ShowParseError(filePath, "Excel COM 读取失败：" + ex.Message, "请确认本机已安装并激活 Microsoft Excel，当前 Windows 用户有权在 Excel 中正常打开该文件；本程序不绕过任何权限或加密策略，不执行宏、不刷新外部链接。");
                return;
            }
            catch (Exception ex)
            {
                Mouse.OverrideCursor = null;
                LogService.Error("Excel 解析失败", ex);
                _preview = null;
                ShowParseError(filePath, "普通 XLSX 解析失败：" + ex.Message,
                    "如该文件受公司加密系统保护（普通解析无法直接读取），请点击上方「用 Excel 只读打开（公司加密文档）」；普通密码保护文件请先在 Excel 中另存为未加密 .xlsx。本程序不读取宏、不解析外部链接。");
                return;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }

            var p = _preview;
            IList<TaskItem> active = _mode == ImportModes.NewTask
                ? new List<TaskItem>()
                : _svc.Tasks.ListItems(_targetTask.TaskId).Where(i => i.IsActive).ToList();
            try
            {
                _svc.ExcelImport.Analyze(p, active, _mode);
            }
            catch (Exception ex)
            {
                LogService.Error("导入差异分析失败", ex);
                ShowParseError(filePath, "差异分析失败：" + ex.Message);
                return;
            }

            string kindText = p.SourceKind == ExcelImportService.SourceStandard ? "标准模板（任务信息 + 检查清单）"
                : p.SourceKind == ExcelImportService.SourceReference ? "参考清单（单表，自动识别检测大类 / 检查细分）"
                : "未知格式";
            FileInfoText.Text = "文件：" + p.FileName + "（" + RowFactory.Size(p.FileSize) + "） ｜ " + kindText
                                + (string.IsNullOrEmpty(p.TemplateVersion) ? "" : " · 模板版本 " + p.TemplateVersion)
                                + " ｜ 工作表：" + string.Join("、", p.SheetNames)
                                + (p.SourceChannel == ExcelImportService.SourceChannelExcelCom ? " ｜ 读取通道：Excel COM 只读（当前授权 Excel 解密）" : " ｜ 读取通道：普通 XLSX");
            FileInfoText.ToolTip = p.FileName + "\n" + filePath;

            // 任务信息
            var ti = p.TaskInfo ?? new TaskInfoDraft();
            TxtTaskNo.Text = ti.TaskNo ?? string.Empty;
            TxtTaskName.Text = ti.TaskName ?? string.Empty;
            TxtProject.Text = ti.ProjectName ?? string.Empty;
            TxtEquipment.Text = ti.Equipment ?? string.Empty;
            TxtProductModel.Text = ti.ProductModel ?? string.Empty;
            TxtTaskType.Text = ti.TaskType ?? string.Empty;
            TxtListVersion.Text = ti.ListVersion ?? string.Empty;
            TxtDept.Text = ti.Department ?? string.Empty;
            TxtTaskRemark.Text = ti.Remark ?? string.Empty;
            if (_mode == ImportModes.NewTask)
            {
                // 编号自动预填（可改）：参考清单没给编号时按日期生成建议编号
                if (Clean(TxtTaskNo.Text).Length == 0) TxtTaskNo.Text = SuggestTaskNo();
                // 补充信息里有值时自动展开，避免用户以为信息丢了
                bool hasExtra = Clean(TxtEquipment.Text).Length > 0 || Clean(TxtProductModel.Text).Length > 0
                    || Clean(TxtTaskType.Text).Length > 0 || Clean(TxtListVersion.Text).Length > 0
                    || Clean(TxtDept.Text).Length > 0 || Clean(TxtTaskRemark.Text).Length > 0;
                if (hasExtra) ExpandTaskExtra(true);
                TaskInfoHint.Text = p.TaskInfoFromFile
                    ? "已从文件「任务信息」工作表读取，可按需修改；这里确认的值将写入新任务。"
                    : "已自动生成任务编号，可直接修改；确认任务名称后即可导入。";
            }
            else
            {
                SourceInfoText.Text = p.TaskInfoFromFile
                    ? "文件内任务信息：" + ti.TaskNo + " ｜ " + ti.TaskName + (string.IsNullOrEmpty(ti.ListVersion) ? "" : " ｜ 清单版本 " + ti.ListVersion) + "（以目标任务为准，不改任务基本信息；仅替换清单时按文件清单版本更新）"
                    : "参考清单不含任务信息；追加导入 / 替换清单均以左侧选中的目标任务为准。";
            }

            // 选项提示
            int conflictRows = p.CountChanged + p.CountInFileDuplicate;
            AppendConflictsCheck.IsEnabled = conflictRows > 0;
            AppendConflictsHint.Text = conflictRows > 0
                ? "文件内「变更」与「文件内重复」共 " + conflictRows + " 行：默认跳过不写入；勾选后这些行也作为新条目追加（旧条目保持不变）。"
                : "文件内没有「变更」或「文件内重复」冲突行。";
            int manualCount = active.Count(i => i.Source == ItemSources.Manual);
            int excelCount = active.Count(i => i.Source == ItemSources.Excel);
            VoidManualCheck.IsEnabled = manualCount > 0;
            VoidManualHint.Text = manualCount > 0
                ? "当前有效条目：Excel 导入 " + excelCount + " 条（替换时全部撤销），手动新增 " + manualCount + " 条（默认保留；勾选后一并撤销，历史保留）。"
                : "当前有效条目：Excel 导入 " + excelCount + " 条（替换时全部撤销）；没有手动新增的有效条目。";

            // 预览行
            var vms = new List<PreviewVm>();
            foreach (var r in p.Rows)
            {
                Brush fg, bg;
                string cls;
                switch (r.Classification)
                {
                    case "New": cls = "新增"; fg = UiBrushes.DraftFg; bg = UiBrushes.DraftBg; break;
                    case "Duplicate": cls = "重复"; fg = UiBrushes.NeutralFg; bg = UiBrushes.NeutralBg; break;
                    case "Changed": cls = "变更"; fg = UiBrushes.WarningFg; bg = UiBrushes.WarningBg; break;
                    case "InFileDuplicate": cls = "文件内重复"; fg = UiBrushes.DangerFg; bg = UiBrushes.DangerBg; break;
                    default: cls = "—"; fg = UiBrushes.Muted; bg = UiBrushes.MutedBg; break;
                }
                vms.Add(new PreviewVm
                {
                    RowNo = r.ExcelRow,
                    CheckCode = r.CheckCode,
                    StatusText = cls,
                    StatusFg = fg,
                    StatusBg = bg,
                    Post = r.Post,
                    Category = r.Category,
                    ItemName = r.ItemName,
                    CheckStandard = r.CheckStandard,
                    RequiredText = r.IsRequired ? "是" : "否",
                    DefaultCheckText = RowFactory.TriText(r.DefaultCheck),
                    DefaultRequiredText = RowFactory.TriText(r.DefaultRequired),
                    DefaultRemark = r.DefaultRemark,
                    DiffText = r.DiffFields != null && r.DiffFields.Count > 0 ? string.Join("、", r.DiffFields) : string.Empty
                });
            }
            PreviewGrid.ItemsSource = vms;

            // 待移除（替换清单）
            if (p.Removed.Count > 0)
            {
                RemovedPanel.Visibility = Visibility.Visible;
                RemovedTitle.Text = "待撤销的现有 Excel 条目（" + p.Removed.Count + " 条）：撤销后保留全部历史，新条目使用新的 UUID，不与旧条目历史关联。";
                RemovedGrid.ItemsSource = p.Removed.Select(x => new RemovedVm
                {
                    CheckCode = x.CheckCode,
                    ItemName = x.ItemName,
                    StatusText = ItemStatus.Display(x.CurrentStatus)
                }).ToList();
            }
            else
            {
                RemovedPanel.Visibility = Visibility.Collapsed;
            }

            // 汇总徽标
            SummaryPanel.Children.Clear();
            AddBadge("有效行 " + p.ValidRows, UiBrushes.Text, UiBrushes.MutedBg);
            AddBadge("新增 " + p.CountNew, UiBrushes.DraftFg, UiBrushes.DraftBg);
            AddBadge("重复 " + p.CountDuplicate, UiBrushes.NeutralFg, UiBrushes.NeutralBg);
            AddBadge("变更 " + p.CountChanged, UiBrushes.WarningFg, UiBrushes.WarningBg);
            AddBadge("文件内重复 " + p.CountInFileDuplicate, UiBrushes.DangerFg, UiBrushes.DangerBg);
            if (_mode == ImportModes.ReplaceList) AddBadge("待撤销 " + p.CountRemoved, UiBrushes.NeutralFg, UiBrushes.NeutralBg);
            AddBadge("临时编号 " + p.CountTempCodes, UiBrushes.AnomalyFg, UiBrushes.AnomalyBg);
            if (p.SkippedEmptyRows > 0) AddBadge("跳过空行 " + p.SkippedEmptyRows, UiBrushes.Muted, UiBrushes.MutedBg);
            if (p.HasBlockingErrors) AddBadge("阻止性错误 " + p.Errors.Count, UiBrushes.DangerFg, UiBrushes.DangerBg);
            else AddBadge("校验通过", UiBrushes.SuccessFg, UiBrushes.SuccessBg);

            // 阻止性错误
            if (p.HasBlockingErrors)
            {
                ErrorPanel.Visibility = Visibility.Visible;
                const int maxShow = 40;
                var lines = p.Errors.Take(maxShow).Select(e => "· " + e.Describe()).ToList();
                if (p.Errors.Count > maxShow) lines.Add("…… 另有 " + (p.Errors.Count - maxShow) + " 项错误未显示");
                ErrorsText.Text = "存在 " + p.Errors.Count + " 项阻止性错误，无法提交导入（请修正 Excel 后重新打开）：\n" + string.Join("\n", lines);
                ConfirmBtn.IsEnabled = false;
            }
            else
            {
                ErrorPanel.Visibility = Visibility.Collapsed;
                ConfirmBtn.IsEnabled = p.SourceKind != ExcelImportService.SourceUnknown && p.Rows.Count > 0;
            }

            // 警告与冲突明细
            if (p.Warnings.Count > 0)
            {
                WarnPanel.Visibility = Visibility.Visible;
                WarnText.Text = "提示：" + string.Join("；", p.Warnings.Take(12)) + (p.Warnings.Count > 12 ? "……" : "");
            }
            else
            {
                WarnPanel.Visibility = Visibility.Collapsed;
            }
            if (p.ConflictSummaries.Count > 0)
            {
                ConflictPanel.Visibility = Visibility.Visible;
                const int maxShow = 20;
                var lines = p.ConflictSummaries.Take(maxShow).Select(s => "· " + s).ToList();
                if (p.ConflictSummaries.Count > maxShow) lines.Add("…… 另有 " + (p.ConflictSummaries.Count - maxShow) + " 条冲突说明未显示");
                ConflictText.Text = "冲突 / 差异明细（" + p.ConflictSummaries.Count + " 条）：\n" + string.Join("\n", lines);
            }
            else
            {
                ConflictPanel.Visibility = Visibility.Collapsed;
            }

            if (!p.HasBlockingErrors && _mode == ImportModes.NewTask
                && ((TxtTaskNo.Text ?? "").Trim().Length == 0 || (TxtTaskName.Text ?? "").Trim().Length == 0))
            {
                Msg.Text = "请确认任务编号与任务名称（带 * 为必填）。";
            }
        }

        private void TaskExtraToggle_Click(object sender, MouseButtonEventArgs e)
        {
            ExpandTaskExtra(TaskExtraPanel.Visibility != Visibility.Visible);
            e.Handled = true;
        }

        private void ExpandTaskExtra(bool expand)
        {
            TaskExtraPanel.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
            TaskExtraHint.Text = expand ? "点击收起" : "点击展开";
            TaskExtraChevron.RenderTransform = new RotateTransform(expand ? 0 : -90);
        }

        /// <summary>生成建议任务编号：T + 当天日期 + 顺序号（已存在同前缀编号时顺延；用户可自行修改）。</summary>
        private string SuggestTaskNo()
        {
            string prefix = "T" + DateTime.Now.ToString("yyyyMMdd");
            try
            {
                int max = 0;
                foreach (var t in _svc.Tasks.ListTasks())
                {
                    string no = t.TaskNo ?? string.Empty;
                    if (!no.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                    int n;
                    if (int.TryParse(no.Substring(prefix.Length).TrimStart('-'), out n) && n > max) max = n;
                }
                return prefix + "-" + (max + 1).ToString("00");
            }
            catch (Exception ex)
            {
                LogService.Error("生成建议任务编号失败", ex);
                return prefix + "-01";
            }
        }

        private void AddBadge(string text, Brush fg, Brush bg)        {
            var tb = new TextBlock { Text = text, Foreground = fg, FontSize = 12 };
            var border = new Border
            {
                Background = bg,
                CornerRadius = new CornerRadius(2),
                Padding = new Thickness(8, 3, 8, 3),
                Margin = new Thickness(0, 0, 6, 4),
                Child = tb
            };
            SummaryPanel.Children.Add(border);
        }

        private static string Clean(string s)
        {
            return (s ?? string.Empty).Trim();
        }

        private void Confirm_Click(object sender, RoutedEventArgs e)
        {
            if (_preview == null || _preview.HasBlockingErrors) return;
            var options = new ImportOptions
            {
                Mode = _mode,
                Note = Clean(TxtNote.Text),
                AppendConflictsAsNew = _mode == ImportModes.AppendImport && AppendConflictsCheck.IsChecked == true,
                VoidManualItemsOnReplace = _mode == ImportModes.ReplaceList && VoidManualCheck.IsChecked == true
            };

            string targetTaskId = null;
            if (_mode == ImportModes.NewTask)
            {
                string no = Clean(TxtTaskNo.Text);
                string name = Clean(TxtTaskName.Text);
                if (no.Length == 0) { Msg.Text = "任务编号不能为空。"; TxtTaskNo.Focus(); return; }
                if (name.Length == 0) { Msg.Text = "任务名称不能为空。"; TxtTaskName.Focus(); return; }
                options.TaskInfoOverride = new TaskInfoDraft
                {
                    TaskNo = no,
                    TaskName = name,
                    ProjectName = Clean(TxtProject.Text),
                    Equipment = Clean(TxtEquipment.Text),
                    OldProductModel = string.Empty,
                    NewProductModel = Clean(TxtProductModel.Text),
                    TaskType = Clean(TxtTaskType.Text),
                    ListVersion = Clean(TxtListVersion.Text),
                    Department = Clean(TxtDept.Text),
                    Remark = Clean(TxtTaskRemark.Text)
                };
                try
                {
                    var existing = _svc.Tasks.ListTasks().FirstOrDefault(t => string.Equals(t.TaskNo, no, StringComparison.OrdinalIgnoreCase));
                    if (existing != null)
                    {
                        if (!DialogService.Confirm(this, "重复的任务编号",
                            "任务编号 " + no + " 已存在（" + existing.TaskName + "）。\n\n继续将以同一编号新建另一个任务（不会覆盖已有任务）。确定继续吗？", "继续导入", "取消", true)) return;
                    }
                }
                catch (Exception ex)
                {
                    LogService.Error("检查任务编号失败", ex);
                }
            }
            else
            {
                if (_targetTask == null) { Msg.Text = "未指定目标任务。"; return; }
                targetTaskId = _targetTask.TaskId;
            }

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                Result = _svc.Import.Commit(_preview, options, _user, _sessionId, targetTaskId);
                DialogResult = true;
            }
            catch (Exception ex)
            {
                LogService.Error("导入提交失败", ex);
                Msg.Text = "导入失败（已完整回滚，未写入任何数据）：" + ex.Message;
                DialogService.Error(this, "导入失败", "导入失败：\n" + ex.Message + "\n\n本次导入已在同一事务中完整回滚，数据未发生部分写入。");
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void Cancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
