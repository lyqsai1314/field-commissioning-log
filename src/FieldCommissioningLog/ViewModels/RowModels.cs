using System;
using System.Windows.Media;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.ViewModels
{
    public sealed class TaskRow
    {
        public string TaskId { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public string VersionText { get; set; }
        public string EquipmentText { get; set; }
        public string StatusText { get; set; }
        public Brush StatusFg { get; set; }
        public Brush StatusBg { get; set; }
        public string CreatedByText { get; set; }
        public string CreatedAtText { get; set; }
        public string ActiveCountText { get; set; }
        public string ArchiveNo { get; set; }
    }

    public sealed class ItemRow
    {
        public string TaskItemId { get; set; }
        public string CheckCode { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public string CheckStandard { get; set; }
        public string Post { get; set; }
        public string RequiredText { get; set; }
        /// <summary>默认检查：是 / 否 / 未指定。</summary>
        public string DefaultCheckText { get; set; }
        /// <summary>默认必加：是 / 否 / 未指定。</summary>
        public string DefaultRequiredText { get; set; }
        /// <summary>检测大类显示值（空值归入“未分类”）。</summary>
        public string CategoryText { get; set; }
        public string StatusText { get; set; }
        /// <summary>当前登录账号本人的执行状态（完成/未完成/异常/不适用；null=本人未记录）。</summary>
        public string UserStatus { get; set; }
        public Brush StatusFg { get; set; }
        public Brush StatusBg { get; set; }
        public string ReviewText { get; set; }
        public Brush ReviewFg { get; set; }
        public string SourceText { get; set; }
        public string OriginBadgeText { get; set; }
        public string OriginText { get; set; }
        public string ChangesText { get; set; }
        public int ChangeCount { get; set; }
        public bool CanModify { get; set; }
        public string ActiveText { get; set; }
        public Brush ActiveFg { get; set; }
        public Brush ActiveBg { get; set; }
        public string Remark { get; set; }
        public string OperatorText { get; set; }
        public string TimeText { get; set; }
        public string VersionText { get; set; }
        public string FlagsText { get; set; }
        public Brush FlagsFg { get; set; }
        public bool HasDraft { get; set; }
        public bool IsActive { get; set; }
        public TaskItem Raw { get; set; }
    }

    public sealed class EventRow
    {
        public string TimeText { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string EventText { get; set; }
        public string StatusChangeText { get; set; }
        public string ChangeText { get; set; }
        public string Remark { get; set; }
        public string OperatorText { get; set; }
        public string FlagsText { get; set; }
        public Brush FlagsFg { get; set; }
        public string ObjectText { get; set; }
        public string SummaryText { get; set; }
        public string DetailText { get; set; }
    }

    public sealed class ReviewRow
    {
        public string TimeText { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string ResultText { get; set; }
        public Brush ResultFg { get; set; }
        public Brush ResultBg { get; set; }
        public string Remark { get; set; }
        public string ReviewerText { get; set; }
        public string FlagsText { get; set; }
    }

    public sealed class UpdateRow
    {
        public string UpdateId { get; set; }
        public string TimeText { get; set; }
        public string SoftwareName { get; set; }
        public string OperationText { get; set; }
        public string VersionText { get; set; }
        public string ModelText { get; set; }
        public string InstallPath { get; set; }
        public string BackupPath { get; set; }
        public string OperatorText { get; set; }
        public string ResultText { get; set; }
        public string FileText { get; set; }
        public string Sha256 { get; set; }
        public string SourceFilePath { get; set; }
        public string Content { get; set; }
        public string Remark { get; set; }
        public int ChangeCount { get; set; }
        public string HistoryText { get; set; }
        public string FlagsText { get; set; }
        public Brush FlagsFg { get; set; }
    }

    public sealed class IssueRow
    {
        public string IssueId { get; set; }
        public string StatusText { get; set; }
        public Brush StatusFg { get; set; }
        public Brush StatusBg { get; set; }
        public string Title { get; set; }
        public string LinkText { get; set; }
        public string FoundText { get; set; }
        public string Owner { get; set; }
        public string RetestText { get; set; }
        public string ClosedText { get; set; }
        public string UpdateTimeText { get; set; }
        public string Description { get; set; }
        public string Process { get; set; }
        public IssueRecord Raw { get; set; }
    }

    public sealed class IssueLogRow
    {
        public string TimeText { get; set; }
        public string ActionText { get; set; }
        public string Detail { get; set; }
        public string OperatorText { get; set; }
        public string FlagsText { get; set; }
    }

    public sealed class AttachmentRow
    {
        public string AttachmentId { get; set; }
        public string FileName { get; set; }
        public string ExtText { get; set; }
        public string LinkText { get; set; }
        public string SizeText { get; set; }
        /// <summary>类型与大小合并列（例如 PNG · 70 KB）。</summary>
        public string TypeSizeText { get; set; }
        public string TimeText { get; set; }
        public string AddedByText { get; set; }
        public string Sha256 { get; set; }
        public string RelativePath { get; set; }
        public string PathText { get; set; }
        public string StatusText { get; set; }
        public Brush StatusFg { get; set; }
        public Brush StatusBg { get; set; }
        public Attachment Raw { get; set; }
    }

    public sealed class BatchRow
    {
        public string TimeText { get; set; }
        public string ModeText { get; set; }
        public string FileName { get; set; }
        public string SizeText { get; set; }
        public string OperatorText { get; set; }
        public string Summary { get; set; }
        public string Sha256 { get; set; }
        public string Note { get; set; }
        public string FlagsText { get; set; }
        public Brush FlagsFg { get; set; }
    }

    public sealed class ExportRow
    {
        public string TimeText { get; set; }
        public string ArchiveNo { get; set; }
        public string FileName { get; set; }
        public string ExporterText { get; set; }
        public string SizeText { get; set; }
        public string PdfSha256 { get; set; }
        public string ContentSha256 { get; set; }
        public string RelativePath { get; set; }
        public string AbsolutePath { get; set; }
        public string VerifyText { get; set; }
        public Brush VerifyFg { get; set; }
        public string FlagsText { get; set; }
        public string VersionText { get; set; }
        public string SignatureText { get; set; }
        public string SignerText { get; set; }
    }
}
