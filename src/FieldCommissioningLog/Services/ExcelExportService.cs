using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// XLSX 导出（P1，辅助复用与统计，不替代正式归档 PDF）：
    ///  A. 导出当前清单/模板：任务信息 + 当前有效检查清单，可由部门修改后再次导入；
    ///  B. 导出执行明细：任务信息 + 检查条目 + 当前状态 + 备注 + 完整状态变更历史 + 复核记录 + 导入批次。
    /// </summary>
    public sealed class ExcelExportService
    {
        public const string TemplateVersion = "1.0";

        private readonly Db _db;
        private readonly TimeService _time;

        public ExcelExportService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        public string ExportTemplateXlsx(string taskId, User exporter, string outputPath)
        {
            CommissioningTask task = null;
            List<TaskItem> items = new List<TaskItem>();
            _db.Read(conn =>
            {
                task = TaskRepository.GetById(conn, null, taskId);
                if (task == null) throw new InvalidOperationException("任务不存在。");
                items = ItemRepository.ListByTask(conn, null, taskId).Where(i => i.IsActive).OrderBy(i => i.SortOrder).ToList();
                return 0;
            });

            using (var wb = new XLWorkbook())
            {
                var info = wb.AddWorksheet("任务信息");
                info.Cell(1, 1).Value = "字段";
                info.Cell(1, 2).Value = "内容";
                StyleHeader(info, 1, 2);

                var fields = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("任务编号", task.TaskNo),
                    new KeyValuePair<string, string>("任务名称", task.TaskName),
                    new KeyValuePair<string, string>("项目", task.ProjectName),
                    new KeyValuePair<string, string>("设备 / 机台", task.Equipment),
                    new KeyValuePair<string, string>("产品型号", task.ProductModelText),
                    new KeyValuePair<string, string>("任务类型", task.TaskType),
                    new KeyValuePair<string, string>("清单版本", task.ListVersion),
                    new KeyValuePair<string, string>("部门", task.Department),
                    new KeyValuePair<string, string>("备注", task.Remark)
                };
                int r = 2;
                foreach (var kv in fields)
                {
                    info.Cell(r, 1).Value = kv.Key;
                    info.Cell(r, 2).Value = kv.Value ?? string.Empty;
                    info.Cell(r, 1).Style.Font.Bold = true;
                    r++;
                }
                info.Column(1).Width = 16;
                info.Column(2).Width = 60;

                var list = wb.AddWorksheet("检查清单");
                string[] headers = { "检查编号", "岗位", "分类", "检查项目", "检查标准", "是否必做", "排序", "默认备注" };
                WriteHeader(list, 1, headers);
                int row = 2;
                foreach (var it in items)
                {
                    list.Cell(row, 1).Value = it.CheckCode;
                    list.Cell(row, 2).Value = it.Post;
                    list.Cell(row, 3).Value = it.Category;
                    list.Cell(row, 4).Value = it.ItemName;
                    list.Cell(row, 5).Value = it.CheckStandard;
                    list.Cell(row, 6).Value = it.IsRequired ? "是" : "否";
                    list.Cell(row, 7).Value = it.SortOrder;
                    list.Cell(row, 8).Value = it.DefaultRemark;
                    row++;
                }
                SetWidths(list, new[] { 14.0, 12.0, 16.0, 46.0, 40.0, 10.0, 8.0, 30.0 });
                if (items.Count > 0) list.Range(1, 1, row - 1, headers.Length).SetAutoFilter();
                list.SheetView.FreezeRows(1);

                var now = _time.PeekNow();
                var note = wb.AddWorksheet("说明");
                note.Cell(1, 1).Value = "字段";
                note.Cell(1, 2).Value = "内容";
                StyleHeader(note, 1, 2);
                note.Cell(2, 1).Value = "TemplateVersion";
                note.Cell(2, 2).Value = TemplateVersion;
                note.Cell(3, 1).Value = "说明";
                note.Cell(3, 2).Value = "本文件由 现场调试台账 V1.0 导出，可修改后再次导入（标准模板：任务信息 + 检查清单）。";
                note.Cell(4, 1).Value = "来源任务编号";
                note.Cell(4, 2).Value = task.TaskNo;
                note.Cell(5, 1).Value = "导出人";
                note.Cell(5, 2).Value = exporter != null ? exporter.Name + "（" + exporter.EmployeeNo + "）" : string.Empty;
                note.Cell(6, 1).Value = "导出时间";
                note.Cell(6, 2).Value = TimeText.ToLocalDisplay(now.UtcNow);
                note.Column(1).Width = 18;
                note.Column(2).Width = 90;

                SaveAtomic(wb, outputPath);
            }
            return outputPath;
        }

        public string ExportExecutionDetailXlsx(string taskId, User exporter, string outputPath)
        {
            CommissioningTask task = null;
            List<TaskItem> items = new List<TaskItem>();
            List<ItemEvent> events = new List<ItemEvent>();
            List<ItemReview> reviews = new List<ItemReview>();
            List<ImportBatch> batches = new List<ImportBatch>();
            Dictionary<string, User> users = new Dictionary<string, User>();
            List<ItemChangeRecord> changes = new List<ItemChangeRecord>();
            _db.Read(conn =>
            {
                task = TaskRepository.GetById(conn, null, taskId);
                if (task == null) throw new InvalidOperationException("任务不存在。");
                items = ItemRepository.ListByTask(conn, null, taskId);
                events = EventRepository.ListByTask(conn, null, taskId);
                reviews = ReviewRepository.ListByTask(conn, null, taskId);
                batches = ImportBatchRepository.ListByTask(conn, null, taskId);
                changes = ItemChangeRepository.ListByTask(conn, null, taskId);
                users = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
                foreach (var u in UserRepository.ListAll(conn, null)) users[u.UserId] = u;
                return 0;
            });

            // 内容两层模型：检查明细呈现导出人有效内容（导入来源只读 + 本人修订）；
            // 个人变更记录表仍列出全部账号的记录，保证他人修订可追溯。
            if (exporter != null)
            {
                var effMap = ItemContentResolver.ResolveAll(items, changes, exporter.UserId);
                items = items.Select(i => effMap[i.TaskItemId]).ToList();
            }

            var itemMap = items.ToDictionary(i => i.TaskItemId, i => i);
            var changesByItem = new Dictionary<string, List<ItemChangeRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var ch in changes)
            {
                List<ItemChangeRecord> list;
                if (!changesByItem.TryGetValue(ch.TaskItemId, out list)) { list = new List<ItemChangeRecord>(); changesByItem[ch.TaskItemId] = list; }
                list.Add(ch);
            }
            var now = _time.PeekNow();

            using (var wb = new XLWorkbook())
            {
                // 1) 任务信息
                var info = wb.AddWorksheet("任务信息");
                WriteHeader(info, 1, "字段", "内容");
                var fields = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("任务编号", task.TaskNo),
                    new KeyValuePair<string, string>("任务名称", task.TaskName),
                    new KeyValuePair<string, string>("项目", task.ProjectName),
                    new KeyValuePair<string, string>("设备 / 机台", task.Equipment),
                    new KeyValuePair<string, string>("产品型号", task.ProductModelText),
                    new KeyValuePair<string, string>("任务类型", task.TaskType),
                    new KeyValuePair<string, string>("清单版本", task.ListVersion),
                    new KeyValuePair<string, string>("部门", task.Department),
                    new KeyValuePair<string, string>("备注", task.Remark),
                    new KeyValuePair<string, string>("任务创建时间", TimeText.ToLocalDisplay(task.CreatedAtUtc)),
                    new KeyValuePair<string, string>("导出人", exporter != null ? exporter.Name + "（" + exporter.EmployeeNo + "）" : string.Empty),
                    new KeyValuePair<string, string>("导出时间", TimeText.ToLocalDisplay(now.UtcNow)),
                    new KeyValuePair<string, string>("执行记录范围", "导出人本人（" + (exporter != null ? exporter.Name : string.Empty) + "）的状态与备注；清单与标准为任务共享内容。"),
                    new KeyValuePair<string, string>("说明", "本文件为执行明细（辅助筛选/统计），不替代完整任务 PDF 报告。")
                };
                int r = 2;
                foreach (var kv in fields)
                {
                    info.Cell(r, 1).Value = kv.Key;
                    info.Cell(r, 2).Value = kv.Value ?? string.Empty;
                    info.Cell(r, 1).Style.Font.Bold = true;
                    r++;
                }
                info.Column(1).Width = 18;
                info.Column(2).Width = 70;

                // 2) 检查明细
                var detail = wb.AddWorksheet("检查明细");
                string[] dHeaders = { "检查编号", "分类", "岗位", "检查项目", "检查标准", "是否必做", "排序", "当前状态", "备注", "最近复核", "来源", "是否有效", "版本", "条目UUID", "最后操作人", "最后操作时间", "来源基线（导入原文 / 个人新增初始值）", "个人变更/补充记录" };
                WriteHeader(detail, 1, dHeaders);
                int row = 2;
                var latestReview = new Dictionary<string, ItemReview>(StringComparer.OrdinalIgnoreCase);
                foreach (var rv in reviews) latestReview[rv.TaskItemId] = rv; // 列表按插入顺序，后者覆盖前者 = 最近一次
                var myStatuses = UserStatusResolver.Latest(events, exporter != null ? exporter.UserId : null, items);
                foreach (var it in items)
                {
                    detail.Cell(row, 1).Value = it.CheckCode;
                    detail.Cell(row, 2).Value = it.Category;
                    detail.Cell(row, 3).Value = it.Post;
                    detail.Cell(row, 4).Value = it.ItemName;
                    detail.Cell(row, 5).Value = it.CheckStandard;
                    detail.Cell(row, 6).Value = it.IsRequired ? "是" : "否";
                    detail.Cell(row, 7).Value = it.SortOrder;
                    UserItemStatus mine;
                    myStatuses.TryGetValue(it.TaskItemId, out mine);
                    detail.Cell(row, 8).Value = ItemStatus.Display(mine != null ? mine.Status : null);
                    detail.Cell(row, 9).Value = mine != null ? mine.Remark : string.Empty;
                    ItemReview rv;
                    detail.Cell(row, 10).Value = latestReview.TryGetValue(it.TaskItemId, out rv) ? ReviewResults.Display(rv.ReviewResult) : "未复核";
                    detail.Cell(row, 11).Value = ItemSources.Display(it.Source);
                    detail.Cell(row, 12).Value = it.IsActive ? "有效" : "已撤销";
                    detail.Cell(row, 13).Value = it.Version;
                    detail.Cell(row, 14).Value = it.TaskItemId;
                    detail.Cell(row, 15).Value = mine != null ? UserDisplay(users, exporter.UserId) : string.Empty;
                    detail.Cell(row, 16).Value = mine != null && !string.IsNullOrEmpty(mine.AtUtc) ? TimeText.ToLocalDisplay(mine.AtUtc) : string.Empty;
                    detail.Cell(row, 17).Value = ItemContentFormatter.FormatOrigin(ItemOrigin.Parse(it.OriginJson), users);
                    List<ItemChangeRecord> itemCh;
                    changesByItem.TryGetValue(it.TaskItemId, out itemCh);
                    detail.Cell(row, 18).Value = itemCh != null && itemCh.Count > 0 ? ItemContentFormatter.FormatChanges(itemCh, users) : "无个人变更/补充记录";
                    row++;
                }
                SetWidths(detail, new[] { 13.0, 16.0, 10.0, 42.0, 36.0, 9.0, 6.0, 10.0, 30.0, 10.0, 12.0, 9.0, 6.0, 38.0, 12.0, 20.0, 70.0, 70.0 });
                if (items.Count > 0) detail.Range(1, 1, row - 1, dHeaders.Length).SetAutoFilter();
                detail.SheetView.FreezeRows(1);

                // 3) 状态变更历史
                var hist = wb.AddWorksheet("状态变更历史");
                string[] hHeaders = { "时间", "检查编号", "检查项目", "事件类型", "旧状态", "新状态", "备注/说明", "修改内容（旧值 → 新值）", "操作人", "操作人工号", "标记", "会话ID" };
                WriteHeader(hist, 1, hHeaders);
                row = 2;
                foreach (var ev in events)
                {
                    TaskItem it;
                    itemMap.TryGetValue(ev.TaskItemId, out it);
                    hist.Cell(row, 1).Value = TimeText.ToLocalDisplay(ev.EventAtUtc);
                    hist.Cell(row, 2).Value = it != null ? it.CheckCode : string.Empty;
                    hist.Cell(row, 3).Value = it != null ? it.ItemName : string.Empty;
                    hist.Cell(row, 4).Value = ItemEventTypes.Display(ev.EventType);
                    hist.Cell(row, 5).Value = ev.OldStatus == null ? string.Empty : ItemStatus.Display(ev.OldStatus);
                    hist.Cell(row, 6).Value = ev.NewStatus == null ? string.Empty : ItemStatus.Display(ev.NewStatus);
                    hist.Cell(row, 7).Value = ev.Remark;
                    hist.Cell(row, 8).Value = DescribeChange(ev);
                    hist.Cell(row, 9).Value = UserName(users, ev.OperatorUserId);
                    hist.Cell(row, 10).Value = UserEmployeeNo(users, ev.OperatorUserId);
                    hist.Cell(row, 11).Value = Flags(ev.IsBackfill, ev.IsTimeAnomaly);
                    hist.Cell(row, 12).Value = ev.SessionId ?? string.Empty;
                    row++;
                }
                SetWidths(hist, new[] { 20.0, 12.0, 36.0, 11.0, 10.0, 10.0, 34.0, 46.0, 10.0, 10.0, 12.0, 36.0 });
                if (events.Count > 0) hist.Range(1, 1, row - 1, hHeaders.Length).SetAutoFilter();
                hist.SheetView.FreezeRows(1);

                // 4) 复核记录
                var rvSheet = wb.AddWorksheet("复核记录");
                string[] rHeaders = { "时间", "检查编号", "检查项目", "复核结果", "复核说明", "复核人", "复核人工号", "标记" };
                WriteHeader(rvSheet, 1, rHeaders);
                row = 2;
                foreach (var rv in reviews)
                {
                    TaskItem it;
                    itemMap.TryGetValue(rv.TaskItemId, out it);
                    rvSheet.Cell(row, 1).Value = TimeText.ToLocalDisplay(rv.ReviewedAtUtc);
                    rvSheet.Cell(row, 2).Value = it != null ? it.CheckCode : string.Empty;
                    rvSheet.Cell(row, 3).Value = it != null ? it.ItemName : string.Empty;
                    rvSheet.Cell(row, 4).Value = ReviewResults.Display(rv.ReviewResult);
                    rvSheet.Cell(row, 5).Value = rv.ReviewRemark;
                    rvSheet.Cell(row, 6).Value = UserName(users, rv.ReviewerUserId);
                    rvSheet.Cell(row, 7).Value = UserEmployeeNo(users, rv.ReviewerUserId);
                    rvSheet.Cell(row, 8).Value = Flags(rv.IsBackfill, rv.IsTimeAnomaly);
                    row++;
                }
                SetWidths(rvSheet, new[] { 20.0, 12.0, 36.0, 10.0, 40.0, 10.0, 10.0, 12.0 });

                // 5) 导入批次
                var bSheet = wb.AddWorksheet("导入批次");
                string[] bHeaders = { "批次时间", "模式", "文件名", "文件大小", "操作人", "摘要", "时间异常" };
                WriteHeader(bSheet, 1, bHeaders);
                row = 2;
                foreach (var b in batches)
                {
                    bSheet.Cell(row, 1).Value = TimeText.ToLocalDisplay(b.CreatedAtUtc);
                    bSheet.Cell(row, 2).Value = ImportModes.Display(b.Mode);
                    bSheet.Cell(row, 3).Value = b.SourceFileName;
                    bSheet.Cell(row, 4).Value = b.SourceFileSize;
                    bSheet.Cell(row, 5).Value = UserName(users, b.OperatorUserId);
                    bSheet.Cell(row, 6).Value = b.Summary;
                    bSheet.Cell(row, 7).Value = b.IsTimeAnomaly ? "时间异常" : string.Empty;
                    row++;
                }
                SetWidths(bSheet, new[] { 20.0, 11.0, 34.0, 12.0, 10.0, 36.0, 10.0 });

                // 6) §7.5 个人变更/补充记录（完整前后版本；与界面/PDF 同口径）
                var cSheet = wb.AddWorksheet("个人变更记录");
                string[] cHeaders = { "时间", "检查编号", "当前检查项目", "变更类型", "变更字段", "变更前完整快照", "变更后完整快照", "个人补充说明", "原因", "操作人", "操作人工号", "变更后版本", "时间异常" };
                WriteHeader(cSheet, 1, cHeaders);
                row = 2;
                foreach (var ch in changes)
                {
                    TaskItem it;
                    itemMap.TryGetValue(ch.TaskItemId, out it);
                    cSheet.Cell(row, 1).Value = TimeText.ToLocalDisplay(ch.ChangedAtUtc);
                    cSheet.Cell(row, 2).Value = it != null ? it.CheckCode : string.Empty;
                    cSheet.Cell(row, 3).Value = it != null ? it.ItemName : string.Empty;
                    cSheet.Cell(row, 4).Value = ItemChangeTypes.Display(ch.ChangeType);
                    cSheet.Cell(row, 5).Value = ch.ChangedFields;
                    cSheet.Cell(row, 6).Value = ItemContentFormatter.DescribeSnapshotJson(ch.BeforeJson);
                    cSheet.Cell(row, 7).Value = ItemContentFormatter.DescribeSnapshotJson(ch.AfterJson);
                    cSheet.Cell(row, 8).Value = ch.Supplement;
                    cSheet.Cell(row, 9).Value = ch.Reason;
                    cSheet.Cell(row, 10).Value = UserName(users, ch.OperatorUserId);
                    cSheet.Cell(row, 11).Value = UserEmployeeNo(users, ch.OperatorUserId);
                    cSheet.Cell(row, 12).Value = ch.VersionAfter;
                    cSheet.Cell(row, 13).Value = ch.IsTimeAnomaly ? "时间异常" : string.Empty;
                    row++;
                }
                SetWidths(cSheet, new[] { 20.0, 12.0, 32.0, 10.0, 20.0, 60.0, 60.0, 36.0, 28.0, 10.0, 10.0, 8.0, 10.0 });
                if (changes.Count > 0) cSheet.Range(1, 1, row - 1, cHeaders.Length).SetAutoFilter();
                cSheet.SheetView.FreezeRows(1);

                SaveAtomic(wb, outputPath);
            }
            return outputPath;
        }

        private static string DescribeChange(ItemEvent ev)
        {
            if (ev.EventType != ItemEventTypes.Edit) return string.Empty;
            try
            {
                var oldMap = JsonHelper.DeserializeDict(ev.OldValue);
                var newMap = JsonHelper.DeserializeDict(ev.NewValue);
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

        /// <summary>
        /// 现场执行汇总 XLSX（便于浏览、筛选和统计）：任务总览 / 分类汇总 / 检查明细 / 问题整改 / 软件更新 / 附件索引。
        /// 统计口径与软件内「执行汇总」共用 SummaryCalculator；不导出 UUID、会话 ID、原始 JSON、完整 SHA-256 到汇总主表。
        /// </summary>
        public string ExportExecutionSummaryXlsx(string taskId, User exporter, string outputPath)
        {
            var now = _time.UtcNow;
            string scopeUserId = exporter != null ? exporter.UserId : null;
            var summary = SummaryCalculator.Build(_db, taskId, scopeUserId, now);
            var task = summary.Task;
            List<TaskItem> items = null; List<IssueRecord> issues = null; List<SoftwareUpdate> updates = null; List<Attachment> attachments = null;
            List<ItemEvent> events = null;
            Dictionary<string, User> users = null;
            _db.Read(conn =>
            {
                items = ItemRepository.ListByTask(conn, null, taskId).Where(i => i.IsActive).OrderBy(i => i.SortOrder).ToList();
                events = EventRepository.ListByTask(conn, null, taskId);
                issues = IssueRepository.ListByTask(conn, null, taskId);
                updates = SoftwareUpdateRepository.ListByTask(conn, null, taskId);
                attachments = AttachmentRepository.ListByTask(conn, null, taskId);
                // 内容两层模型：汇总明细呈现导出人有效内容（导入来源只读 + 本人修订）
                var effChanges = ItemChangeRepository.ListByTask(conn, null, taskId);
                var effMap = ItemContentResolver.ResolveAll(items, effChanges, scopeUserId);
                items = items.Select(i => effMap[i.TaskItemId]).ToList();
                users = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
                foreach (var u in UserRepository.ListAll(conn, null)) users[u.UserId] = u;
                return 0;
            });
            string dataDir = Path.GetDirectoryName(_db.DbPath);

            using (var wb = new XLWorkbook())
            {
                // 1) 任务总览
                var ov = wb.AddWorksheet("任务总览");
                ov.Cell(1, 1).Value = "字段"; ov.Cell(1, 2).Value = "内容";
                StyleHeader(ov, 1, 2);
                var overview = new List<KeyValuePair<string, string>>
                {
                    Kv("项目", task.ProjectName), Kv("任务编号", task.TaskNo), Kv("任务名称", task.TaskName), Kv("设备 / 机台", task.Equipment),
                    Kv("产品型号", task.ProductModelText),
                    Kv("任务状态", (task.IsArchived || !string.IsNullOrEmpty(task.ArchiveNo)) ? "已归档" : "执行中"),
                    Kv("检查项总数（有效）", summary.ActiveCount.ToString()),
                    Kv("默认检查项数", summary.DefaultCheckCount.ToString()),
                    Kv("默认必加项数", summary.DefaultRequiredCount.ToString()),
                    Kv("完成", summary.Completed.ToString()), Kv("未完成", summary.NotCompleted.ToString()),
                    Kv("异常", summary.Abnormal.ToString()), Kv("不适用", summary.NotApplicable.ToString()),
                    Kv("未记录", summary.Unrecorded.ToString()),
                    Kv("问题总数", summary.IssueTotal.ToString()), Kv("待处理问题", summary.IssueOpen.ToString()),
                    Kv("软件更新记录", summary.UpdateCount.ToString()), Kv("附件数", summary.AttachmentCount.ToString()),
                    Kv("导出人（执行记录范围）", exporter != null ? exporter.Name + "（" + exporter.EmployeeNo + "）" : string.Empty),
                    Kv("导出时间", TimeText.ToLocalDisplay(now)),
                    Kv("统计口径", "清单与标准为共享内容；完成/未完成/异常/不适用与备注只统计导出人本人的记录（他人记录互不影响）；"
                        + "已撤销条目 " + summary.VoidedCount + " 条不计入；“未记录”“不适用”单独计数。")
                };
                int r = 2;
                foreach (var kv in overview)
                {
                    ov.Cell(r, 1).Value = kv.Key; ov.Cell(r, 2).Value = kv.Value ?? string.Empty;
                    ov.Cell(r, 1).Style.Font.Bold = true; r++;
                }
                ov.Column(1).Width = 22; ov.Column(2).Width = 72;

                // 2) 分类汇总
                var cs = wb.AddWorksheet("分类汇总");
                WriteHeader(cs, 1, new[] { "检测大类", "总项数", "默认检查", "默认必加", "完成", "未完成", "异常", "不适用", "未记录" });
                int cr = 2;
                foreach (var c in summary.Categories)
                {
                    cs.Cell(cr, 1).Value = c.Category; cs.Cell(cr, 2).Value = c.Total; cs.Cell(cr, 3).Value = c.DefaultCheck;
                    cs.Cell(cr, 4).Value = c.DefaultRequired; cs.Cell(cr, 5).Value = c.Completed; cs.Cell(cr, 6).Value = c.NotCompleted;
                    cs.Cell(cr, 7).Value = c.Abnormal; cs.Cell(cr, 8).Value = c.NotApplicable; cs.Cell(cr, 9).Value = c.Unrecorded;
                    cr++;
                }
                cs.Cell(cr, 1).Value = "合计"; cs.Cell(cr, 1).Style.Font.Bold = true;
                cs.Cell(cr, 2).Value = summary.ActiveCount; cs.Cell(cr, 3).Value = summary.DefaultCheckCount; cs.Cell(cr, 4).Value = summary.DefaultRequiredCount;
                cs.Cell(cr, 5).Value = summary.Completed; cs.Cell(cr, 6).Value = summary.NotCompleted; cs.Cell(cr, 7).Value = summary.Abnormal;
                cs.Cell(cr, 8).Value = summary.NotApplicable; cs.Cell(cr, 9).Value = summary.Unrecorded;
                SetWidths(cs, new[] { 20.0, 10.0, 10.0, 10.0, 9.0, 9.0, 9.0, 9.0, 9.0 });
                cs.SheetView.FreezeRows(1);
                if (summary.Categories.Count > 0) cs.Range(1, 1, cr, 9).SetAutoFilter();

                // 3) 检查明细（可读字段，不含审计级技术列）
                var dt = wb.AddWorksheet("检查明细");
                WriteHeader(dt, 1, new[] { "检测大类", "检查细分", "说明", "默认检查", "默认必加", "执行状态", "现场备注", "最近操作人", "最近操作时间" });
                int dr = 2;
                var mySummaryStatuses = UserStatusResolver.Latest(events, scopeUserId, items);
                foreach (var it in items)
                {
                    UserItemStatus mine;
                    mySummaryStatuses.TryGetValue(it.TaskItemId, out mine);
                    string myStatus = mine != null ? mine.Status : null;
                    string status = string.IsNullOrEmpty(myStatus) ? "未记录" : ItemStatus.Display(myStatus);
                    dt.Cell(dr, 1).Value = string.IsNullOrWhiteSpace(it.Category) ? SummaryCalculator.Uncategorized : it.Category;
                    dt.Cell(dr, 2).Value = it.ItemName;
                    dt.Cell(dr, 3).Value = it.CheckStandard ?? string.Empty;
                    dt.Cell(dr, 4).Value = Tri(it.DefaultCheck);
                    dt.Cell(dr, 5).Value = Tri(it.DefaultRequired);
                    dt.Cell(dr, 6).Value = status;
                    dt.Cell(dr, 7).Value = mine != null ? (mine.Remark ?? string.Empty) : string.Empty;
                    dt.Cell(dr, 8).Value = mine != null && exporter != null ? exporter.Name : string.Empty;
                    dt.Cell(dr, 9).Value = mine != null && !string.IsNullOrEmpty(mine.AtUtc) ? TimeText.ToLocalDisplay(mine.AtUtc) : string.Empty;
                    dt.Cell(dr, 2).Style.Alignment.WrapText = true;
                    dt.Cell(dr, 3).Style.Alignment.WrapText = true;
                    dr++;
                }
                SetWidths(dt, new[] { 16.0, 42.0, 42.0, 10.0, 10.0, 10.0, 30.0, 12.0, 20.0 });
                dt.SheetView.FreezeRows(1);
                if (items.Count > 0) dt.Range(1, 1, dr - 1, 9).SetAutoFilter();

                // 4) 问题整改
                var itemMap = items.ToDictionary(i => i.TaskItemId, i => i);
                var isw = wb.AddWorksheet("问题整改");
                WriteHeader(isw, 1, new[] { "问题标题", "关联检查细分", "状态", "负责人", "处理结论", "复测结果" });
                int ir = 2;
                foreach (var iss in issues)
                {
                    TaskItem linked;
                    string link = iss.TaskItemId != null && itemMap.TryGetValue(iss.TaskItemId, out linked)
                        ? linked.CheckCode + " " + linked.ItemName : string.Empty;
                    string st = iss.IsClosed ? "已关闭" : (iss.RetestAtUtc != null ? "已复测" : (!string.IsNullOrEmpty(iss.Process) ? "待复测" : "待处理"));
                    isw.Cell(ir, 1).Value = iss.Title; isw.Cell(ir, 2).Value = link; isw.Cell(ir, 3).Value = st;
                    isw.Cell(ir, 4).Value = iss.Owner; isw.Cell(ir, 5).Value = iss.Process;
                    isw.Cell(ir, 6).Value = iss.RetestAtUtc != null ? iss.RetestResult : string.Empty;
                    isw.Cell(ir, 1).Style.Alignment.WrapText = true;
                    ir++;
                }
                SetWidths(isw, new[] { 30.0, 36.0, 10.0, 12.0, 40.0, 20.0 });
                isw.SheetView.FreezeRows(1);

                // 5) 软件更新
                var sw = wb.AddWorksheet("软件更新");
                WriteHeader(sw, 1, new[] { "软件名称", "操作类型", "版本变化", "结果", "更新内容", "时间" });
                int sr = 2;
                foreach (var u in updates)
                {
                    sw.Cell(sr, 1).Value = u.SoftwareName;
                    sw.Cell(sr, 2).Value = SoftwareUpdateOperations.Display(u.OperationType);
                    sw.Cell(sr, 3).Value = (string.IsNullOrEmpty(u.OldVersion) && string.IsNullOrEmpty(u.NewVersion))
                        ? "—"
                        : (string.IsNullOrEmpty(u.OldVersion) ? "—" : u.OldVersion) + " → " + (string.IsNullOrEmpty(u.NewVersion) ? "—" : u.NewVersion);
                    sw.Cell(sr, 4).Value = u.Result;
                    sw.Cell(sr, 5).Value = u.UpdateContent ?? string.Empty;
                    sw.Cell(sr, 6).Value = TimeText.ToLocalDisplay(u.OperatedAtUtc);
                    sw.Cell(sr, 5).Style.Alignment.WrapText = true;
                    sr++;
                }
                SetWidths(sw, new[] { 24.0, 12.0, 20.0, 10.0, 42.0, 20.0 });
                sw.SheetView.FreezeRows(1);

                // 6) 附件索引
                var at = wb.AddWorksheet("附件索引");
                WriteHeader(at, 1, new[] { "文件名", "用途/说明", "关联对象", "类型/大小", "文件状态" });
                int ar = 2;
                foreach (var a in attachments)
                {
                    string link = "任务级资料";
                    TaskItem li;
                    if (a.TaskItemId != null && itemMap.TryGetValue(a.TaskItemId, out li)) link = "检查项 " + li.CheckCode;
                    else if (a.UpdateId != null && updates.FirstOrDefault(x => x.UpdateId == a.UpdateId) is SoftwareUpdate upd) link = "软件更新 " + upd.SoftwareName;
                    else if (a.IssueId != null && issues.FirstOrDefault(x => x.IssueId == a.IssueId) is IssueRecord isr) link = "问题 " + isr.Title;
                    bool exists = false;
                    try
                    {
                        if (!string.IsNullOrEmpty(dataDir))
                            exists = File.Exists(Path.Combine(dataDir, (a.RelativePath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar)));
                    }
                    catch { }
                    at.Cell(ar, 1).Value = a.FileName;
                    at.Cell(ar, 2).Value = a.Note ?? string.Empty;
                    at.Cell(ar, 3).Value = link;
                    at.Cell(ar, 4).Value = (string.IsNullOrEmpty(a.FileExt) ? string.Empty : a.FileExt.TrimStart('.').ToUpperInvariant()) + " · " + SizeText(a.FileSize);
                    at.Cell(ar, 5).Value = exists ? "存在" : "文件缺失";
                    ar++;
                }
                SetWidths(at, new[] { 34.0, 30.0, 28.0, 16.0, 12.0 });
                at.SheetView.FreezeRows(1);

                SaveAtomic(wb, outputPath);
            }
            return outputPath;
        }

        private static KeyValuePair<string, string> Kv(string k, string v)
        {
            return new KeyValuePair<string, string>(k, v ?? string.Empty);
        }

        private static string Tri(bool? value)
        {
            if (!value.HasValue) return "未指定";
            return value.Value ? "是" : "否";
        }

        private static string SizeText(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0") + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.00") + " MB";
        }

        private static string Flags(bool backfill, bool anomaly)
        {
            var parts = new List<string>();
            if (backfill) parts.Add("补录");
            if (anomaly) parts.Add("时间异常");
            return string.Join("、", parts);
        }

        private static string UserName(Dictionary<string, User> users, string userId)
        {
            User u;
            return userId != null && users.TryGetValue(userId, out u) ? u.Name : string.Empty;
        }

        private static string UserEmployeeNo(Dictionary<string, User> users, string userId)
        {
            User u;
            return userId != null && users.TryGetValue(userId, out u) ? u.EmployeeNo : string.Empty;
        }

        private static string UserDisplay(Dictionary<string, User> users, string userId)
        {
            User u;
            if (userId == null || !users.TryGetValue(userId, out u)) return string.Empty;
            return u.Name + "（" + u.EmployeeNo + "）";
        }

        private static void StyleHeader(IXLWorksheet ws, int row, int cols)
        {
            var range = ws.Range(row, 1, row, cols);
            range.Style.Font.Bold = true;
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#E6EDF5");
            range.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
        }

        private static void WriteHeader(IXLWorksheet ws, int row, params string[] headers)
        {
            for (int i = 0; i < headers.Length; i++) ws.Cell(row, i + 1).Value = headers[i];
            StyleHeader(ws, row, headers.Length);
        }

        private static void SetWidths(IXLWorksheet ws, double[] widths)
        {
            for (int i = 0; i < widths.Length; i++) ws.Column(i + 1).Width = widths[i];
        }

        private static void SaveAtomic(XLWorkbook wb, string outputPath)
        {
            string dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = Path.Combine(string.IsNullOrEmpty(dir) ? "." : dir,
                Path.GetFileNameWithoutExtension(outputPath) + ".tmp_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".xlsx");
            wb.SaveAs(temp);
            if (File.Exists(outputPath)) File.Delete(outputPath);
            File.Move(temp, outputPath);
        }
    }
}
