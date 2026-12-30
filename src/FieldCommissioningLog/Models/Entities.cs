using System;

namespace FieldCommissioningLog.Models
{
    public sealed class User
    {
        public string UserId { get; set; }
        public string Name { get; set; }
        public string EmployeeNo { get; set; }
        public string Department { get; set; }
        public string Position { get; set; }
        public string PasswordHash { get; set; }
        public string PasswordSalt { get; set; }
        public int Pbkdf2Iterations { get; set; }
        public string Pbkdf2Algorithm { get; set; }
        public bool IsDisabled { get; set; }
        public string CreatedAtUtc { get; set; }
        public int CreatedAtOffsetMin { get; set; }

        public string DepartmentPosition
        {
            get
            {
                var d = Department ?? string.Empty;
                var p = Position ?? string.Empty;
                if (d.Length > 0 && p.Length > 0) return d + " / " + p;
                return d.Length > 0 ? d : p;
            }
        }

        public string DisplayName
        {
            get { return (Name ?? string.Empty) + "（" + (EmployeeNo ?? string.Empty) + "）"; }
        }
    }

    public sealed class SessionRecord
    {
        public string SessionId { get; set; }
        public string UserId { get; set; }
        public string LoginAtUtc { get; set; }
        public int LoginOffsetMin { get; set; }
        public string LogoutAtUtc { get; set; }
        public int? LogoutOffsetMin { get; set; }
        public string LockAtUtc { get; set; }
        public int? LockOffsetMin { get; set; }
        public string UnlockAtUtc { get; set; }
        public int? UnlockOffsetMin { get; set; }
        public string EndReason { get; set; }
    }

    public sealed class CommissioningTask
    {
        public string TaskId { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public string Equipment { get; set; }
        public string OldProductModel { get; set; }
        public string NewProductModel { get; set; }
        public string TaskType { get; set; }
        public string ListVersion { get; set; }
        public string Department { get; set; }
        public string Remark { get; set; }
        public string CreatedBy { get; set; }
        public string CreatedAtUtc { get; set; }
        public int CreatedAtOffsetMin { get; set; }
        public string UpdatedAtUtc { get; set; }
        public int? UpdatedAtOffsetMin { get; set; }
        public string ArchiveNo { get; set; }
        public string ArchivedAtUtc { get; set; }
        public bool IsArchived { get; set; }
    }

