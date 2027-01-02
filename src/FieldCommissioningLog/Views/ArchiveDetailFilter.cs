namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 统计总览下钻到归档明细时携带的筛选条件。
    /// 统计卡片与归档明细使用同一份归档集合，任何数字都必须能落到具体的归档行；
    /// 因此下钻不做「另开一个临时列表」，而是切到归档明细并应用同一套真实筛选器。
    /// </summary>
    public sealed class ArchiveDetailFilter
    {
        /// <summary>项目名（null=不按项目筛选）。</summary>
        public string ProjectName { get; set; }
        /// <summary>归档导出人文本（null=不按导出人筛选）。</summary>
        public string ExporterName { get; set; }
        /// <summary>实际执行人识别键（null=不按执行人筛选）。</summary>
        public string ExecutorKey { get; set; }
        /// <summary>完成情况筛选标签（complete/abnormal/notcompleted/notrecorded/notapplicable/attention/bad；null=全部）。</summary>
        public string OutcomeTag { get; set; }
        /// <summary>关键字（机台名 / 任务编号等，null=不筛选）。</summary>
        public string Keyword { get; set; }
    }
}
