using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.Linq;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// Excel 导入提交：预览确认后，在单个 SQLite 事务内完成
    /// import_batches 记录、任务/UUID 条目写入、旧条目 is_active=0、事件与审计。
    /// 任一步骤失败全部回滚。
    /// </summary>
    public sealed class ImportService
    {
        private readonly Db _db;
        private readonly TimeService _time;

        public ImportService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        public ImportResult Commit(ImportPreview preview, ImportOptions options, User user, string sessionId, string targetTaskId)
        {
            if (preview == null) throw new ArgumentNullException(nameof(preview));
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (preview.HasBlockingErrors) throw new InvalidOperationException("导入预览存在阻止性错误，不能提交。");

            string mode = options.Mode;
            if (mode != ImportModes.NewTask && mode != ImportModes.AppendImport && mode != ImportModes.ReplaceList)
                throw new ArgumentException("无效的导入模式: " + mode);
            if (mode != ImportModes.NewTask && string.IsNullOrEmpty(targetTaskId))
                throw new ArgumentException("新增导入/替换清单必须指定目标任务。");

            return _db.Write((conn, tx) =>
            {
                var credit = _time.CaptureForWrite(conn, tx);

                CommissioningTask task;
                if (mode == ImportModes.NewTask)
                {
                    var info = options.TaskInfoOverride ?? preview.TaskInfo;
                    string taskNo = (info.TaskNo ?? string.Empty).Trim();
                    string taskName = (info.TaskName ?? string.Empty).Trim();
                    if (taskNo.Length == 0) throw new InvalidOperationException("任务编号不能为空。");
                    if (taskName.Length == 0) throw new InvalidOperationException("任务名称不能为空。");

                    task = new CommissioningTask
                    {
                        TaskId = Guid.NewGuid().ToString("D"),
                        TaskNo = taskNo,
                        TaskName = taskName,
                        ProjectName = (info.ProjectName ?? string.Empty).Trim(),
                        Equipment = (info.Equipment ?? string.Empty).Trim(),
                        OldProductModel = (info.OldProductModel ?? string.Empty).Trim(),
                        NewProductModel = (info.NewProductModel ?? string.Empty).Trim(),
                        TaskType = (info.TaskType ?? string.Empty).Trim(),
                        ListVersion = (info.ListVersion ?? string.Empty).Trim(),
                        Department = (info.Department ?? string.Empty).Trim(),
                        Remark = (info.Remark ?? string.Empty).Trim(),
                        CreatedBy = user.UserId,
                        CreatedAtUtc = credit.UtcText,
                        CreatedAtOffsetMin = credit.OffsetMinutes
                    };
                    TaskRepository.Insert(conn, tx, task);
                }
                else
                {
                    task = TaskRepository.GetById(conn, tx, targetTaskId);
                    if (task == null) throw new InvalidOperationException("目标任务不存在。");
                }

                var batch = new ImportBatch
                {
                    BatchId = Guid.NewGuid().ToString("D"),
                    TaskId = task.TaskId,
                    Mode = mode,
                    SourceFileName = preview.FileName ?? string.Empty,
                    SourceFileSize = preview.FileSize,
                    SourceFileSha256 = preview.Sha256 ?? string.Empty,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    CreatedAtUtc = credit.UtcText,
                    CreatedAtOffsetMin = credit.OffsetMinutes,
                    Summary = string.Empty,
                    Note = options.Note ?? string.Empty,
                    IsTimeAnomaly = credit.IsAnomaly
                };
                ImportBatchRepository.Insert(conn, tx, batch);
                string shortBatch = batch.BatchId.Substring(0, 8);
                int batchSeq = Sql.Int(conn, tx, "SELECT COUNT(*) FROM import_batches WHERE task_id = @tid;", ("@tid", task.TaskId));

                int added = 0;
                int voided = 0;
                int skipped = 0;

                if (mode == ImportModes.NewTask)
                {
                    foreach (var row in preview.Rows)
                    {
                        InsertImportedItem(conn, tx, task.TaskId, row, batch, batchSeq, user, sessionId, credit,
                            "新建任务导入（批次 " + shortBatch + "）");
                        added++;
                    }
                }
                else if (mode == ImportModes.AppendImport)
                {
                    foreach (var row in preview.Rows)
                    {
                        bool add = row.Classification == "New"
                                   || ((row.Classification == "Changed" || row.Classification == "InFileDuplicate") && options.AppendConflictsAsNew);
                        if (!add)
                        {
                            skipped++;
                            continue;
                        }
                        InsertImportedItem(conn, tx, task.TaskId, row, batch, batchSeq, user, sessionId, credit,
                            "新增导入（批次 " + shortBatch + "）" + (row.Classification == "Changed" ? "，冲突行按新条目追加" : ""));
                        added++;
                    }
                }
                else // ReplaceList
                {
                    string voidReason = "替换清单（批次 " + shortBatch + "）";
                    var activeItems = ItemRepository.ListByTask(conn, tx, task.TaskId).Where(i => i.IsActive).ToList();
                    foreach (var old in activeItems)
                    {
                        bool shouldVoid = old.Source == ItemSources.Excel || options.VoidManualItemsOnReplace;
                        if (!shouldVoid) continue;
                        ItemRepository.Void(conn, tx, old.TaskItemId, user.UserId, voidReason, credit.UtcText, credit.OffsetMinutes);
                        EventRepository.Insert(conn, tx, new ItemEvent
                        {
                            EventId = Guid.NewGuid().ToString("D"),
                            TaskId = task.TaskId,
                            TaskItemId = old.TaskItemId,
                            EventType = ItemEventTypes.Void,
                            Remark = voidReason,
                            OperatorUserId = user.UserId,
                            SessionId = sessionId,
                            EventAtUtc = credit.UtcText,
                            EventOffsetMin = credit.OffsetMinutes,
                            IsTimeAnomaly = credit.IsAnomaly
                        });
                        voided++;
                    }

                    foreach (var row in preview.Rows)
                    {
                        InsertImportedItem(conn, tx, task.TaskId, row, batch, batchSeq, user, sessionId, credit,
                            "替换清单（批次 " + shortBatch + "）");
                        added++;
                    }

                    if (preview.TaskInfo != null && !string.IsNullOrWhiteSpace(preview.TaskInfo.ListVersion))
                    {
                        TaskRepository.UpdateListVersion(conn, tx, task.TaskId, preview.TaskInfo.ListVersion.Trim(), credit.UtcText, credit.OffsetMinutes);
                    }
                }

                string summary = "新增 " + added + " 条，跳过 " + skipped + " 条，撤销旧条目 " + voided + " 条";
                Sql.Exec(conn, tx, "UPDATE import_batches SET summary = @s WHERE batch_id = @id;", ("@s", summary), ("@id", batch.BatchId));

                AuditRepository.Add(conn, tx, user.UserId, sessionId, "ImportCommit", "import_batch", batch.BatchId, task.TaskId,
                    "导入提交 [" + ImportModes.Display(mode) + "] " + preview.FileName + "（SHA-256 " + (preview.Sha256 ?? "").Substring(0, Math.Min(16, (preview.Sha256 ?? "").Length)) + "…）：" + summary,
                    null, null, options.Note, credit);

                return new ImportResult
                {
                    TaskId = task.TaskId,
                    BatchId = batch.BatchId,
                    Mode = mode,
                    AddedCount = added,
                    VoidedCount = voided,
                    SkippedCount = skipped,
                    Summary = summary
                };
            });
        }

        private static void InsertImportedItem(SQLiteConnection conn, SQLiteTransaction tx, string taskId, ImportPreviewRow row,
            ImportBatch batch, int batchSeq, User user, string sessionId, TimeCredit credit, string remark)
        {
            var item = new TaskItem
            {
                TaskItemId = Guid.NewGuid().ToString("D"),
                TaskId = taskId,
                CheckCode = row.CheckCode,
                Post = row.Post ?? string.Empty,
                Category = row.Category ?? string.Empty,
                ItemName = row.ItemName,
                CheckStandard = row.CheckStandard ?? string.Empty,
                IsRequired = row.IsRequired,
                DefaultCheck = row.DefaultCheck,
                DefaultRequired = row.DefaultRequired,
                SortOrder = row.SortOrder,
                DefaultRemark = row.DefaultRemark ?? string.Empty,
                Source = ItemSources.Excel,
                IsActive = true,
                Version = 1,
                CreatedBy = user.UserId,
                CreatedAtUtc = credit.UtcText,
                CreatedAtOffsetMin = credit.OffsetMinutes,
                ImportBatchId = batch.BatchId
            };
            // §7.5 来源基线：原始值 + 来源文件/批次/导入时间；写入后普通编辑不得改写
            item.OriginJson = ItemOrigin.FromImport(batch, batchSeq, user, credit, item, null).ToJson();
            ItemRepository.Insert(conn, tx, item);
            EventRepository.Insert(conn, tx, new ItemEvent
            {
                EventId = Guid.NewGuid().ToString("D"),
                TaskId = taskId,
                TaskItemId = item.TaskItemId,
                EventType = ItemEventTypes.ImportAdd,
                NewValue = item.ItemName,
                Remark = remark,
                OperatorUserId = user.UserId,
                SessionId = sessionId,
                EventAtUtc = credit.UtcText,
                EventOffsetMin = credit.OffsetMinutes,
                IsTimeAnomaly = credit.IsAnomaly
            });
        }
    }
}
