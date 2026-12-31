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
        /// <summary>所属项目（一个项目可包含多个机台任务；不同人可负责不同机台；一个人可经手多个项目）。</summary>
        public string ProjectName { get; set; }
        public string Equipment { get; set; }
        public string OldProductModel { get; set; }
        public string NewProductModel { get; set; }
        /// <summary>产品型号：兼容旧数据的原/新两个字段，界面/导出统一只展示单一产品型号（优先新产品型号）。</summary>
        public string ProductModelText
        {
            get { return !string.IsNullOrEmpty(NewProductModel) ? NewProductModel : (OldProductModel ?? string.Empty); }
        }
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
        /// <summary>标准源列“默认检查此功能”：true=是，false=否，null=未指定（保留 Excel 空白语义，不推断）。</summary>
        public bool? DefaultCheck { get; set; }
        /// <summary>标准源列“默认必加项”：true=是，false=否，null=未指定（保留 Excel 空白语义，不推断）。</summary>
        public bool? DefaultRequired { get; set; }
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
        /// <summary>§7.5 来源基线 / 个人新增初始快照（JSON，写入后不可被普通业务编辑改写）。</summary>
        public string OriginJson { get; set; }
    }

    /// <summary>§7.5 个人变更/补充记录：对条目内容的修订或补充，保留完整前后快照、原因、账号与时间。</summary>
    public sealed class ItemChangeRecord
    {
        public string ChangeId { get; set; }
        public string TaskId { get; set; }
        public string TaskItemId { get; set; }
        public string ChangeType { get; set; }
        public string BeforeJson { get; set; }
        public string AfterJson { get; set; }
        public string ChangedFields { get; set; }
        public string Supplement { get; set; }
        public string Reason { get; set; }
        public string OperatorUserId { get; set; }
        public string SessionId { get; set; }
        public string ChangedAtUtc { get; set; }
        public int ChangedOffsetMin { get; set; }
        public int VersionAfter { get; set; }
        public bool IsTimeAnomaly { get; set; }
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

    /// <summary>软件更新操作类型（标准清单 §4.1）：安装 / 升级 / 降级 / 回滚 / 配置变更。</summary>
    public static class SoftwareUpdateOperations
    {
        public const string Install = "安装";
        public const string Upgrade = "升级";
        public const string Downgrade = "降级";
        public const string Rollback = "回滚";
        public const string ConfigChange = "配置变更";

        public static readonly string[] All = { Install, Upgrade, Downgrade, Rollback, ConfigChange };
        private static readonly string[] VersionOps = { Install, Upgrade, Downgrade };
        public static readonly string[] Results = { "成功", "失败", "已回滚" };

        public static bool IsValid(string op)
        {
            return !string.IsNullOrWhiteSpace(op) && Array.IndexOf(All, op.Trim()) >= 0;
        }

        /// <summary>仅 安装/升级/降级 涉及版本变化，表单显示原版本/新版本。</summary>
        public static bool HasVersionChange(string op)
        {
            return !string.IsNullOrWhiteSpace(op) && Array.IndexOf(VersionOps, op.Trim()) >= 0;
        }

        public static string Display(string op)
        {
            return string.IsNullOrWhiteSpace(op) ? "未指定" : op.Trim();
        }

        /// <summary>兼容旧调用与旧数据：未指定操作类型时按版本字段推断（不覆盖显式指定的合法值）。</summary>
        public static string NormalizeOrInfer(string op, string oldVersion, string newVersion)
        {
            if (IsValid(op)) return op.Trim();
            bool hasOld = !string.IsNullOrWhiteSpace(oldVersion);
            bool hasNew = !string.IsNullOrWhiteSpace(newVersion);
            if (hasOld && hasNew) return Upgrade;
            if (!hasOld && hasNew) return Install;
            return ConfigChange;
        }
    }

    public sealed class SoftwareUpdate
    {
        public string UpdateId { get; set; }
        public string TaskId { get; set; }
        public string SoftwareName { get; set; }
        /// <summary>操作类型：安装 / 升级 / 降级 / 回滚 / 配置变更（旧数据为空表示未指定）。</summary>
        public string OperationType { get; set; }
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
        /// <summary>§7.6 本机共享更新履历的当前版本与最后变更信息（原创建操作人/时间保持不变）。</summary>
        public int Version { get; set; }
        public string UpdatedBy { get; set; }
        public string UpdatedAtUtc { get; set; }
        public int? UpdatedOffsetMin { get; set; }
    }

    /// <summary>§7.6 软件更新履历的修改/补充历史（本机所有账号可见，记录操作人/时间/前后值）。</summary>
    public sealed class SoftwareUpdateHistory
    {
        public string HistoryId { get; set; }
        public string UpdateId { get; set; }
        public string TaskId { get; set; }
        public string ChangeType { get; set; }
        public string BeforeJson { get; set; }
        public string AfterJson { get; set; }
        public string ChangedFields { get; set; }
        public string Supplement { get; set; }
        public string Reason { get; set; }
        public string OperatorUserId { get; set; }
        public string SessionId { get; set; }
        public string ChangedAtUtc { get; set; }
        public int ChangedOffsetMin { get; set; }
        public int VersionAfter { get; set; }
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
        /// <summary>发布状态：pending（已渲染待落库/待移动）→ done（正式完成）；failed 仅保留给可追踪的失败记录。</summary>
        public string Status { get; set; }
        public string ErrorText { get; set; }
        public string SignatureId { get; set; }
        /// <summary>报告版本号：同一任务每次成功生成递增（R1、R2…），不覆盖旧版本。</summary>
        public int ReportVersion { get; set; }
    }

    /// <summary>现场手写签名记录（软件内部现场确认，非 CA / 法定电子签名）；每次签署生成新记录，不覆盖旧记录。</summary>
    public sealed class ReportSignature
    {
        public string SignatureId { get; set; }
        public string TaskId { get; set; }
        public string ReportExportId { get; set; }
        public string UserId { get; set; }
        public string SignerName { get; set; }
        public string SignerEmployeeNo { get; set; }
        public string SnapshotSha256 { get; set; }
        public string SignedAtUtc { get; set; }
        public int SignedAtOffsetMin { get; set; }
        public int ReportVersion { get; set; }
        public byte[] Png { get; set; }
        public string Note { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    /// <summary>.fclogx 归档导出记录（本机登记；文件位于 Archives/）。</summary>
    public sealed class ArchiveExportRecord
    {
        public string ArchiveId { get; set; }
        public string TaskId { get; set; }
        public string FileName { get; set; }
        public string RelativePath { get; set; }
        public long FileSize { get; set; }
        public string ArchiveSha256 { get; set; }
        public string FormatVersion { get; set; }
        public string ManifestSha256 { get; set; }
        public string ReportFileName { get; set; }
        public bool IntegrityOk { get; set; }
        public string SignatureStatus { get; set; }
        public string ExportedBy { get; set; }
        public string ExportedAtUtc { get; set; }
        public int ExportedAtOffsetMin { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }
}
