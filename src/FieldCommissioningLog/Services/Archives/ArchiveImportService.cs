using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    public sealed class ArchiveImportResult
    {
        public string TaskId { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public int ItemCount { get; set; }
        public string BatchId { get; set; }
    }

    /// <summary>
    /// §4.4 “导入为新任务/新副本”：从 .fclogx 只读读取数据，创建新的任务与清单副本（新 UUID、未记录状态），
    /// 原归档文件不被修改。要求归档完整性校验通过（哈希失败拒绝导入）。
    /// </summary>
    public sealed class ArchiveImportService
    {
        private readonly Db _db;
        private readonly TimeService _time;

        public ArchiveImportService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        /// <summary>局部兼容历史归档 TaskFields，避免全局修改 JsonHelper 的序列化行为。</summary>
        private static List<KeyValuePair<string, string>> ParseTaskFieldsRaw(string taskJson)
        {
            var fields = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrWhiteSpace(taskJson)) return fields;
            var root = JsonHelper.DeserializeDict(taskJson);
            object raw;
            if (root == null || !root.TryGetValue("TaskFields", out raw) || raw == null) return fields;
            var items = raw as System.Collections.IEnumerable;
            if (items == null) return fields;
            foreach (var item in items)
            {
                var pair = item as Dictionary<string, object>;
                if (pair == null) continue;
                object key, value;
                pair.TryGetValue("Key", out key);
                pair.TryGetValue("Value", out value);
                fields.Add(new KeyValuePair<string, string>(
                    key == null ? string.Empty : Convert.ToString(key),
                    value == null ? string.Empty : Convert.ToString(value)));
            }
            return fields;
        }

        private static string FieldOr(IList<KeyValuePair<string, string>> fields, params string[] keys)
        {
            foreach (var k in keys)
            {
                string v = Field(fields, k);
                if (v.Length > 0) return v;
            }
            return string.Empty;
        }

        private static string Field(IList<KeyValuePair<string, string>> fields, string key)
        {
            if (fields == null) return string.Empty;
            foreach (var kv in fields)
            {
                if (string.Equals(kv.Key, key, StringComparison.Ordinal)) return (kv.Value ?? string.Empty).Trim();
            }
            return string.Empty;
        }

        public ArchiveImportResult ImportAsNewTask(ArchiveVerifyResult verify, string archivePath, User user, string sessionId)
        {
            if (verify == null) throw new ArgumentNullException(nameof(verify));
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (!verify.IntegrityOk) throw new InvalidOperationException("归档完整性校验未通过，禁止导入副本。");
            ArchiveTaskPayload taskPayload;
            ArchiveChecklistPayload checklist;
            try
            {
                taskPayload = string.IsNullOrEmpty(verify.TaskJson) ? null : JsonHelper.Deserialize<ArchiveTaskPayload>(verify.TaskJson);
                checklist = string.IsNullOrEmpty(verify.ChecklistJson) ? new ArchiveChecklistPayload() : JsonHelper.Deserialize<ArchiveChecklistPayload>(verify.ChecklistJson);
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("归档数据无法解析：" + ex.Message, ex);
            }
            if (taskPayload == null && verify.Manifest == null) throw new InvalidOperationException("归档缺少任务信息。");
            if (checklist == null) checklist = new ArchiveChecklistPayload();

            return _db.Write((conn, tx) =>
            {
                var credit = _time.CaptureForWrite(conn, tx);
                var f = ParseTaskFieldsRaw(verify.TaskJson);
                string baseNo = (verify.TaskNo ?? (taskPayload != null ? taskPayload.TaskNo : null) ?? "归档任务").Trim();
                if (baseNo.Length == 0) baseNo = "归档任务";
                string taskNo = baseNo + "-副本";
                int n = 2;
                while (Sql.Long(conn, tx, "SELECT COUNT(*) FROM tasks WHERE task_no = @no;", ("@no", taskNo)) > 0)
                {
                    taskNo = baseNo + "-副本" + n;
                    n++;
                }
                string baseName = (verify.TaskName ?? (taskPayload != null ? taskPayload.TaskName : null) ?? "归档任务").Trim();
                var task = new CommissioningTask
                {
                    TaskId = Guid.NewGuid().ToString("D"),
                    TaskNo = taskNo,
                    TaskName = baseName + "（归档副本）",
                    ProjectName = FieldOr(f, "项目", "项目名称"),
                    Equipment = FieldOr(f, "设备 / 机台", "机台", "设备", "设备/产线"),
                    OldProductModel = string.Empty,
                    NewProductModel = FieldOr(f, "产品型号", "新产品型号", "原产品型号"),
                    TaskType = Field(f, "任务类型"),
                    ListVersion = Field(f, "清单版本"),
                    Department = Field(f, "部门"),
                    Remark = "由 .fclogx 归档副本导入（归档 ID " + (verify.ArchiveId ?? string.Empty) + "，原任务编号 " + baseNo + "）",
                    CreatedBy = user.UserId,
                    CreatedAtUtc = credit.UtcText,
                    CreatedAtOffsetMin = credit.OffsetMinutes
                };
                TaskRepository.Insert(conn, tx, task);

                // 复制有效检查项（原始字段保留；状态重置为未记录）
                var sourceItems = checklist.TaskItems != null && checklist.TaskItems.Count > 0
                    ? checklist.TaskItems.Where(x => x != null && x.IsActive).OrderBy(x => x.SortOrder).ThenBy(x => x.CheckCode, StringComparer.Ordinal).ToList()
                    : null;

                var batch = new ImportBatch
                {
                    BatchId = Guid.NewGuid().ToString("D"),
                    TaskId = task.TaskId,
                    Mode = ImportModes.NewTask,
                    SourceFileName = Path.GetFileName(archivePath ?? string.Empty),
                    SourceFileSize = verify.ArchiveSize,
                    SourceFileSha256 = verify.ArchiveSha256 ?? string.Empty,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    CreatedAtUtc = credit.UtcText,
                    CreatedAtOffsetMin = credit.OffsetMinutes,
                    Summary = string.Empty,
                    Note = "归档副本导入：归档 ID " + (verify.ArchiveId ?? string.Empty) + "，格式版本 " + (verify.FormatVersion ?? string.Empty) +
                           "，原任务 " + baseNo + "；原归档只读且未被修改；清单条目的执行状态不复制（新任务从“未记录”开始）。",
                    IsTimeAnomaly = credit.IsAnomaly
                };
                ImportBatchRepository.Insert(conn, tx, batch);
                string shortBatch = batch.BatchId.Substring(0, 8);

                int added = 0;
                if (sourceItems != null)
                {
                    foreach (var src in sourceItems)
                    {
                        var item = new TaskItem
                        {
                            TaskItemId = Guid.NewGuid().ToString("D"),
                            TaskId = task.TaskId,
                            CheckCode = src.CheckCode ?? string.Empty,
                            Post = src.Post ?? string.Empty,
                            Category = src.Category ?? string.Empty,
                            ItemName = src.ItemName ?? string.Empty,
                            CheckStandard = src.CheckStandard ?? string.Empty,
                            IsRequired = src.IsRequired,
                            DefaultCheck = src.DefaultCheck,
                            DefaultRequired = src.DefaultRequired,
                            SortOrder = src.SortOrder,
                            DefaultRemark = src.DefaultRemark ?? string.Empty,
                            Source = ItemSources.Excel,
                            IsActive = true,
                            Version = 1,
                            CreatedBy = user.UserId,
                            CreatedAtUtc = credit.UtcText,
                            CreatedAtOffsetMin = credit.OffsetMinutes,
                            ImportBatchId = batch.BatchId
                        };
                        item.OriginJson = ItemOrigin.FromImport(batch, 1, user, credit, item, verify.ArchiveId).ToJson();
                        ItemRepository.Insert(conn, tx, item);
                        EventRepository.Insert(conn, tx, new ItemEvent
                        {
                            EventId = Guid.NewGuid().ToString("D"),
                            TaskId = task.TaskId,
                            TaskItemId = item.TaskItemId,
                            EventType = ItemEventTypes.ImportAdd,
                            NewValue = item.ItemName,
                            Remark = "从 .fclogx 归档导入为新任务副本（批次 " + shortBatch + "）",
                            OperatorUserId = user.UserId,
                            SessionId = sessionId,
                            EventAtUtc = credit.UtcText,
                            EventOffsetMin = credit.OffsetMinutes,
                            IsTimeAnomaly = credit.IsAnomaly
                        });
                        added++;
                    }
                }

                AuditRepository.Add(conn, tx, user.UserId, sessionId, "ArchiveImportCopy", "archive", verify.ArchiveId ?? string.Empty, task.TaskId,
                    "从 .fclogx 归档导入新任务副本：" + baseNo + " → " + taskNo + "（复制 " + added + " 条有效检查项，状态未记录；原归档未修改）",
                    null, verify.ArchiveSha256, null, credit);

                return new ArchiveImportResult
                {
                    TaskId = task.TaskId,
                    TaskNo = task.TaskNo,
                    TaskName = task.TaskName,
                    ItemCount = added,
                    BatchId = batch.BatchId
                };
            });
        }
    }
}
