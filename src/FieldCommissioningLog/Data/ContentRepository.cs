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
                OperationType = r.S("operation_type"),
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
                IsTimeAnomaly = r.B("is_time_anomaly"),
                Version = r.I("version"),
                UpdatedBy = r["updated_by"] == DBNull.Value ? null : r.S("updated_by"),
                UpdatedAtUtc = r["updated_at_utc"] == DBNull.Value ? null : r.S("updated_at_utc"),
                UpdatedOffsetMin = r.NI("updated_offset_min")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, SoftwareUpdate u)
        {
            Sql.Exec(c, t,
                "INSERT INTO software_updates(update_id, task_id, software_name, operation_type, old_version, new_version, update_content, old_product_model, new_product_model, install_path, backup_path, source_file_path, source_file_name, source_file_size, source_file_sha256, operator_user_id, operated_at_utc, operated_offset_min, result, remark, session_id, is_time_anomaly, version) " +
                "VALUES(@id, @tid, @name, @optype, @ov, @nv, @content, @oldm, @newm, @ipath, @bpath, @fpath, @fname, @fsize, @fsha, @op, @at, @off, @res, @rm, @sid, @anom, 1);",
                ("@id", u.UpdateId), ("@tid", u.TaskId), ("@name", u.SoftwareName), ("@optype", u.OperationType ?? string.Empty), ("@ov", u.OldVersion ?? string.Empty),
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

        public static SoftwareUpdate GetById(SQLiteConnection c, SQLiteTransaction t, string updateId)
        {
            var list = Sql.Query(c, t, "SELECT * FROM software_updates WHERE update_id = @id;", Map, ("@id", updateId));
            return list.Count > 0 ? list[0] : null;
        }

        public static void Update(SQLiteConnection c, SQLiteTransaction t, SoftwareUpdate u)
        {
            Sql.Exec(c, t,
                "UPDATE software_updates SET software_name = @name, operation_type = @optype, old_version = @ov, new_version = @nv, update_content = @content, old_product_model = @oldm, new_product_model = @newm, install_path = @ipath, backup_path = @bpath, result = @res, remark = @rm, version = @ver, updated_by = @ub, updated_at_utc = @uu, updated_offset_min = @uo WHERE update_id = @id;",
                ("@name", u.SoftwareName), ("@optype", u.OperationType ?? string.Empty), ("@ov", u.OldVersion ?? string.Empty), ("@nv", u.NewVersion ?? string.Empty),
                ("@content", u.UpdateContent ?? string.Empty), ("@oldm", u.OldProductModel ?? string.Empty),
                ("@newm", u.NewProductModel ?? string.Empty), ("@ipath", u.InstallPath ?? string.Empty),
                ("@bpath", u.BackupPath ?? string.Empty), ("@res", u.Result ?? string.Empty), ("@rm", u.Remark ?? string.Empty),
                ("@ver", u.Version), ("@ub", u.UpdatedBy), ("@uu", u.UpdatedAtUtc), ("@uo", u.UpdatedOffsetMin), ("@id", u.UpdateId));
        }
    }

    /// <summary>§7.6 软件更新履历的修改/补充历史（本机共享，不按账号隔离）。</summary>
    public static class SoftwareUpdateHistoryRepository
    {
        private static SoftwareUpdateHistory Map(SQLiteDataReader r)
        {
            return new SoftwareUpdateHistory
            {
                HistoryId = r.S("history_id"),
                UpdateId = r.S("update_id"),
                TaskId = r.S("task_id"),
                ChangeType = r.S("change_type"),
                BeforeJson = r.S("before_json"),
                AfterJson = r.S("after_json"),
                ChangedFields = r.S("changed_fields"),
                Supplement = r.S("supplement"),
                Reason = r.S("reason"),
                OperatorUserId = r.S("operator_user_id"),
                SessionId = r["session_id"] == DBNull.Value ? null : r.S("session_id"),
                ChangedAtUtc = r.S("changed_at_utc"),
                ChangedOffsetMin = r.I("changed_offset_min"),
                VersionAfter = r.I("version_after"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, SoftwareUpdateHistory h)
        {
            Sql.Exec(c, t,
                "INSERT INTO software_update_history(history_id, update_id, task_id, change_type, before_json, after_json, changed_fields, supplement, reason, operator_user_id, session_id, changed_at_utc, changed_offset_min, version_after, is_time_anomaly) " +
                "VALUES(@id, @uid, @tid, @type, @before, @after, @fields, @sup, @reason, @op, @sid, @at, @off, @ver, @anom);",
                ("@id", h.HistoryId), ("@uid", h.UpdateId), ("@tid", h.TaskId), ("@type", h.ChangeType),
                ("@before", h.BeforeJson ?? "{}"), ("@after", h.AfterJson ?? "{}"), ("@fields", h.ChangedFields ?? string.Empty),
                ("@sup", h.Supplement ?? string.Empty), ("@reason", h.Reason ?? string.Empty), ("@op", h.OperatorUserId),
                ("@sid", h.SessionId), ("@at", h.ChangedAtUtc), ("@off", h.ChangedOffsetMin),
                ("@ver", h.VersionAfter), ("@anom", h.IsTimeAnomaly ? 1 : 0));
        }

        public static List<SoftwareUpdateHistory> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM software_update_history WHERE task_id = @tid ORDER BY changed_at_utc ASC, rowid ASC;", Map, ("@tid", taskId));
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

        public static List<Attachment> ListAll(SQLiteConnection c, SQLiteTransaction t)
        {
            return Sql.Query(c, t, "SELECT * FROM attachments ORDER BY rowid ASC;", Map);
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
                IsTimeAnomaly = r.B("is_time_anomaly"),
                Status = r.S("status"),
                ErrorText = r.S("error_text"),
                SignatureId = r.S("signature_id"),
                ReportVersion = r.I("report_version")
            };
        }

        public const string StatusPending = "pending";
        public const string StatusDone = "done";
        public const string StatusFailed = "failed";

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, ReportExport e)
        {
            Sql.Exec(c, t,
                "INSERT INTO report_exports(export_id, task_id, archive_no, file_name, relative_path, file_size, pdf_sha256, content_sha256, exported_by, exported_at_utc, exported_at_offset_min, is_time_anomaly, status, error_text, signature_id, report_version) " +
                "VALUES(@id, @tid, @ano, @fn, @rp, @fs, @psha, @csha, @by, @at, @off, @anom, @st, @err, @sig, @ver);",
                ("@id", e.ExportId), ("@tid", e.TaskId), ("@ano", e.ArchiveNo ?? string.Empty), ("@fn", e.FileName),
                ("@rp", e.RelativePath), ("@fs", e.FileSize), ("@psha", e.PdfSha256), ("@csha", e.ContentSha256),
                ("@by", e.ExportedBy), ("@at", e.ExportedAtUtc), ("@off", e.ExportedAtOffsetMin), ("@anom", e.IsTimeAnomaly ? 1 : 0),
                ("@st", string.IsNullOrEmpty(e.Status) ? StatusDone : e.Status), ("@err", e.ErrorText ?? string.Empty), ("@sig", e.SignatureId ?? string.Empty),
                ("@ver", e.ReportVersion));
        }

        /// <summary>正式完成的导出记录（待完成/失败记录不进入列表）。</summary>
        public static List<ReportExport> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM report_exports WHERE task_id = @tid AND status = 'done' ORDER BY rowid DESC;", Map, ("@tid", taskId));
        }

        public static ReportExport GetById(SQLiteConnection c, SQLiteTransaction t, string exportId)
        {
            var list = Sql.Query(c, t, "SELECT * FROM report_exports WHERE export_id = @id;", Map, ("@id", exportId));
            return list.Count > 0 ? list[0] : null;
        }

        public static List<ReportExport> ListByStatus(SQLiteConnection c, SQLiteTransaction t, string status)
        {
            return Sql.Query(c, t, "SELECT * FROM report_exports WHERE status = @st ORDER BY rowid;", Map, ("@st", status));
        }

        public static List<ReportExport> ListAll(SQLiteConnection c, SQLiteTransaction t)
        {
            return Sql.Query(c, t, "SELECT * FROM report_exports ORDER BY rowid;", Map);
        }

        public static void SetStatus(SQLiteConnection c, SQLiteTransaction t, string exportId, string status, string errorText)
        {
            Sql.Exec(c, t, "UPDATE report_exports SET status = @st, error_text = @err WHERE export_id = @id;",
                ("@st", status), ("@err", errorText ?? string.Empty), ("@id", exportId));
        }

        public static void SetSignature(SQLiteConnection c, SQLiteTransaction t, string exportId, string signatureId)
        {
            Sql.Exec(c, t, "UPDATE report_exports SET signature_id = @sig WHERE export_id = @id;",
                ("@sig", signatureId ?? string.Empty), ("@id", exportId));
        }

        public static void DeleteById(SQLiteConnection c, SQLiteTransaction t, string exportId)
        {
            Sql.Exec(c, t, "DELETE FROM report_exports WHERE export_id = @id;", ("@id", exportId));
        }

        public static bool FileNameExists(SQLiteConnection c, SQLiteTransaction t, string fileName)
        {
            return Sql.Query(c, t, "SELECT 1 AS x FROM report_exports WHERE file_name = @fn LIMIT 1;", r => 1, ("@fn", fileName)).Count > 0;
        }

        /// <summary>下一个报告版本号：同一任务已有导出版本的最大值 + 1（版本只增不减，旧版本保留）。</summary>
        public static int NextVersion(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return (int)Sql.Long(c, t, "SELECT COALESCE(MAX(report_version), 0) FROM report_exports WHERE task_id = @tid;", ("@tid", taskId)) + 1;
        }
    }

    public static class ReportSignatureRepository
    {
        private static ReportSignature Map(SQLiteDataReader r)
        {
            return new ReportSignature
            {
                SignatureId = r.S("signature_id"),
                TaskId = r.S("task_id"),
                ReportExportId = r.S("report_export_id"),
                UserId = r.S("user_id"),
                SignerName = r.S("signer_name"),
                SignerEmployeeNo = r.S("signer_employee_no"),
                SnapshotSha256 = r.S("snapshot_sha256"),
                SignedAtUtc = r.S("signed_at_utc"),
                SignedAtOffsetMin = r.I("signed_at_offset_min"),
                ReportVersion = r.I("report_version"),
                Png = r["png"] == DBNull.Value ? null : (byte[])r["png"],
                Note = r.S("note"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, ReportSignature s)
        {
            Sql.Exec(c, t,
                "INSERT INTO report_signatures(signature_id, task_id, report_export_id, user_id, signer_name, signer_employee_no, snapshot_sha256, signed_at_utc, signed_at_offset_min, report_version, png, note, is_time_anomaly) " +
                "VALUES(@id, @tid, @eid, @uid, @nm, @no, @sha, @at, @off, @ver, @png, @note, @anom);",
                ("@id", s.SignatureId), ("@tid", s.TaskId), ("@eid", s.ReportExportId ?? string.Empty), ("@uid", s.UserId),
                ("@nm", s.SignerName ?? string.Empty), ("@no", s.SignerEmployeeNo ?? string.Empty), ("@sha", s.SnapshotSha256 ?? string.Empty),
                ("@at", s.SignedAtUtc ?? string.Empty), ("@off", s.SignedAtOffsetMin), ("@ver", s.ReportVersion),
                ("@png", (object)s.Png ?? DBNull.Value), ("@note", s.Note ?? string.Empty), ("@anom", s.IsTimeAnomaly ? 1 : 0));
        }

        public static ReportSignature GetById(SQLiteConnection c, SQLiteTransaction t, string signatureId)
        {
            var list = Sql.Query(c, t, "SELECT * FROM report_signatures WHERE signature_id = @id;", Map, ("@id", signatureId));
            return list.Count > 0 ? list[0] : null;
        }

        public static List<ReportSignature> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM report_signatures WHERE task_id = @tid ORDER BY rowid DESC;", Map, ("@tid", taskId));
        }

        public static List<ReportSignature> ListByExport(SQLiteConnection c, SQLiteTransaction t, string exportId)
        {
            return Sql.Query(c, t, "SELECT * FROM report_signatures WHERE report_export_id = @eid ORDER BY rowid DESC;", Map, ("@eid", exportId ?? string.Empty));
        }

        public static void DeleteByExport(SQLiteConnection c, SQLiteTransaction t, string exportId)
        {
            Sql.Exec(c, t, "DELETE FROM report_signatures WHERE report_export_id = @eid;", ("@eid", exportId ?? string.Empty));
        }
    }

    public static class ArchiveExportRepository
    {
        private static ArchiveExportRecord Map(SQLiteDataReader r)
        {
            return new ArchiveExportRecord
            {
                ArchiveId = r.S("archive_id"),
                TaskId = r.S("task_id"),
                FileName = r.S("file_name"),
                RelativePath = r.S("relative_path"),
                FileSize = r.L("file_size"),
                ArchiveSha256 = r.S("archive_sha256"),
                FormatVersion = r.S("format_version"),
                ManifestSha256 = r.S("manifest_sha256"),
                ReportFileName = r.S("report_file_name"),
                IntegrityOk = r.B("integrity_ok"),
                SignatureStatus = r.S("signature_status"),
                ExportedBy = r.S("exported_by"),
                ExportedAtUtc = r.S("exported_at_utc"),
                ExportedAtOffsetMin = r.I("exported_at_offset_min"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, ArchiveExportRecord e)
        {
            Sql.Exec(c, t,
                "INSERT INTO archive_exports(archive_id, task_id, file_name, relative_path, file_size, archive_sha256, format_version, manifest_sha256, report_file_name, integrity_ok, signature_status, exported_by, exported_at_utc, exported_at_offset_min, is_time_anomaly) " +
                "VALUES(@id, @tid, @fn, @rp, @fs, @sha, @fv, @msha, @rfn, @ok, @sig, @by, @at, @off, @anom);",
                ("@id", e.ArchiveId), ("@tid", e.TaskId), ("@fn", e.FileName), ("@rp", e.RelativePath), ("@fs", e.FileSize),
                ("@sha", e.ArchiveSha256 ?? string.Empty), ("@fv", e.FormatVersion ?? string.Empty), ("@msha", e.ManifestSha256 ?? string.Empty),
                ("@rfn", e.ReportFileName ?? string.Empty), ("@ok", e.IntegrityOk ? 1 : 0), ("@sig", e.SignatureStatus ?? string.Empty),
                ("@by", e.ExportedBy), ("@at", e.ExportedAtUtc ?? string.Empty), ("@off", e.ExportedAtOffsetMin), ("@anom", e.IsTimeAnomaly ? 1 : 0));
        }

        public static List<ArchiveExportRecord> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM archive_exports WHERE task_id = @tid ORDER BY rowid DESC;", Map, ("@tid", taskId));
        }

        public static ArchiveExportRecord GetById(SQLiteConnection c, SQLiteTransaction t, string archiveId)
        {
            var list = Sql.Query(c, t, "SELECT * FROM archive_exports WHERE archive_id = @id;", Map, ("@id", archiveId));
            return list.Count > 0 ? list[0] : null;
        }

        public static bool FileNameExists(SQLiteConnection c, SQLiteTransaction t, string fileName)
        {
            return Sql.Query(c, t, "SELECT 1 AS x FROM archive_exports WHERE file_name = @fn LIMIT 1;", r => 1, ("@fn", fileName)).Count > 0;
        }

        public static List<ArchiveExportRecord> ListAll(SQLiteConnection c, SQLiteTransaction t)
        {
            return Sql.Query(c, t, "SELECT * FROM archive_exports ORDER BY rowid;", Map);
        }
    }

    /// <summary>§7.5 个人变更/补充记录（只插入，不更新、不删除）。</summary>
    public static class ItemChangeRepository
    {
        private static ItemChangeRecord Map(SQLiteDataReader r)
        {
            return new ItemChangeRecord
            {
                ChangeId = r.S("change_id"),
                TaskId = r.S("task_id"),
                TaskItemId = r.S("task_item_id"),
                ChangeType = r.S("change_type"),
                BeforeJson = r.S("before_json"),
                AfterJson = r.S("after_json"),
                ChangedFields = r.S("changed_fields"),
                Supplement = r.S("supplement"),
                Reason = r.S("reason"),
                OperatorUserId = r.S("operator_user_id"),
                SessionId = r.S("session_id"),
                ChangedAtUtc = r.S("changed_at_utc"),
                ChangedOffsetMin = r.I("changed_offset_min"),
                VersionAfter = r.I("version_after"),
                IsTimeAnomaly = r.B("is_time_anomaly")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, ItemChangeRecord m)
        {
            Sql.Exec(c, t,
                "INSERT INTO item_changes(change_id, task_id, task_item_id, change_type, before_json, after_json, changed_fields, supplement, reason, operator_user_id, session_id, changed_at_utc, changed_offset_min, version_after, is_time_anomaly) " +
                "VALUES(@id, @tid, @iid, @type, @before, @after, @fields, @sup, @reason, @op, @sid, @at, @off, @ver, @anom);",
                ("@id", m.ChangeId), ("@tid", m.TaskId), ("@iid", m.TaskItemId), ("@type", m.ChangeType),
                ("@before", m.BeforeJson ?? "{}"), ("@after", m.AfterJson ?? "{}"), ("@fields", m.ChangedFields ?? string.Empty),
                ("@sup", m.Supplement ?? string.Empty), ("@reason", m.Reason ?? string.Empty), ("@op", m.OperatorUserId),
                ("@sid", m.SessionId), ("@at", m.ChangedAtUtc), ("@off", m.ChangedOffsetMin),
                ("@ver", m.VersionAfter), ("@anom", m.IsTimeAnomaly ? 1 : 0));
        }

        public static List<ItemChangeRecord> ListByTask(SQLiteConnection c, SQLiteTransaction t, string taskId)
        {
            return Sql.Query(c, t, "SELECT * FROM item_changes WHERE task_id = @tid ORDER BY changed_at_utc ASC, rowid ASC;", Map, ("@tid", taskId));
        }

        public static List<ItemChangeRecord> ListByItem(SQLiteConnection c, SQLiteTransaction t, string taskItemId)
        {
            return Sql.Query(c, t, "SELECT * FROM item_changes WHERE task_item_id = @iid ORDER BY changed_at_utc ASC, rowid ASC;", Map, ("@iid", taskItemId));
        }

        /// <summary>该条目已有的最大个人变更版本号（无记录时返回 0）。</summary>
        public static int MaxVersionAfter(SQLiteConnection c, SQLiteTransaction t, string taskItemId)
        {
            return Sql.Int(c, t, "SELECT COALESCE(MAX(version_after), 0) FROM item_changes WHERE task_item_id = @iid;", ("@iid", taskItemId));
        }
    }
}