    public sealed class ImportBatch
    {
        public string BatchId { get; set; }
        public string TaskId { get; set; }
        public string Mode { get; set; }
        public string SourceFileName { get; set; }
        public long SourceFileSize { get; set; }
        public string SourceFileSha256 { get; set; }
        public string OperatorUserId { get; set; }
        public string SessionId { get; set; }
        public string CreatedAtUtc { get; set; }
        public int CreatedAtOffsetMin { get; set; }
        public string Summary { get; set; }
        public string Note { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class TaskItem
    {
        public string TaskItemId { get; set; }
        public string TaskId { get; set; }
        public string CheckCode { get; set; }
        public string Post { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public string CheckStandard { get; set; }
        public bool IsRequired { get; set; }
        public int SortOrder { get; set; }
        public string DefaultRemark { get; set; }
        public string Source { get; set; }
        public bool IsActive { get; set; }
        public int Version { get; set; }
        public string CurrentStatus { get; set; }
        public string LastRemark { get; set; }
        public string LastOperatorUserId { get; set; }
        public string LastStatusAtUtc { get; set; }
        public int? LastStatusOffsetMin { get; set; }
        public string CreatedBy { get; set; }
        public string CreatedAtUtc { get; set; }
        public int CreatedAtOffsetMin { get; set; }
        public string UpdatedBy { get; set; }
        public string UpdatedAtUtc { get; set; }
        public int? UpdatedAtOffsetMin { get; set; }
        public string ImportBatchId { get; set; }
        public string VoidedAtUtc { get; set; }
        public int? VoidedOffsetMin { get; set; }
        public string VoidedBy { get; set; }
        public string VoidReason { get; set; }
    }

    public sealed class ItemEvent
    {
        public string EventId { get; set; }
        public string TaskId { get; set; }
        public string TaskItemId { get; set; }
        public string EventType { get; set; }
        public string OldStatus { get; set; }
        public string NewStatus { get; set; }
        public string OldValue { get; set; }
        public string NewValue { get; set; }
        public string Remark { get; set; }
        public string OperatorUserId { get; set; }
        public string SessionId { get; set; }
        public string EventAtUtc { get; set; }
        public int EventOffsetMin { get; set; }
        public bool IsBackfill { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class ItemReview
    {
        public string ReviewId { get; set; }
        public string TaskId { get; set; }
        public string TaskItemId { get; set; }
        public string ReviewResult { get; set; }
        public string ReviewRemark { get; set; }
        public string ReviewerUserId { get; set; }
        public string ReviewedAtUtc { get; set; }
        public int ReviewedOffsetMin { get; set; }
        public string SessionId { get; set; }
        public bool IsBackfill { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class SoftwareUpdate
    {
        public string UpdateId { get; set; }
        public string TaskId { get; set; }
        public string SoftwareName { get; set; }
        public string OldVersion { get; set; }
        public string NewVersion { get; set; }
        public string UpdateContent { get; set; }
        public string OldProductModel { get; set; }
        public string NewProductModel { get; set; }
        public string InstallPath { get; set; }
        public string BackupPath { get; set; }
        public string SourceFilePath { get; set; }
        public string SourceFileName { get; set; }
        public long SourceFileSize { get; set; }
        public string SourceFileSha256 { get; set; }
        public string OperatorUserId { get; set; }
        public string OperatedAtUtc { get; set; }
        public int OperatedOffsetMin { get; set; }
        public string Result { get; set; }
        public string Remark { get; set; }
        public string SessionId { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class IssueRecord
    {
        public string IssueId { get; set; }
        public string TaskId { get; set; }
        public string TaskItemId { get; set; }
        public string Title { get; set; }
        public string Description { get; set; }
        public string FoundBy { get; set; }
        public string FoundAtUtc { get; set; }
        public int? FoundOffsetMin { get; set; }
        public string Owner { get; set; }
        public string Process { get; set; }
        public string RetestBy { get; set; }
        public string RetestAtUtc { get; set; }
        public int? RetestOffsetMin { get; set; }
        public string RetestResult { get; set; }
        public bool IsClosed { get; set; }
        public string ClosedAtUtc { get; set; }
        public int? ClosedOffsetMin { get; set; }
        public string CreatedBy { get; set; }
        public string CreatedAtUtc { get; set; }
        public int CreatedAtOffsetMin { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class IssueLog
    {
        public string LogId { get; set; }
        public string IssueId { get; set; }
        public string Action { get; set; }
        public string Detail { get; set; }
        public string OperatorUserId { get; set; }
        public string SessionId { get; set; }
        public string AtUtc { get; set; }
        public int AtOffsetMin { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class Attachment
    {
        public string AttachmentId { get; set; }
        public string TaskId { get; set; }
        public string TaskItemId { get; set; }
        public string UpdateId { get; set; }
        public string IssueId { get; set; }
        public string FileName { get; set; }
        public string RelativePath { get; set; }
        public long FileSize { get; set; }
        public string FileExt { get; set; }
        public string Sha256 { get; set; }
        public string Note { get; set; }
        public string AddedBy { get; set; }
        public string AddedAtUtc { get; set; }
        public int AddedAtOffsetMin { get; set; }
        public string SessionId { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class Draft
    {
        public string DraftId { get; set; }
        public string UserId { get; set; }
        public string TaskId { get; set; }
        public string TaskItemId { get; set; }
        public string Context { get; set; }
        public string Payload { get; set; }
        public string UpdatedAtUtc { get; set; }
        public int UpdatedAtOffsetMin { get; set; }
    }

    public sealed class AuditEvent
    {
        public string AuditId { get; set; }
        public string UserId { get; set; }
        public string SessionId { get; set; }
        public string Action { get; set; }
        public string EntityType { get; set; }
        public string EntityId { get; set; }
        public string TaskId { get; set; }
        public string Detail { get; set; }
        public string OldValue { get; set; }
        public string NewValue { get; set; }
        public string Reason { get; set; }
        public string OccurredAtUtc { get; set; }
        public int OccurredOffsetMin { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class ReportExport
    {
        public string ExportId { get; set; }
        public string TaskId { get; set; }
        public string ArchiveNo { get; set; }
        public string FileName { get; set; }
        public string RelativePath { get; set; }
        public long FileSize { get; set; }
        public string PdfSha256 { get; set; }
        public string ContentSha256 { get; set; }
        public string ExportedBy { get; set; }
        public string ExportedAtUtc { get; set; }
        public int ExportedAtOffsetMin { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }
}
