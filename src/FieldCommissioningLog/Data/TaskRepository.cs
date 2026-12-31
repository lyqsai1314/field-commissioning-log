using System;
using System.Collections.Generic;
using System.Data.SQLite;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Data
{
    public static class TaskRepository
    {
        private static CommissioningTask Map(SQLiteDataReader r)
        {
            return new CommissioningTask
            {
                TaskId = r.S("task_id"),
                TaskNo = r.S("task_no"),
                TaskName = r.S("task_name"),
                ProjectName = r.S("project_name"),
                Equipment = r.S("equipment"),
                OldProductModel = r.S("old_product_model"),
                NewProductModel = r.S("new_product_model"),
                TaskType = r.S("task_type"),
                ListVersion = r.S("list_version"),
                Department = r.S("department"),
                Remark = r.S("remark"),
                CreatedBy = r.S("created_by"),
                CreatedAtUtc = r.S("created_at_utc"),
                CreatedAtOffsetMin = r.I("created_at_offset_min"),
                UpdatedAtUtc = r.S("updated_at_utc"),
                UpdatedAtOffsetMin = r.NI("updated_at_offset_min"),
                ArchiveNo = r.S("archive_no"),
                ArchivedAtUtc = r.S("archived_at_utc"),
                IsArchived = r.B("is_archived")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, CommissioningTask task)
        {
            Sql.Exec(c, t,
                "INSERT INTO tasks(task_id, task_no, task_name, project_name, equipment, old_product_model, new_product_model, task_type, list_version, department, remark, created_by, created_at_utc, created_at_offset_min, archive_no, is_archived) " +
                "VALUES(@id, @no, @name, @proj, @eq, @oldm, @newm, @type, @ver, @dept, @remark, @by, @at, @off, '', 0);",
                ("@id", task.TaskId), ("@no", task.TaskNo), ("@name", task.TaskName), ("@proj", task.ProjectName ?? string.Empty), ("@eq", task.Equipment ?? string.Empty),
                ("@oldm", task.OldProductModel ?? string.Empty), ("@newm", task.NewProductModel ?? string.Empty),
                ("@type", task.TaskType ?? string.Empty), ("@ver", task.ListVersion ?? string.Empty),
                ("@dept", task.Department ?? string.Empty), ("@remark", task.Remark ?? string.Empty),
                ("@by", task.CreatedBy), ("@at", task.CreatedAtUtc), ("@off", task.CreatedAtOffsetMin));
        }

        public static CommissioningTask GetById(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            var list = Sql.Query(c, t, "SELECT * FROM tasks WHERE task_id = @id;", Map, ("@id", taskId));
            return list.Count > 0 ? list[0] : null;
        }

        public static List<CommissioningTask> ListAll(SQLiteConnection c, SQLiteTransaction t)
        {
            return Sql.Query(c, t, "SELECT * FROM tasks ORDER BY created_at_utc DESC, rowid DESC;", Map);
        }

        public static void UpdateArchive(SQLiteConnection c, SQLiteTransaction t, string taskId, string archiveNo, string utcText)
        {
            Sql.Exec(c, t,
                "UPDATE tasks SET archive_no = @no, archived_at_utc = CASE WHEN @no = '' THEN NULL ELSE @now END, is_archived = CASE WHEN @no = '' THEN 0 ELSE 1 END WHERE task_id = @id;",
                ("@no", archiveNo ?? string.Empty), ("@now", utcText), ("@id", taskId));
        }

        public static void UpdateListVersion(SQLiteConnection c, SQLiteTransaction t, string taskId, string listVersion, string utc, int offset)
        {
            Sql.Exec(c, t, "UPDATE tasks SET list_version = @v, updated_at_utc = @at, updated_at_offset_min = @off WHERE task_id = @id;",
                ("@v", listVersion ?? string.Empty), ("@at", utc), ("@off", offset), ("@id", taskId));
        }
    }

    public static class ImportBatchRepository
    {
        private static ImportBatch Map(SQLiteDataReader r)
        {
            return new ImportBatch
            {
                BatchId = r.S("batch_id"),
                TaskId = r.S("task_id"),
                Mode = r.S("mode"),
                SourceFileName = r.S("source_file_name"),
                SourceFileSize = r.L("source_file_size"),
                SourceFileSha256 = r.S("source_file_sha256"),
                OperatorUserId = r.S("operator_user_id"),
                SessionId = r.S("session_id"),
                CreatedAtUtc = r.S("created_at_utc"),
                CreatedAtOffsetMin = r.I("created_at_offset_min"),
                Summary = r.S("summary"),
                Note = r.S("note"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, ImportBatch b)
        {
            Sql.Exec(c, t,
                "INSERT INTO import_batches(batch_id, task_id, mode, source_file_name, source_file_size, source_file_sha256, operator_user_id, session_id, created_at_utc, created_at_offset_min, summary, note, is_time_anomaly) " +
                "VALUES(@id, @tid, @mode, @fn, @fs, @sha, @op, @sid, @at, @off, @sum, @note, @anom);",
                ("@id", b.BatchId), ("@tid", b.TaskId), ("@mode", b.Mode), ("@fn", b.SourceFileName ?? string.Empty),
                ("@fs", b.SourceFileSize), ("@sha", b.SourceFileSha256 ?? string.Empty), ("@op", b.OperatorUserId),
                ("@sid", b.SessionId), ("@at", b.CreatedAtUtc), ("@off", b.CreatedAtOffsetMin),
                ("@sum", b.Summary ?? string.Empty), ("@note", b.Note ?? string.Empty), ("@anom", b.IsTimeAnomaly ? 1 : 0));
        }

        public static List<ImportBatch> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM import_batches WHERE task_id = @tid ORDER BY rowid ASC;", Map, ("@tid", taskId));
        }
    }

    public static class ItemRepository
    {
        private static TaskItem Map(SQLiteDataReader r)
        {
            return new TaskItem
            {
                TaskItemId = r.S("task_item_id"),
                TaskId = r.S("task_id"),
                CheckCode = r.S("check_code"),
                Post = r.S("post"),
                Category = r.S("category"),
                ItemName = r.S("item_name"),
                CheckStandard = r.S("check_standard"),
                IsRequired = r.B("is_required"),
                DefaultCheck = r["default_check"] == DBNull.Value || r["default_check"] == null ? (bool?)null : Convert.ToInt32(r["default_check"]) != 0,
                DefaultRequired = r["default_required"] == DBNull.Value || r["default_required"] == null ? (bool?)null : Convert.ToInt32(r["default_required"]) != 0,
                SortOrder = r.I("sort_order"),
                DefaultRemark = r.S("default_remark"),
                Source = r.S("source"),
                IsActive = r.B("is_active"),
                Version = r.I("version"),
                CurrentStatus = r["current_status"] == DBNull.Value ? null : r.S("current_status"),
                LastRemark = r.S("last_remark"),
                LastOperatorUserId = r["last_operator_user_id"] == DBNull.Value ? null : r.S("last_operator_user_id"),
                LastStatusAtUtc = r["last_status_at_utc"] == DBNull.Value ? null : r.S("last_status_at_utc"),
                LastStatusOffsetMin = r.NI("last_status_offset_min"),
                CreatedBy = r.S("created_by"),
                CreatedAtUtc = r.S("created_at_utc"),
                CreatedAtOffsetMin = r.I("created_at_offset_min"),
                UpdatedBy = r["updated_by"] == DBNull.Value ? null : r.S("updated_by"),
                UpdatedAtUtc = r["updated_at_utc"] == DBNull.Value ? null : r.S("updated_at_utc"),
                UpdatedAtOffsetMin = r.NI("updated_at_offset_min"),
                ImportBatchId = r["import_batch_id"] == DBNull.Value ? null : r.S("import_batch_id"),
                VoidedAtUtc = r["voided_at_utc"] == DBNull.Value ? null : r.S("voided_at_utc"),
                VoidedOffsetMin = r.NI("voided_offset_min"),
                VoidedBy = r["voided_by"] == DBNull.Value ? null : r.S("voided_by"),
                VoidReason = r.S("void_reason"),
                OriginJson = r.S("origin_json")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, TaskItem item)
        {
            Sql.Exec(c, t,
                "INSERT INTO task_items(task_item_id, task_id, check_code, post, category, item_name, check_standard, is_required, default_check, default_required, sort_order, default_remark, source, is_active, version, current_status, last_remark, created_by, created_at_utc, created_at_offset_min, import_batch_id, origin_json) " +
                "VALUES(@id, @tid, @code, @post, @cat, @name, @std, @req, @dcheck, @dreq, @sort, @dremark, @src, @active, 1, NULL, '', @cby, @at, @off, @batch, @origin);",
                ("@id", item.TaskItemId), ("@tid", item.TaskId), ("@code", item.CheckCode), ("@post", item.Post ?? string.Empty),
                ("@cat", item.Category ?? string.Empty), ("@name", item.ItemName), ("@std", item.CheckStandard ?? string.Empty),
                ("@req", item.IsRequired ? 1 : 0),
                ("@dcheck", item.DefaultCheck.HasValue ? (object)(item.DefaultCheck.Value ? 1 : 0) : null),
                ("@dreq", item.DefaultRequired.HasValue ? (object)(item.DefaultRequired.Value ? 1 : 0) : null),
                ("@sort", item.SortOrder), ("@dremark", item.DefaultRemark ?? string.Empty),
                ("@src", item.Source), ("@active", item.IsActive ? 1 : 0), ("@cby", item.CreatedBy),
                ("@at", item.CreatedAtUtc), ("@off", item.CreatedAtOffsetMin), ("@batch", item.ImportBatchId),
                ("@origin", item.OriginJson ?? string.Empty));
        }

        public static TaskItem GetById(SQLiteConnection c, SQLiteTransaction t, string itemId)
        {
            var list = Sql.Query(c, t, "SELECT * FROM task_items WHERE task_item_id = @id;", Map, ("@id", itemId));
            return list.Count > 0 ? list[0] : null;
        }

        public static List<TaskItem> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t,
                "SELECT * FROM task_items WHERE task_id = @tid ORDER BY is_active DESC, sort_order ASC, created_at_utc ASC, rowid ASC;",
                Map, ("@tid", taskId));
        }

        public static int NextSortOrder(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Int(c, t, "SELECT COALESCE(MAX(sort_order), 0) + 1 FROM task_items WHERE task_id = @tid;", ("@tid", taskId));
        }

        public static List<string> ListAllCheckCodes(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            var list = new List<string>();
            using (var cmd = Sql.Command(c, t, "SELECT check_code FROM task_items WHERE task_id = @tid;", ("@tid", taskId)))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read()) list.Add(r.GetString(0));
            }
            return list;
        }

        public static void UpdateStatus(SQLiteConnection c, SQLiteTransaction t, string itemId, string status, string remark,
            string operatorUserId, string utc, int offset)
        {
            Sql.Exec(c, t,
                "UPDATE task_items SET current_status = @st, last_remark = @rm, last_operator_user_id = @op, last_status_at_utc = @at, last_status_offset_min = @off, updated_by = @op, updated_at_utc = @at, updated_at_offset_min = @off WHERE task_item_id = @id;",
                ("@st", status), ("@rm", remark ?? string.Empty), ("@op", operatorUserId), ("@at", utc), ("@off", offset), ("@id", itemId));
        }

        public static void UpdateFields(SQLiteConnection c, SQLiteTransaction t, TaskItem item)
        {
            Sql.Exec(c, t,
                "UPDATE task_items SET check_code = @code, post = @post, category = @cat, item_name = @name, check_standard = @std, is_required = @req, default_check = @dcheck, default_required = @dreq, sort_order = @sort, default_remark = @dremark, version = @ver, updated_by = @ub, updated_at_utc = @uu, updated_at_offset_min = @uo WHERE task_item_id = @id;",
                ("@code", item.CheckCode), ("@post", item.Post ?? string.Empty), ("@cat", item.Category ?? string.Empty),
                ("@name", item.ItemName), ("@std", item.CheckStandard ?? string.Empty), ("@req", item.IsRequired ? 1 : 0),
                ("@dcheck", item.DefaultCheck.HasValue ? (object)(item.DefaultCheck.Value ? 1 : 0) : null),
                ("@dreq", item.DefaultRequired.HasValue ? (object)(item.DefaultRequired.Value ? 1 : 0) : null),
                ("@sort", item.SortOrder), ("@dremark", item.DefaultRemark ?? string.Empty), ("@ver", item.Version),
                ("@ub", item.UpdatedBy), ("@uu", item.UpdatedAtUtc), ("@uo", item.UpdatedAtOffsetMin), ("@id", item.TaskItemId));
        }

        public static void Void(SQLiteConnection c, SQLiteTransaction t, string itemId, string operatorUserId, string reason, string utc, int offset)
        {
            Sql.Exec(c, t,
                "UPDATE task_items SET is_active = 0, voided_at_utc = @at, voided_offset_min = @off, voided_by = @by, void_reason = @reason, updated_by = @by, updated_at_utc = @at, updated_at_offset_min = @off WHERE task_item_id = @id;",
                ("@at", utc), ("@off", offset), ("@by", operatorUserId), ("@reason", reason ?? string.Empty), ("@id", itemId));
        }
    }

    public static class EventRepository
    {
        private static ItemEvent Map(SQLiteDataReader r)
        {
            return new ItemEvent
            {
                EventId = r.S("event_id"),
                TaskId = r.S("task_id"),
                TaskItemId = r.S("task_item_id"),
                EventType = r.S("event_type"),
                OldStatus = r["old_status"] == DBNull.Value ? null : r.S("old_status"),
                NewStatus = r["new_status"] == DBNull.Value ? null : r.S("new_status"),
                OldValue = r["old_value"] == DBNull.Value ? null : r.S("old_value"),
                NewValue = r["new_value"] == DBNull.Value ? null : r.S("new_value"),
                Remark = r.S("remark"),
                OperatorUserId = r.S("operator_user_id"),
                SessionId = r["session_id"] == DBNull.Value ? null : r.S("session_id"),
                EventAtUtc = r.S("event_at_utc"),
                EventOffsetMin = r.I("event_offset_min"),
                IsBackfill = r.B("is_backfill"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, ItemEvent e)
        {
            Sql.Exec(c, t,
                "INSERT INTO item_events(event_id, task_id, task_item_id, event_type, old_status, new_status, old_value, new_value, remark, operator_user_id, session_id, event_at_utc, event_offset_min, is_backfill, is_time_anomaly) " +
                "VALUES(@id, @tid, @iid, @type, @old, @new, @oldv, @newv, @rm, @op, @sid, @at, @off, @bf, @anom);",
                ("@id", e.EventId), ("@tid", e.TaskId), ("@iid", e.TaskItemId), ("@type", e.EventType),
                ("@old", e.OldStatus), ("@new", e.NewStatus), ("@oldv", e.OldValue), ("@newv", e.NewValue),
                ("@rm", e.Remark ?? string.Empty), ("@op", e.OperatorUserId), ("@sid", e.SessionId),
                ("@at", e.EventAtUtc), ("@off", e.EventOffsetMin), ("@bf", e.IsBackfill ? 1 : 0), ("@anom", e.IsTimeAnomaly ? 1 : 0));
        }

        public static List<ItemEvent> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM item_events WHERE task_id = @tid ORDER BY rowid ASC;", Map, ("@tid", taskId));
        }

        public static List<ItemEvent> ListByItem(SQLiteConnection c, SQLiteTransaction t, string itemId)
        {
            return Sql.Query(c, t, "SELECT * FROM item_events WHERE task_item_id = @iid ORDER BY rowid ASC;", Map, ("@iid", itemId));
        }
    }

    public static class ReviewRepository
    {
        private static ItemReview Map(SQLiteDataReader r)
        {
            return new ItemReview
            {
                ReviewId = r.S("review_id"),
                TaskId = r.S("task_id"),
                TaskItemId = r.S("task_item_id"),
                ReviewResult = r.S("review_result"),
                ReviewRemark = r.S("review_remark"),
                ReviewerUserId = r.S("reviewer_user_id"),
                ReviewedAtUtc = r.S("reviewed_at_utc"),
                ReviewedOffsetMin = r.I("reviewed_offset_min"),
                SessionId = r["session_id"] == DBNull.Value ? null : r.S("session_id"),
                IsBackfill = r.B("is_backfill"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, ItemReview rv)
        {
            Sql.Exec(c, t,
                "INSERT INTO item_reviews(review_id, task_id, task_item_id, review_result, review_remark, reviewer_user_id, reviewed_at_utc, reviewed_offset_min, session_id, is_backfill, is_time_anomaly) " +
                "VALUES(@id, @tid, @iid, @res, @rm, @by, @at, @off, @sid, @bf, @anom);",
                ("@id", rv.ReviewId), ("@tid", rv.TaskId), ("@iid", rv.TaskItemId), ("@res", rv.ReviewResult),
                ("@rm", rv.ReviewRemark ?? string.Empty), ("@by", rv.ReviewerUserId), ("@at", rv.ReviewedAtUtc),
                ("@off", rv.ReviewedOffsetMin), ("@sid", rv.SessionId), ("@bf", rv.IsBackfill ? 1 : 0), ("@anom", rv.IsTimeAnomaly ? 1 : 0));
        }

        public static List<ItemReview> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM item_reviews WHERE task_id = @tid ORDER BY rowid ASC;", Map, ("@tid", taskId));
        }
    }
}
