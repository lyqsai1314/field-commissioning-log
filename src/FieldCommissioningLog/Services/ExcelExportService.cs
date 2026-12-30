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
                    new KeyValuePair<string, string>("设备/产线", task.Equipment),
                    new KeyValuePair<string, string>("原产品型号", task.OldProductModel),
                    new KeyValuePair<string, string>("新产品型号", task.NewProductModel),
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
                    new KeyValuePair<string, string>("设备/产线", task.Equipment),
                    new KeyValuePair<string, string>("原产品型号", task.OldProductModel),
                    new KeyValuePair<string, string>("新产品型号", task.NewProductModel),
                    new KeyValuePair<string, string>("任务类型", task.TaskType),
                    new KeyValuePair<string, string>("清单版本", task.ListVersion),
                    new KeyValuePair<string, string>("部门", task.Department),
                    new KeyValuePair<string, string>("备注", task.Remark),
                    new KeyValuePair<string, string>("任务创建时间", TimeText.ToLocalDisplay(task.CreatedAtUtc)),
                    new KeyValuePair<string, string>("导出人", exporter != null ? exporter.Name + "（" + exporter.EmployeeNo + "）" : string.Empty),
                    new KeyValuePair<string, string>("导出时间", TimeText.ToLocalDisplay(now.UtcNow)),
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
                foreach (var it in items)
                {
                    detail.Cell(row, 1).Value = it.CheckCode;
                    detail.Cell(row, 2).Value = it.Category;
                    detail.Cell(row, 3).Value = it.Post;
                    detail.Cell(row, 4).Value = it.ItemName;
                    detail.Cell(row, 5).Value = it.CheckStandard;
                    detail.Cell(row, 6).Value = it.IsRequired ? "是" : "否";
                    detail.Cell(row, 7).Value = it.SortOrder;
                    detail.Cell(row, 8).Value = ItemStatus.Display(it.CurrentStatus);
                    detail.Cell(row, 9).Value = it.LastRemark;
                    ItemReview rv;
                    detail.Cell(row, 10).Value = latestReview.TryGetValue(it.TaskItemId, out rv) ? ReviewResults.Display(rv.ReviewResult) : "未复核";
                    detail.Cell(row, 11).Value = ItemSources.Display(it.Source);
                    detail.Cell(row, 12).Value = it.IsActive ? "有效" : "已撤销";
                    detail.Cell(row, 13).Value = it.Version;
                    detail.Cell(row, 14).Value = it.TaskItemId;
                    detail.Cell(row, 15).Value = UserDisplay(users, it.LastOperatorUserId);
                    detail.Cell(row, 16).Value = it.LastStatusAtUtc == null ? string.Empty : TimeText.ToLocalDisplay(it.LastStatusAtUtc);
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
                string[] bHeaders = { "批次时间", "模式", "文件名", "文件大小", "SHA-256", "操作人", "摘要", "时间异常" };
                WriteHeader(bSheet, 1, bHeaders);
                row = 2;
                foreach (var b in batches)
                {
                    bSheet.Cell(row, 1).Value = TimeText.ToLocalDisplay(b.CreatedAtUtc);
                    bSheet.Cell(row, 2).Value = ImportModes.Display(b.Mode);
                    bSheet.Cell(row, 3).Value = b.SourceFileName;
                    bSheet.Cell(row, 4).Value = b.SourceFileSize;
                    bSheet.Cell(row, 5).Value = b.SourceFileSha256;
                    bSheet.Cell(row, 6).Value = UserName(users, b.OperatorUserId);
                    bSheet.Cell(row, 7).Value = b.Summary;
                    bSheet.Cell(row, 8).Value = b.IsTimeAnomaly ? "时间异常" : string.Empty;
                    row++;
                }
                SetWidths(bSheet, new[] { 20.0, 11.0, 34.0, 12.0, 68.0, 10.0, 36.0, 10.0 });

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
