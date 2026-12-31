using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.ViewModels
{
    /// <summary>实体 → 界面行模型（本地时间显示、中文状态、标记与颜色）。</summary>
    public static class RowFactory
    {
        /// <summary>可空布尔的标准清单标签：是 / 否 / 未指定。</summary>
        public static string TriText(bool? value)
        {
            if (!value.HasValue) return "未指定";
            return value.Value ? "是" : "否";
        }

        public static string UserName(Dictionary<string, User> users, string userId)
        {
            User u;
            return userId != null && users.TryGetValue(userId, out u) ? u.Name : string.Empty;
        }

        public static string UserWithNo(Dictionary<string, User> users, string userId)
        {
            User u;
            return userId != null && users.TryGetValue(userId, out u) ? u.Name + "（" + u.EmployeeNo + "）" : string.Empty;
        }

        public static string LocalTime(string utc)
        {
            return TimeText.ToLocalDisplay(utc);
        }

        public static string Size(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.00") + " MB";
        }

        public static string Flags(bool backfill, bool anomaly)
        {
            var parts = new List<string>();
            if (backfill) parts.Add("补录");
            if (anomaly) parts.Add("时间异常");
            return string.Join("、", parts);
        }

        public static string DescribeEdit(string oldJson, string newJson)
        {
            try
            {
                var oldMap = JsonHelper.DeserializeDict(oldJson);
                var newMap = JsonHelper.DeserializeDict(newJson);
                var parts = new List<string>();
                foreach (var k in newMap.Keys)
                {
                    string o = oldMap.ContainsKey(k) && oldMap[k] != null ? Convert.ToString(oldMap[k]) : string.Empty;
                    string n = newMap[k] != null ? Convert.ToString(newMap[k]) : string.Empty;
                    parts.Add(k + ": " + o + " → " + n);
                }
                return string.Join("；", parts);
            }
            catch
            {
                return string.Empty;
            }
        }

        public static TaskRow TaskRow(CommissioningTask t, Dictionary<string, User> users, int activeCount)
        {
            bool archived = t.IsArchived || !string.IsNullOrEmpty(t.ArchiveNo);
            return new TaskRow
            {
                TaskId = t.TaskId,
                TaskNo = t.TaskNo,
                TaskName = t.TaskName,
                VersionText = string.IsNullOrEmpty(t.ListVersion) ? "—" : t.ListVersion,
                EquipmentText = t.Equipment,
                StatusText = archived ? "已归档" : "执行中",
                StatusFg = archived ? UiBrushes.DraftFg : UiBrushes.Accent,
                StatusBg = archived ? UiBrushes.DraftBg : UiBrushes.DraftBg,
                CreatedByText = UserName(users, t.CreatedBy),
                CreatedAtText = LocalTime(t.CreatedAtUtc),
                ActiveCountText = activeCount.ToString(),
                ArchiveNo = t.ArchiveNo ?? string.Empty
            };
        }

        public static ItemRow ItemRow(TaskItem it, Dictionary<string, User> users, ItemReview latestReview, bool hasDraft, bool anomaly,
            ItemOrigin origin = null, IList<ItemChangeRecord> changes = null, string currentUserId = null, UserItemStatus userStatus = null,
            bool useUserStatus = false)
        {
            var flags = new List<string>();
            if (hasDraft) flags.Add("草稿");
            if (anomaly) flags.Add("时间异常");
            int changeCount = changes != null ? changes.Count : 0;
            string sourceLabel = it.Source == ItemSources.Manual ? "个人新增" : "Excel 导入";
            bool canModify = it.IsActive && !(it.Source == ItemSources.Manual
                && !string.Equals(it.CreatedBy, currentUserId, StringComparison.OrdinalIgnoreCase));
            // 执行状态与备注按账号隔离：useUserStatus=true 时只显示当前账号本人的记录，未记录就是 null/空，
            // 绝不回退到条目的全局旧字段（否则会显示他人提交的状态）；未启用时保持历史调用方行为。
            string myStatus = useUserStatus ? (userStatus != null ? userStatus.Status : null) : it.CurrentStatus;
            string myRemark = useUserStatus ? (userStatus != null ? (userStatus.Remark ?? string.Empty) : string.Empty) : (it.LastRemark ?? string.Empty);
            string myAtUtc = useUserStatus ? (userStatus != null ? userStatus.AtUtc : null) : it.LastStatusAtUtc;
            string myOperator = useUserStatus ? (userStatus != null ? (currentUserId ?? string.Empty) : string.Empty) : (it.LastOperatorUserId ?? string.Empty);
            return new ItemRow
            {
                TaskItemId = it.TaskItemId,
                CheckCode = it.CheckCode,
                Category = it.Category,
                ItemName = it.ItemName,
                CheckStandard = it.CheckStandard,
                Post = it.Post,
                RequiredText = it.IsRequired ? "是" : "否",
                DefaultCheckText = TriText(it.DefaultCheck),
                DefaultRequiredText = TriText(it.DefaultRequired),
                CategoryText = string.IsNullOrWhiteSpace(it.Category) ? "未分类" : it.Category,
                StatusText = ItemStatus.Display(myStatus),
                UserStatus = myStatus,
                StatusFg = StatusPalette.Foreground(myStatus),
                StatusBg = StatusPalette.Background(myStatus),
                ReviewText = latestReview == null ? "未复核" : ReviewResults.Display(latestReview.ReviewResult),
                ReviewFg = latestReview == null ? UiBrushes.Muted : (latestReview.ReviewResult == ReviewResults.Pass ? UiBrushes.SuccessFg : UiBrushes.DangerFg),
                SourceText = sourceLabel,
                OriginBadgeText = changeCount > 0 ? sourceLabel + " · 已修订" + changeCount : sourceLabel,
                OriginText = ItemContentFormatter.FormatOrigin(origin, users),
                ChangesText = changeCount > 0 ? ItemContentFormatter.FormatChanges(changes, users) : string.Empty,
                ChangeCount = changeCount,
                CanModify = canModify,
                ActiveText = it.IsActive ? "有效" : "已撤销",
                ActiveFg = it.IsActive ? UiBrushes.SuccessFg : UiBrushes.NeutralFg,
                ActiveBg = it.IsActive ? UiBrushes.SuccessBg : UiBrushes.NeutralBg,
                Remark = myRemark,
                OperatorText = UserName(users, myOperator),
                TimeText = LocalTime(myAtUtc),
                VersionText = "v" + it.Version,
                FlagsText = string.Join("、", flags),
                FlagsFg = hasDraft ? (anomaly ? UiBrushes.AnomalyFg : UiBrushes.DraftFg) : UiBrushes.AnomalyFg,
                HasDraft = hasDraft,
                IsActive = it.IsActive,
                Raw = it
            };
        }

        public static EventRow EventRow(ItemEvent ev, Dictionary<string, TaskItem> items, Dictionary<string, User> users)
        {
            TaskItem it;
            items.TryGetValue(ev.TaskItemId, out it);
            string statusChange = string.Empty;
            if (ev.NewStatus != null)
            {
                statusChange = (ev.OldStatus == null ? "未记录" : ItemStatus.Display(ev.OldStatus)) + " → " + ItemStatus.Display(ev.NewStatus);
            }
            string flags = Flags(ev.IsBackfill, ev.IsTimeAnomaly);
            string changeText = ev.EventType == ItemEventTypes.Edit ? DescribeEdit(ev.OldValue, ev.NewValue) : string.Empty;
            string objectText = ((it != null ? it.CheckCode : string.Empty) + " · " + (it != null ? it.ItemName : string.Empty)).Trim(' ', '·');
            string summary = statusChange.Length > 0 ? statusChange : (changeText.Length > 0 ? changeText : (ev.Remark ?? string.Empty));
            var detail = new List<string>();
            detail.Add("事件：" + ItemEventTypes.Display(ev.EventType) + (statusChange.Length > 0 ? " ｜ 状态：" + statusChange : string.Empty));
            if (changeText.Length > 0) detail.Add("修改内容：" + changeText);
            if (!string.IsNullOrEmpty(ev.Remark)) detail.Add("原因 / 备注：" + ev.Remark);
            if (flags.Length > 0) detail.Add("审计标记：" + flags);
            return new EventRow
            {
                TimeText = LocalTime(ev.EventAtUtc),
                Code = it != null ? it.CheckCode : string.Empty,
                Name = it != null ? it.ItemName : string.Empty,
                ObjectText = objectText,
                SummaryText = summary,
                DetailText = string.Join("\n", detail),
                EventText = ItemEventTypes.Display(ev.EventType),
                StatusChangeText = statusChange,
                ChangeText = changeText,
                Remark = ev.Remark,
                OperatorText = UserWithNo(users, ev.OperatorUserId),
                FlagsText = flags,
                FlagsFg = ev.IsTimeAnomaly ? UiBrushes.AnomalyFg : UiBrushes.DraftFg
            };
        }

        public static ReviewRow ReviewRow(ItemReview rv, Dictionary<string, TaskItem> items, Dictionary<string, User> users)
        {
            TaskItem it;
            items.TryGetValue(rv.TaskItemId, out it);
            bool pass = rv.ReviewResult == ReviewResults.Pass;
            return new ReviewRow
            {
                TimeText = LocalTime(rv.ReviewedAtUtc),
                Code = it != null ? it.CheckCode : string.Empty,
                Name = it != null ? it.ItemName : string.Empty,
                ResultText = ReviewResults.Display(rv.ReviewResult),
                ResultFg = pass ? UiBrushes.SuccessFg : UiBrushes.DangerFg,
                ResultBg = pass ? UiBrushes.SuccessBg : UiBrushes.DangerBg,
                Remark = rv.ReviewRemark,
                ReviewerText = UserWithNo(users, rv.ReviewerUserId),
                FlagsText = Flags(rv.IsBackfill, rv.IsTimeAnomaly)
            };
        }

        public static UpdateRow UpdateRow(SoftwareUpdate u, Dictionary<string, User> users, IList<SoftwareUpdateHistory> history = null)
        {
            string file = string.Empty;
            if (!string.IsNullOrEmpty(u.SourceFileName)) file = u.SourceFileName;
            if (u.SourceFileSize > 0) file += "（" + Size(u.SourceFileSize) + "）";
            var flags = new List<string>();
            if (u.IsTimeAnomaly) flags.Add("时间异常");
            int changeCount = history != null ? history.Count : 0;
            if (changeCount > 0) flags.Add("修改/补充" + changeCount);
            return new UpdateRow
            {
                UpdateId = u.UpdateId,
                TimeText = LocalTime(u.OperatedAtUtc),
                SoftwareName = u.SoftwareName,
                OperationText = SoftwareUpdateOperations.Display(u.OperationType),
                VersionText = (string.IsNullOrEmpty(u.OldVersion) && string.IsNullOrEmpty(u.NewVersion))
                    ? "—"
                    : (string.IsNullOrEmpty(u.OldVersion) ? "—" : u.OldVersion) + " → " + (string.IsNullOrEmpty(u.NewVersion) ? "—" : u.NewVersion),
                ModelText = (string.IsNullOrEmpty(u.OldProductModel) && string.IsNullOrEmpty(u.NewProductModel)) ? "—" : (u.OldProductModel ?? "") + " → " + (u.NewProductModel ?? ""),
                InstallPath = u.InstallPath,
                BackupPath = u.BackupPath,
                OperatorText = UserName(users, u.OperatorUserId),
                ResultText = u.Result,
                FileText = file,
                Sha256 = u.SourceFileSha256,
                SourceFilePath = u.SourceFilePath,
                Content = u.UpdateContent,
                Remark = u.Remark,
                ChangeCount = changeCount,
                HistoryText = changeCount > 0 ? SoftwareUpdateHistoryFormatter.FormatAll(history, users) : string.Empty,
                FlagsText = string.Join("、", flags),
                FlagsFg = UiBrushes.AnomalyFg
            };
        }

        public static IssueRow IssueRow(IssueRecord iss, Dictionary<string, TaskItem> items, Dictionary<string, User> users)
        {
            TaskItem linked;
            string link = iss.TaskItemId != null && items.TryGetValue(iss.TaskItemId, out linked)
                ? linked.CheckCode + " " + linked.ItemName
                : "—";
            string statusText; Brush statusFg; Brush statusBg;
            if (iss.IsClosed) { statusText = "已关闭"; statusFg = UiBrushes.SuccessFg; statusBg = UiBrushes.SuccessBg; }
            else if (iss.RetestAtUtc != null) { statusText = "已复测"; statusFg = UiBrushes.Accent; statusBg = UiBrushes.DraftBg; }
            else if (!string.IsNullOrEmpty(iss.Process)) { statusText = "待复测"; statusFg = UiBrushes.WarningFg; statusBg = UiBrushes.WarningBg; }
            else { statusText = "发现"; statusFg = UiBrushes.NeutralFg; statusBg = UiBrushes.NeutralBg; }
            string updateUtc = iss.ClosedAtUtc ?? iss.RetestAtUtc ?? iss.FoundAtUtc;
            return new IssueRow
            {
                IssueId = iss.IssueId,
                StatusText = statusText,
                StatusFg = statusFg,
                StatusBg = statusBg,
                UpdateTimeText = LocalTime(updateUtc),
                Title = iss.Title,
                LinkText = link,
                FoundText = iss.FoundBy + " · " + LocalTime(iss.FoundAtUtc),
                Owner = string.IsNullOrEmpty(iss.Owner) ? "—" : iss.Owner,
                RetestText = iss.RetestAtUtc != null ? iss.RetestResult + "（" + iss.RetestBy + "）" : "未复测",
                ClosedText = iss.IsClosed ? LocalTime(iss.ClosedAtUtc) : "",
                Description = iss.Description,
                Process = iss.Process,
                Raw = iss
            };
        }

        public static IssueLogRow IssueLogRow(IssueLog l, Dictionary<string, User> users)
        {
            return new IssueLogRow
            {
                TimeText = LocalTime(l.AtUtc),
                ActionText = IssueActions.Display(l.Action),
                Detail = l.Detail,
                OperatorText = UserWithNo(users, l.OperatorUserId),
                FlagsText = l.IsTimeAnomaly ? "时间异常" : string.Empty
            };
        }

        public static AttachmentRow AttachmentRow(Attachment a, string fullPath, Dictionary<string, TaskItem> items,
            Dictionary<string, SoftwareUpdate> updates, Dictionary<string, IssueRecord> issues, Dictionary<string, User> users)
        {
            TaskItem it;
            SoftwareUpdate up;
            IssueRecord isr;
            string link = "任务";
            if (a.TaskItemId != null && items.TryGetValue(a.TaskItemId, out it)) link = "检查项 " + it.CheckCode;
            else if (a.UpdateId != null && updates.TryGetValue(a.UpdateId, out up)) link = "软件更新 " + up.SoftwareName;
            else if (a.IssueId != null && issues.TryGetValue(a.IssueId, out isr)) link = "问题 " + isr.Title;

            bool exists = !string.IsNullOrEmpty(fullPath) && File.Exists(fullPath);
            return new AttachmentRow
            {
                AttachmentId = a.AttachmentId,
                FileName = a.FileName,
                ExtText = string.IsNullOrEmpty(a.FileExt) ? string.Empty : a.FileExt.TrimStart('.').ToUpperInvariant(),
                LinkText = link,
                SizeText = Size(a.FileSize),
                TypeSizeText = (string.IsNullOrEmpty(a.FileExt) ? string.Empty : a.FileExt.TrimStart('.').ToUpperInvariant() + " · ") + Size(a.FileSize),
                TimeText = LocalTime(a.AddedAtUtc),
                AddedByText = UserName(users, a.AddedBy),
                Sha256 = a.Sha256,
                RelativePath = a.RelativePath,
                PathText = a.RelativePath,
                StatusText = exists ? "存在" : "缺失",
                StatusFg = exists ? UiBrushes.SuccessFg : UiBrushes.DangerFg,
                StatusBg = exists ? UiBrushes.SuccessBg : UiBrushes.DangerBg,
                Raw = a
            };
        }

        public static BatchRow BatchRow(ImportBatch b, Dictionary<string, User> users)
        {
            return new BatchRow
            {
                TimeText = LocalTime(b.CreatedAtUtc),
                ModeText = ImportModes.Display(b.Mode),
                FileName = b.SourceFileName,
                SizeText = Size(b.SourceFileSize),
                OperatorText = UserName(users, b.OperatorUserId),
                Summary = b.Summary,
                Sha256 = b.SourceFileSha256,
                Note = b.Note,
                FlagsText = b.IsTimeAnomaly ? "时间异常" : string.Empty,
                FlagsFg = UiBrushes.AnomalyFg
            };
        }

        public static ExportRow ExportRow(ReportExport e, string absolutePath, Dictionary<string, User> users, ReportSignature sig = null)
        {
            bool exists = !string.IsNullOrEmpty(absolutePath) && File.Exists(absolutePath);
            string verify = "未校验";
            Brush fg = UiBrushes.Muted;
            if (exists)
            {
                try
                {
                    string actual = Sha256Helper.ComputeFile(absolutePath);
                    if (string.Equals(actual, e.PdfSha256, StringComparison.OrdinalIgnoreCase)) { verify = "校验一致"; fg = UiBrushes.SuccessFg; }
                    else { verify = "哈希不一致"; fg = UiBrushes.DangerFg; }
                }
                catch { verify = "读取失败"; fg = UiBrushes.DangerFg; }
            }
            else { verify = "文件缺失"; fg = UiBrushes.DangerFg; }

            return new ExportRow
            {
                TimeText = LocalTime(e.ExportedAtUtc),
                ArchiveNo = e.ArchiveNo,
                FileName = e.FileName,
                ExporterText = UserName(users, e.ExportedBy),
                SizeText = Size(e.FileSize),
                PdfSha256 = e.PdfSha256,
                ContentSha256 = e.ContentSha256,
                RelativePath = e.RelativePath,
                AbsolutePath = absolutePath,
                VerifyText = verify,
                VerifyFg = fg,
                FlagsText = e.IsTimeAnomaly ? "时间异常" : string.Empty,
                VersionText = e.ReportVersion > 0 ? "R" + e.ReportVersion : "—",
                SignatureText = !string.IsNullOrEmpty(e.SignatureId) ? "已签署" : "未签署",
                SignerText = !string.IsNullOrEmpty(e.SignatureId)
                    ? (sig != null ? sig.SignerName + "（" + sig.SignerEmployeeNo + "）" : "已签署")
                    : "未签署"
            };
        }
    }
}
