using System;
using System.Collections.Generic;

namespace FieldCommissioningLog.Models
{
    public sealed class TaskInfoDraft
    {
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public string ProjectName { get; set; }
        public string Equipment { get; set; }
        /// <summary>兼容旧字段：新导入统一写入单一产品型号（NewProductModel），不再区分原/新产品型号。</summary>
        public string OldProductModel { get; set; }
        public string NewProductModel { get; set; }
        public string ProductModel
        {
            get { return NewProductModel ?? string.Empty; }
            set { NewProductModel = value ?? string.Empty; }
        }
        public string TaskType { get; set; }
        public string ListVersion { get; set; }
        public string Department { get; set; }
        public string Remark { get; set; }

        public TaskInfoDraft Clone()
        {
            return (TaskInfoDraft)MemberwiseClone();
        }
    }

    public sealed class ImportError
    {
        public string Sheet { get; set; }
        public int Row { get; set; }
        public string Column { get; set; }
        public string Reason { get; set; }

        public string Describe()
        {
            string where = (Sheet ?? "") + (Row > 0 ? " 第" + Row + "行" : "") + (string.IsNullOrEmpty(Column) ? "" : " [" + Column + "]");
            return where + "：" + Reason;
        }
    }

    public sealed class ImportPreviewRow
    {
        public int ExcelRow { get; set; }
        public string CheckCode { get; set; }
        public bool IsTempCode { get; set; }
        public string Post { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public string CheckStandard { get; set; }
        /// <summary>兼容旧逻辑的“是否必做”；由 默认必加项 优先、默认检查此功能 次之推导，两列皆空为 false。</summary>
        public bool IsRequired { get; set; }
        /// <summary>“默认检查此功能”原值：是/否/未指定（null）。</summary>
        public bool? DefaultCheck { get; set; }
        /// <summary>“默认必加项”原值：是/否/未指定（null）。</summary>
        public bool? DefaultRequired { get; set; }
        public int SortOrder { get; set; }
        public string DefaultRemark { get; set; }

        /// <summary>New / Duplicate / Changed / InFileDuplicate。</summary>
        public string Classification { get; set; }
        public string MatchedTaskItemId { get; set; }
        public List<string> DiffFields { get; set; }

        public ImportPreviewRow()
        {
            DiffFields = new List<string>();
        }
    }

    public sealed class RemovedItemInfo
    {
        public string TaskItemId { get; set; }
        public string CheckCode { get; set; }
        public string ItemName { get; set; }
        public string CurrentStatus { get; set; }
    }

    public sealed class ImportPreview
    {
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public long FileSize { get; set; }
        public string Sha256 { get; set; }
        /// <summary>Standard（标准模板）/ Reference（参考清单单表）。</summary>
        public string SourceKind { get; set; }
        /// <summary>读取通道：ClosedXML（普通 XLSX）/ ExcelCOM（当前授权 Windows 用户 Excel 只读打开，如公司加密文档）。</summary>
        public string SourceChannel { get; set; }
        public string TemplateVersion { get; set; }
        /// <summary>参考清单没有任务信息工作表时为 false，需要在预览窗口补填任务编号/名称。</summary>
        public bool TaskInfoFromFile { get; set; }
        public TaskInfoDraft TaskInfo { get; set; }
        public List<ImportPreviewRow> Rows { get; set; }
        public List<ImportError> Errors { get; set; }
        public List<string> Warnings { get; set; }
        public List<RemovedItemInfo> Removed { get; set; }
        public List<string> ConflictSummaries { get; set; }
        public List<string> SheetNames { get; set; }

        public int TotalRows { get; set; }
        public int ValidRows { get; set; }
        public int ErrorRows { get; set; }
        public int SkippedEmptyRows { get; set; }
        public int CountNew { get; set; }
        public int CountDuplicate { get; set; }
        public int CountChanged { get; set; }
        public int CountInFileDuplicate { get; set; }
        public int CountRemoved { get; set; }
        public int CountTempCodes { get; set; }

        public bool HasBlockingErrors { get { return Errors != null && Errors.Count > 0; } }

        public ImportPreview()
        {
            Rows = new List<ImportPreviewRow>();
            Errors = new List<ImportError>();
            Warnings = new List<string>();
            Removed = new List<RemovedItemInfo>();
            ConflictSummaries = new List<string>();
            SheetNames = new List<string>();
            TaskInfo = new TaskInfoDraft();
        }
    }

    public sealed class ImportOptions
    {
        public string Mode { get; set; }
        public bool AppendConflictsAsNew { get; set; }
        public bool VoidManualItemsOnReplace { get; set; }
        public string Note { get; set; }
        public TaskInfoDraft TaskInfoOverride { get; set; }
    }

    public sealed class ImportResult
    {
        public string TaskId { get; set; }
        public string BatchId { get; set; }
        public string Mode { get; set; }
        public int AddedCount { get; set; }
        public int VoidedCount { get; set; }
        public int SkippedCount { get; set; }
        public string Summary { get; set; }
    }
}
