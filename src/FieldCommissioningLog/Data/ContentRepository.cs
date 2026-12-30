using System;
using System.Collections.Generic;
using System.Data.SQLite;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Data
{
    public static class SoftwareUpdateRepository
    {
        private static SoftwareUpdate Map(SQLiteDataReader r)
        {
            return new SoftwareUpdate
            {
                UpdateId = r.S("update_id"),
                TaskId = r.S("task_id"),
                SoftwareName = r.S("software_name"),
                OldVersion = r.S("old_version"),
                NewVersion = r.S("new_version"),
                UpdateContent = r.S("update_content"),
                OldProductModel = r.S("old_product_model"),
                NewProductModel = r.S("new_product_model"),
                InstallPath = r.S("install_path"),
                BackupPath = r.S("backup_path"),
                SourceFilePath = r.S("source_file_path"),
                SourceFileName = r.S("source_file_name"),
                SourceFileSize = r.L("source_file_size"),
                SourceFileSha256 = r.S("source_file_sha256"),
                OperatorUserId = r.S("operator_user_id"),
                OperatedAtUtc = r.S("operated_at_utc"),
                OperatedOffsetMin = r.I("operated_offset_min"),
                Result = r.S("result"),
                Remark = r.S("remark"),
                SessionId = r["session_id"] == DBNull.Value ? null : r.S("session_id"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, SoftwareUpdate u)
        {
            Sql.Exec(c, t,
                "INSERT INTO software_updates(update_id, task_id, software_name, old_version, new_version, update_content, old_product_model, new_product_model, install_path, backup_path, source_file_path, source_file_name, source_file_size, source_file_sha256, operator_user_id, operated_at_utc, operated_offset_min, result, remark, session_id, is_time_anomaly) " +
                "VALUES(@id, @tid, @name, @ov, @nv, @content, @oldm, @newm, @ipath, @bpath, @fpath, @fname, @fsize, @fsha, @op, @at, @off, @res, @rm, @sid, @anom);",
                ("@id", u.UpdateId), ("@tid", u.TaskId), ("@name", u.SoftwareName), ("@ov", u.OldVersion ?? string.Empty),
                ("@nv", u.NewVersion ?? string.Empty), ("@content", u.UpdateContent ?? string.Empty),
                ("@oldm", u.OldProductModel ?? string.Empty), ("@newm", u.NewProductModel ?? string.Empty),
                ("@ipath", u.InstallPath ?? string.Empty), ("@bpath", u.BackupPath ?? string.Empty),
                ("@fpath", u.SourceFilePath ?? string.Empty), ("@fname", u.SourceFileName ?? string.Empty),
                ("@fsize", u.SourceFileSize), ("@fsha", u.SourceFileSha256 ?? string.Empty),
                ("@op", u.OperatorUserId), ("@at", u.OperatedAtUtc), ("@off", u.OperatedOffsetMin),
                ("@res", u.Result ?? string.Empty), ("@rm", u.Remark ?? string.Empty), ("@sid", u.SessionId),
                ("@anom", u.IsTimeAnomaly ? 1 : 0));
        }

        public static List<SoftwareUpdate> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM software_updates WHERE task_id = @tid ORDER BY rowid ASC;", Map, ("@tid", taskId));
        }
    }

    public static class IssueRepository
    {
        private static IssueRecord Map(SQLiteDataReader r)
        {
            return new IssueRecord
            {
                IssueId = r.S("issue_id"),
                TaskId = r.S("task_id"),
                TaskItemId = r["task_item_id"] == DBNull.Value ? null : r.S("task_item_id"),
                Title = r.S("title"),
                Description = r.S("description"),
                FoundBy = r.S("found_by"),
                FoundAtUtc = r["found_at_utc"] == DBNull.Value ? null : r.S("found_at_utc"),
                FoundOffsetMin = r.NI("found_offset_min"),
                Owner = r.S("owner"),
                Process = r.S("process"),
                RetestBy = r.S("retest_by"),
                RetestAtUtc = r["retest_at_utc"] == DBNull.Value ? null : r.S("retest_at_utc"),
                RetestOffsetMin = r.NI("retest_offset_min"),
                RetestResult = r.S("retest_result"),
                IsClosed = r.B("is_closed"),
                ClosedAtUtc = r["closed_at_utc"] == DBNull.Value ? null : r.S("closed_at_utc"),
                ClosedOffsetMin = r.NI("closed_offset_min"),
                CreatedBy = r.S("created_by"),
                CreatedAtUtc = r.S("created_at_utc"),
                CreatedAtOffsetMin = r.I("created_at_offset_min"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, IssueRecord i)
        {
            Sql.Exec(c, t,
                "INSERT INTO issues(issue_id, task_id, task_item_id, title, description, found_by, found_at_utc, found_offset_min, owner, process, retest_by, retest_at_utc, retest_offset_min, retest_result, is_closed, closed_at_utc, closed_offset_min, created_by, created_at_utc, created_at_offset_min, is_time_anomaly) " +
                "VALUES(@id, @tid, @iid, @title, @desc, @fb, @fat, @foff, @owner, @proc, '', NULL, NULL, '', 0, NULL, NULL, @cby, @cat, @coff, @anom);",
                ("@id", i.IssueId), ("@tid", i.TaskId), ("@iid", i.TaskItemId), ("@title", i.Title), ("@desc", i.Description ?? string.Empty),
                ("@fb", i.FoundBy ?? string.Empty), ("@fat", i.FoundAtUtc), ("@foff", i.FoundOffsetMin),
                ("@owner", i.Owner ?? string.Empty), ("@proc", i.Process ?? string.Empty),
                ("@cby", i.CreatedBy), ("@cat", i.CreatedAtUtc), ("@coff", i.CreatedAtOffsetMin), ("@anom", i.IsTimeAnomaly ? 1 : 0));
        }

        public static IssueRecord GetById(SQLiteConnection c, SQLiteTransaction t, string issueId)
        {
            var list = Sql.Query(c, t, "SELECT * FROM issues WHERE issue_id = @id;", Map, ("@id", issueId));
            return list.Count > 0 ? list[0] : null;
        }

        public static List<IssueRecord> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM issues WHERE task_id = @tid ORDER BY rowid ASC;", Map, ("@tid", taskId));
        }

        public static void UpdateProcess(SQLiteConnection c, SQLiteTransaction t, string issueId, string process)
        {
            Sql.Exec(c, t, "UPDATE issues SET process = @p WHERE issue_id = @id;", ("@p", process ?? string.Empty), ("@id", issueId));
        }

        public static void UpdateRetest(SQLiteConnection c, SQLiteTransaction t, string issueId, string retestBy, string retestAtUtc, int retestOffset, string retestResult)
        {
            Sql.Exec(c, t,
                "UPDATE issues SET retest_by = @by, retest_at_utc = @at, retest_offset_min = @off, retest_result = @res WHERE issue_id = @id;",
                ("@by", retestBy ?? string.Empty), ("@at", retestAtUtc), ("@off", retestOffset), ("@res", retestResult ?? string.Empty), ("@id", issueId));
        }

        public static void Close(SQLiteConnection c, SQLiteTransaction t, string issueId, string closedAtUtc, int closedOffset)
        {
            Sql.Exec(c, t, "UPDATE issues SET is_closed = 1, closed_at_utc = @at, closed_offset_min = @off WHERE issue_id = @id;",
                ("@at", closedAtUtc), ("@off", closedOffset), ("@id", issueId));
        }
    }

    public static class IssueLogRepository
    {
        private static IssueLog Map(SQLiteDataReader r)
        {
            return new IssueLog
            {
                LogId = r.S("log_id"),
                IssueId = r.S("issue_id"),
                Action = r.S("action"),
                Detail = r.S("detail"),
                OperatorUserId = r.S("operator_user_id"),
                SessionId = r["session_id"] == DBNull.Value ? null : r.S("session_id"),
                AtUtc = r.S("at_utc"),
                AtOffsetMin = r.I("at_offset_min"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, IssueLog l)
        {
            Sql.Exec(c, t,
                "INSERT INTO issue_logs(log_id, issue_id, action, detail, operator_user_id, session_id, at_utc, at_offset_min, is_time_anomaly) " +
                "VALUES(@id, @iid, @act, @detail, @op, @sid, @at, @off, @anom);",
                ("@id", l.LogId), ("@iid", l.IssueId), ("@act", l.Action), ("@detail", l.Detail ?? string.Empty),
                ("@op", l.OperatorUserId), ("@sid", l.SessionId), ("@at", l.AtUtc), ("@off", l.AtOffsetMin), ("@anom", l.IsTimeAnomaly ? 1 : 0));
        }

        public static List<IssueLog> ListByIssue(SQLiteConnection c, SQLiteTransaction t, string issueId)
        {
            return Sql.Query(c, t, "SELECT * FROM issue_logs WHERE issue_id = @iid ORDER BY rowid ASC;", Map, ("@iid", issueId));
        }

        public static List<IssueLog> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t,
                "SELECT l.* FROM issue_logs l INNER JOIN issues i ON i.issue_id = l.issue_id WHERE i.task_id = @tid ORDER BY l.rowid ASC;",
                Map, ("@tid", taskId));
        }
    }

    public static class AttachmentRepository
    {
        private static Attachment Map(SQLiteDataReader r)
        {
            return new Attachment
            {
                AttachmentId = r.S("attachment_id"),
                TaskId = r.S("task_id"),
                TaskItemId = r["task_item_id"] == DBNull.Value ? null : r.S("task_item_id"),
                UpdateId = r["update_id"] == DBNull.Value ? null : r.S("update_id"),
                IssueId = r["issue_id"] == DBNull.Value ? null : r.S("issue_id"),
                FileName = r.S("file_name"),
                RelativePath = r.S("relative_path"),
                FileSize = r.L("file_size"),
                FileExt = r.S("file_ext"),
                Sha256 = r.S("sha256"),
                Note = r.S("note"),
                AddedBy = r.S("added_by"),
                AddedAtUtc = r.S("added_at_utc"),
                AddedAtOffsetMin = r.I("added_at_offset_min"),
                SessionId = r["session_id"] == DBNull.Value ? null : r.S("session_id"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, Attachment a)
        {
            Sql.Exec(c, t,
                "INSERT INTO attachments(attachment_id, task_id, task_item_id, update_id, issue_id, file_name, relative_path, file_size, file_ext, sha256, note, added_by, added_at_utc, added_at_offset_min, session_id, is_time_anomaly) " +
                "VALUES(@id, @tid, @iid, @uid, @isid, @fn, @rp, @fs, @ext, @sha, @note, @by, @at, @off, @sid, @anom);",
                ("@id", a.AttachmentId), ("@tid", a.TaskId), ("@iid", a.TaskItemId), ("@uid", a.UpdateId), ("@isid", a.IssueId),
                ("@fn", a.FileName), ("@rp", a.RelativePath), ("@fs", a.FileSize), ("@ext", a.FileExt ?? string.Empty),
                ("@sha", a.Sha256), ("@note", a.Note ?? string.Empty), ("@by", a.AddedBy), ("@at", a.AddedAtUtc),
                ("@off", a.AddedAtOffsetMin), ("@sid", a.SessionId), ("@anom", a.IsTimeAnomaly ? 1 : 0));
        }

        public static List<Attachment> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM attachments WHERE task_id = @tid ORDER BY rowid ASC;", Map, ("@tid", taskId));
        }
    }

    public static class DraftRepository
    {
        private static Draft Map(SQLiteDataReader r)
        {
            return new Draft
            {
                DraftId = r.S("draft_id"),
                UserId = r.S("user_id"),
                TaskId = r.S("task_id"),
                TaskItemId = r["task_item_id"] == DBNull.Value ? null : r.S("task_item_id"),
                Context = r.S("context"),
                Payload = r.S("payload"),
                UpdatedAtUtc = r.S("updated_at_utc"),
                UpdatedAtOffsetMin = r.I("updated_at_offset_min")
            };
        }

        /// <summary>严格按 user_id 查询草稿：其他用户永远查不到。</summary>
        public static Draft Get(SQLiteConnection c, SQLiteTransaction t, string userId, string taskId, string taskItemId, string context)
        {
            var list = Sql.Query(c, t,
                "SELECT * FROM item_drafts WHERE user_id = @u AND task_id = @t AND context = @ctx AND IFNULL(task_item_id, '') = @iid ORDER BY updated_at_utc DESC LIMIT 1;",
                Map, ("@u", userId), ("@t", taskId), ("@ctx", context), ("@iid", taskItemId ?? string.Empty));
            return list.Count > 0 ? list[0] : null;
        }

        public static Draft GetById(SQLiteConnection c, SQLiteTransaction t, string draftId)
        {
            var list = Sql.Query(c, t, "SELECT * FROM item_drafts WHERE draft_id = @id;", Map, ("@id", draftId));
            return list.Count > 0 ? list[0] : null;
        }

        public static List<Draft> ListByUserTask(SQLiteConnection c, SQLiteTransaction t, string userId, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM item_drafts WHERE user_id = @u AND task_id = @t ORDER BY updated_at_utc DESC;",
                Map, ("@u", userId), ("@t", taskId));
        }

        public static void Save(SQLiteConnection c, SQLiteTransaction t, Draft d)
        {
            Sql.Exec(c, t,
                "INSERT INTO item_drafts(draft_id, user_id, task_id, task_item_id, context, payload, updated_at_utc, updated_at_offset_min) " +
                "VALUES(@id, @u, @t, @iid, @ctx, @p, @at, @off) " +
                "ON CONFLICT(draft_id) DO UPDATE SET payload = excluded.payload, updated_at_utc = excluded.updated_at_utc, updated_at_offset_min = excluded.updated_at_offset_min;",
                ("@id", d.DraftId), ("@u", d.UserId), ("@t", d.TaskId), ("@iid", d.TaskItemId), ("@ctx", d.Context),
                ("@p", d.Payload), ("@at", d.UpdatedAtUtc), ("@off", d.UpdatedAtOffsetMin));
        }

        /// <summary>按 user_id 删除（提交/丢弃草稿），返回受影响行数；0 表示非本人草稿，无权提交。</summary>
        public static int DeleteOwn(SQLiteConnection c, SQLiteTransaction t, string draftId, string userId)
        {
            return Sql.Exec(c, t, "DELETE FROM item_drafts WHERE draft_id = @id AND user_id = @u;", ("@id", draftId), ("@u", userId));
        }
    }

    public static class ReportExportRepository
    {
        private static ReportExport Map(SQLiteDataReader r)
        {
            return new ReportExport
            {
                ExportId = r.S("export_id"),
                TaskId = r.S("task_id"),
                ArchiveNo = r.S("archive_no"),
                FileName = r.S("file_name"),
                RelativePath = r.S("relative_path"),
                FileSize = r.L("file_size"),
                PdfSha256 = r.S("pdf_sha256"),
                ContentSha256 = r.S("content_sha256"),
                ExportedBy = r.S("exported_by"),
                ExportedAtUtc = r.S("exported_at_utc"),
                ExportedAtOffsetMin = r.I("exported_at_offset_min"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, ReportExport e)
        {
            Sql.Exec(c, t,
                "INSERT INTO report_exports(export_id, task_id, archive_no, file_name, relative_path, file_size, pdf_sha256, content_sha256, exported_by, exported_at_utc, exported_at_offset_min, is_time_anomaly) " +
                "VALUES(@id, @tid, @ano, @fn, @rp, @fs, @psha, @csha, @by, @at, @off, @anom);",
                ("@id", e.ExportId), ("@tid", e.TaskId), ("@ano", e.ArchiveNo ?? string.Empty), ("@fn", e.FileName),
                ("@rp", e.RelativePath), ("@fs", e.FileSize), ("@psha", e.PdfSha256), ("@csha", e.ContentSha256),
                ("@by", e.ExportedBy), ("@at", e.ExportedAtUtc), ("@off", e.ExportedAtOffsetMin), ("@anom", e.IsTimeAnomaly ? 1 : 0));
        }

        public static List<ReportExport> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM report_exports WHERE task_id = @tid ORDER BY rowid DESC;", Map, ("@tid", taskId));
        }
    }
}
