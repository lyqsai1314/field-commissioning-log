using System;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>报告预览快照：真实数据 + 快照摘要 + 预计生成的报告版本号。</summary>
    public sealed class ReportPreview
    {
        public string TaskId { get; set; }
        public string ArchiveNo { get; set; }
        public ReportData Data { get; set; }
        public string SnapshotSha256 { get; set; }
        public int NextVersion { get; set; }
        public bool IsTimeAnomaly { get; set; }
    }

    /// <summary>预览后业务数据发生变化：禁止签署/导出与预览内容不一致的版本。</summary>
    public sealed class PreviewChangedException : InvalidOperationException
    {
        public PreviewChangedException(string message) : base(message)
        {
        }
    }
}
