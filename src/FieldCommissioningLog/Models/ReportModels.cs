using System;
using System.Collections.Generic;

namespace FieldCommissioningLog.Models
{
    public sealed class ReportStatsInfo
    {
        public int TotalItems { get; set; }
        public int ActiveItems { get; set; }
        public int InactiveItems { get; set; }
        public int ActiveCompleted { get; set; }
        public int ActiveNotCompleted { get; set; }
        public int ActiveAbnormal { get; set; }
        public int ActiveNotApplicable { get; set; }
        public int ActiveNotRecorded { get; set; }
        public int EventCount { get; set; }
        public int BackfillCount { get; set; }
        public int AnomalyCount { get; set; }
        public int ReviewCount { get; set; }
        public int ReviewPass { get; set; }
        public int ReviewFail { get; set; }
        public int UpdateCount { get; set; }
        public int IssueCount { get; set; }
        public int OpenIssueCount { get; set; }
        public int AttachmentCount { get; set; }
        public int AttachmentMissingCount { get; set; }
    }

    public sealed class ReportBatchRow
    {
        public string TimeText { get; set; }
        public string ModeText { get; set; }
        public string FileName { get; set; }
        public string SizeText { get; set; }
        public string OperatorText { get; set; }
        public string Summary { get; set; }
        public string Sha256 { get; set; }
        public string Note { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class ReportParticipant
    {
        public string Name { get; set; }
        public string EmployeeNo { get; set; }
        public string DeptPost { get; set; }
        public int ActionCount { get; set; }
        public string FirstActionText { get; set; }
        public string LastActionText { get; set; }
    }

    public sealed class ReportSessionRow
    {
        public string UserName { get; set; }
        public string EmployeeNo { get; set; }
        public string LoginText { get; set; }
        public string LockText { get; set; }
        public string UnlockText { get; set; }
        public string LogoutText { get; set; }
        public string ReasonText { get; set; }
    }

    public sealed class ReportItemRow
    {
        public string TaskItemId { get; set; }
        public string CheckCode { get; set; }
        public string Category { get; set; }
        public string Name { get; set; }
        public string Standard { get; set; }
        /// <summary>默认检查此功能（是 / 否 / 未指定）。</summary>
        public string DefaultCheckText { get; set; }
        /// <summary>默认必加项（是 / 否 / 未指定）。</summary>
        public string DefaultRequiredText { get; set; }
        public string StatusText { get; set; }
        public string ReviewText { get; set; }
        public string SourceText { get; set; }
        public string ActiveText { get; set; }
        public string Remark { get; set; }
        /// <summary>§7.5 来源基线（导入原文/个人新增初始值）与个人变更/补充记录（与界面/XLSX 同口径）。</summary>
        public string OriginText { get; set; }
        public string ChangesText { get; set; }
        public int ChangeCount { get; set; }
        public bool IsActive { get; set; }
        public bool HasTimeAnomaly { get; set; }
    }

    public sealed class ReportEventRow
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
        public bool IsTimeAnomaly { get; set; }
        public bool IsBackfill { get; set; }
    }

    public sealed class ReportReviewRow
    {
        public string TimeText { get; set; }
        public string Code { get; set; }
        public string Name { get; set; }
        public string ResultText { get; set; }
        public string Remark { get; set; }
        public string ReviewerText { get; set; }
        public string FlagsText { get; set; }
    }

    public sealed class ReportUpdateRow
    {
        public string TimeText { get; set; }
        public string SoftwareName { get; set; }
        public string OperationText { get; set; }
        public string VersionText { get; set; }
        public string ModelText { get; set; }
        public string PathsText { get; set; }
        public string OperatorText { get; set; }
        public string ResultText { get; set; }
        public string FileText { get; set; }
        public string Remark { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    public sealed class ReportIssueLogRow
    {
        public string TimeText { get; set; }
        public string ActionText { get; set; }
        public string Detail { get; set; }
        public string OperatorText { get; set; }
        public string FlagsText { get; set; }
    }

    public sealed class ReportIssueRow
    {
        public string Title { get; set; }
        public string MetaText { get; set; }
        public string Description { get; set; }
        public string ProcessText { get; set; }
        public string RetestText { get; set; }
        public string CloseText { get; set; }
        public bool IsClosed { get; set; }
        public string StatusText { get { return IsClosed ? "已关闭" : "处理中"; } }
        public List<ReportIssueLogRow> Logs { get; set; }

        public ReportIssueRow()
        {
            Logs = new List<ReportIssueLogRow>();
        }
    }

    public sealed class ReportAttachmentRow
    {
        public string FileName { get; set; }
        public string LinkText { get; set; }
        public string SizeText { get; set; }
        public string AddedByText { get; set; }
        public string TimeText { get; set; }
        public string Sha256 { get; set; }
        public string PathText { get; set; }
        public string StatusText { get; set; }
        public string FullPath { get; set; }
        public long SizeBytes { get; set; }
        public bool Exists { get; set; }
        public bool IsImage { get; set; }
    }

    public sealed class ReportData
    {
        public string ExportId { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public List<KeyValuePair<string, string>> TaskFields { get; set; }
        public List<KeyValuePair<string, string>> ReportFields { get; set; }
        public ReportStatsInfo Stats { get; set; }
        public List<ReportBatchRow> Batches { get; set; }
        public List<ReportParticipant> Participants { get; set; }
        public List<ReportSessionRow> Sessions { get; set; }
        public List<ReportItemRow> Items { get; set; }
        public List<ReportEventRow> Events { get; set; }
        public List<ReportReviewRow> Reviews { get; set; }
        public List<ReportUpdateRow> Updates { get; set; }
        public List<ReportIssueRow> Issues { get; set; }
        public List<ReportAttachmentRow> Attachments { get; set; }
        public List<string> AnomalyLines { get; set; }
        public List<string> BackfillLines { get; set; }
        public string ExporterName { get; set; }
        public string ExporterEmployeeNo { get; set; }
        public string ExportTimeText { get; set; }
        public string ArchiveNo { get; set; }
        public string ContentSha256 { get; set; }
        public string WatermarkText { get; set; }
        public string HeaderRightText { get; set; }
        public string FooterLeftText { get; set; }
        public string SidecarFileName { get; set; }
        public string FileSha256 { get; set; }
        /// <summary>预览数据快照摘要（业务数据 + 归档编号；不含导出动作字段）。签署与此摘要绑定。</summary>
        public string SnapshotSha256 { get; set; }
        public int ReportVersion { get; set; }
        public bool IsSigned { get; set; }
        public string SignatureId { get; set; }
        public string SignerName { get; set; }
        public string SignerEmployeeNo { get; set; }
        public string SignedTimeText { get; set; }
        public byte[] SignaturePng { get; set; }

        public ReportData()
        {
            TaskFields = new List<KeyValuePair<string, string>>();
            ReportFields = new List<KeyValuePair<string, string>>();
            Stats = new ReportStatsInfo();
            Batches = new List<ReportBatchRow>();
            Participants = new List<ReportParticipant>();
            Sessions = new List<ReportSessionRow>();
            Items = new List<ReportItemRow>();
            Events = new List<ReportEventRow>();
            Reviews = new List<ReportReviewRow>();
            Updates = new List<ReportUpdateRow>();
            Issues = new List<ReportIssueRow>();
            Attachments = new List<ReportAttachmentRow>();
            AnomalyLines = new List<string>();
            BackfillLines = new List<string>();
        }
    }
}
