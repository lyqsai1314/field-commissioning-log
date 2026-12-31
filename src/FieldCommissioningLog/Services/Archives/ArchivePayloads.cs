using System;
using System.Collections.Generic;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    // 归档内各 JSON 文件的结构（字段与现有模型/ReportData 一致，保留完整历史）

    public sealed class ArchiveTaskPayload
    {
        public string TaskId { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public string ArchiveNo { get; set; }
        public int ReportVersion { get; set; }
        public List<KeyValuePair<string, string>> TaskFields { get; set; }
        public List<KeyValuePair<string, string>> ReportFields { get; set; }
        public ReportStatsInfo Stats { get; set; }

        public ArchiveTaskPayload()
        {
            TaskFields = new List<KeyValuePair<string, string>>();
            ReportFields = new List<KeyValuePair<string, string>>();
        }
    }

    public sealed class ArchiveChecklistPayload
    {
        public List<ReportItemRow> Items { get; set; }
        /// <summary>原始检查项完整字段（用于只读展示与“导入为新任务/新副本”）。</summary>
        public List<TaskItem> TaskItems { get; set; }
        public ArchiveChecklistPayload() { Items = new List<ReportItemRow>(); TaskItems = new List<TaskItem>(); }
    }

    public sealed class ArchiveHistoryPayload
    {
        public List<ReportEventRow> Events { get; set; }
        public List<ReportReviewRow> Reviews { get; set; }
        public List<string> BackfillLines { get; set; }
        public List<string> AnomalyLines { get; set; }
        /// <summary>全部账号的个人内容修订/补充记录（来源层只读模型的修订层留档）；旧归档无此字段。</summary>
        public List<ItemChangeRecord> ItemChanges { get; set; }

        public ArchiveHistoryPayload()
        {
            Events = new List<ReportEventRow>();
            Reviews = new List<ReportReviewRow>();
            BackfillLines = new List<string>();
            AnomalyLines = new List<string>();
        }
    }

    public sealed class ArchiveMembersPayload
    {
        public List<ReportParticipant> Participants { get; set; }
        public List<ReportSessionRow> Sessions { get; set; }
        public ArchiveMembersPayload()
        {
            Participants = new List<ReportParticipant>();
            Sessions = new List<ReportSessionRow>();
        }
    }

    public sealed class ArchiveUpdatesPayload
    {
        public List<ReportUpdateRow> Updates { get; set; }
        public ArchiveUpdatesPayload() { Updates = new List<ReportUpdateRow>(); }
    }

    public sealed class ArchiveIssuesPayload
    {
        public List<ReportIssueRow> Issues { get; set; }
        public ArchiveIssuesPayload() { Issues = new List<ReportIssueRow>(); }
    }
}
