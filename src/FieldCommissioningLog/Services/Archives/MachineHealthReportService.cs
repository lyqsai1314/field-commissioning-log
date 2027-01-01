using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Linq;
using ClosedXML.Excel;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>跨任务、跨项目的同一物理机台体检汇总行。</summary>
    public sealed class MachineHealthSummaryRow
    {
        public string MachineName { get; set; }
        public int TaskCount { get; set; }
        public string ProjectsText { get; set; }
        public int ActiveItems { get; set; }
        public int Completed { get; set; }
        public int NotCompleted { get; set; }
        public int Abnormal { get; set; }
        public int NotRecorded { get; set; }
        public int NotApplicable { get; set; }
        public int UpdateCount { get; set; }
        public int IssueCount { get; set; }
        public int OpenIssueCount { get; set; }
        public int? CompletionRate { get; set; }
        public string HealthStatus { get; set; }
        public string LatestArchiveTime { get; set; }
        public List<ArchiveStatsEntry> Sources { get; set; }
        public List<MachineHealthIssueRow> Issues { get; set; }
        public List<MachineHealthUpdateRow> Updates { get; set; }

        public MachineHealthSummaryRow()
        {
            Sources = new List<ArchiveStatsEntry>();
            Issues = new List<MachineHealthIssueRow>();
            Updates = new List<MachineHealthUpdateRow>();
        }
    }

    /// <summary>可追溯到来源归档的软件更新明细。</summary>
    public sealed class MachineHealthUpdateRow
    {
        public string MachineName { get; set; }
        public string ProjectName { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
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
        public string FilePath { get; set; }
        public string ArchiveTime { get; set; }
    }

    /// <summary>可追溯到来源归档的机台问题明细。</summary>
    public sealed class MachineHealthIssueRow
    {
        public string MachineName { get; set; }
        public string ProjectName { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public string Title { get; set; }
        public string MetaText { get; set; }
        public string Description { get; set; }
        public string ProcessText { get; set; }
        public string RetestText { get; set; }
        public string CloseText { get; set; }
        public bool IsClosed { get; set; }
        public int LogCount { get; set; }
        public string FilePath { get; set; }
        public string ArchiveTime { get; set; }
    }

    /// <summary>
    /// 机台整体体检报告：以归档中的设备/机台名称作为物理设备识别键，跨任务编号、跨项目汇总。
    /// 只读取 ArchiveStatisticsService 已校验并去重后的 LatestPerTask；不猜测缺失的机台名称。
    /// </summary>
    public sealed class MachineHealthReportService
    {
        public List<MachineHealthSummaryRow> Build(ArchiveStatsAggregate aggregate)
        {
            if (aggregate == null) return new List<MachineHealthSummaryRow>();
            return (aggregate.LatestPerTask ?? new List<ArchiveStatsEntry>())
                .Where(HasMachineName)
                .GroupBy(e => e.MachineName.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var sources = g.OrderByDescending(ArchiveStatsRules.VersionSortKey).ToList();
                    int active = sources.Sum(x => x.ActiveItems);
                    int completed = sources.Sum(x => x.Completed);
                    int notCompleted = sources.Sum(x => x.NotCompleted);
                    int abnormal = sources.Sum(x => x.Abnormal);
                    int notApplicable = sources.Sum(x => x.NotApplicable);
                    int notRecorded = sources.Sum(x => x.NotRecorded);
                    var issueRows = sources.SelectMany(source => (source.Issues ?? new List<ReportIssueRow>())
                        .Where(issue => issue != null)
                        .Select(issue => new MachineHealthIssueRow
                        {
                            MachineName = source.MachineName,
                            ProjectName = source.ProjectName,
                            TaskNo = source.TaskNo,
                            TaskName = source.TaskName,
                            Title = issue.Title,
                            MetaText = issue.MetaText,
                            Description = issue.Description,
                            ProcessText = issue.ProcessText,
                            RetestText = issue.RetestText,
                            CloseText = issue.CloseText,
                            IsClosed = issue.IsClosed,
                            LogCount = issue.Logs != null ? issue.Logs.Count : 0,
                            FilePath = source.FilePath,
                            ArchiveTime = source.ExportTimeText
                        })).ToList();
                    var updateRows = OrderUpdatesNewestFirst(sources.SelectMany(source => (source.Updates ?? new List<ReportUpdateRow>())
                        .Where(update => update != null)
                        .Select(update => new MachineHealthUpdateRow
                        {
                            MachineName = source.MachineName, ProjectName = source.ProjectName,
                            TaskNo = source.TaskNo, TaskName = source.TaskName,
                            TimeText = update.TimeText, SoftwareName = update.SoftwareName,
                            OperationText = update.OperationText, VersionText = update.VersionText,
                            ModelText = update.ModelText, PathsText = update.PathsText,
                            OperatorText = update.OperatorText, ResultText = update.ResultText,
                            FileText = update.FileText, Remark = update.Remark,
                            IsTimeAnomaly = update.IsTimeAnomaly,
                            FilePath = source.FilePath, ArchiveTime = source.ExportTimeText
                        })));
                    int openIssues = issueRows.Count(issue => !issue.IsClosed);
                    int? rate = ArchiveStatsRules.CompletionRate(active, completed, notApplicable);
                    string status = abnormal > 0 || openIssues > 0 ? "需处理"
                        : (notCompleted > 0 || notRecorded > 0 ? "待确认"
                        : (rate.HasValue && rate.Value >= 100 ? "正常" : "数据不足"));
                    return new MachineHealthSummaryRow
                    {
                        MachineName = sources[0].MachineName.Trim(),
                        TaskCount = sources.Count,
                        ProjectsText = string.Join("、", sources.Select(x => x.ProjectName)
                            .Where(x => !string.IsNullOrWhiteSpace(x) && x != ArchiveStatsRules.NoProject)
                            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.OrdinalIgnoreCase)),
                        ActiveItems = active,
                        Completed = completed,
                        NotCompleted = notCompleted,
                        Abnormal = abnormal,
                        NotRecorded = notRecorded,
                        NotApplicable = notApplicable,
                        UpdateCount = updateRows.Count,
                        IssueCount = issueRows.Count,
                        OpenIssueCount = openIssues,
                        CompletionRate = rate,
                        HealthStatus = status,
                        LatestArchiveTime = sources[0].ExportTimeText ?? "时间未记录",
                        Sources = sources,
                        Updates = updateRows,
                        Issues = issueRows
                    };
                })
                .OrderByDescending(x => x.HealthStatus == "需处理")
                .ThenByDescending(x => x.Abnormal + x.OpenIssueCount)
                .ThenByDescending(x => x.NotCompleted + x.NotRecorded)
                .ThenBy(x => x.MachineName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        /// <summary>按可解析的更新时间倒序；更新时间无法解析时回退到来源归档时间，避免混合格式的文本排序错乱。</summary>
        public static List<MachineHealthUpdateRow> OrderUpdatesNewestFirst(IEnumerable<MachineHealthUpdateRow> updates)
        {
            return (updates ?? Enumerable.Empty<MachineHealthUpdateRow>())
                .Where(x => x != null)
                .OrderByDescending(x => UpdateSortTime(x.TimeText, x.ArchiveTime))
                .ThenByDescending(x => x.TimeText ?? string.Empty, StringComparer.Ordinal)
                .ToList();
        }

        private static DateTime UpdateSortTime(string updateTime, string archiveTime)
        {
            DateTime parsed;
            if (TryParseReportTime(updateTime, out parsed)) return parsed;
            if (TryParseReportTime(archiveTime, out parsed)) return parsed;
            return DateTime.MinValue;
        }

        private static bool TryParseReportTime(string value, out DateTime parsed)
        {
            parsed = DateTime.MinValue;
            if (string.IsNullOrWhiteSpace(value)) return false;
            return DateTime.TryParse(value.Trim(), CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces, out parsed)
                || DateTime.TryParse(value.Trim(), CultureInfo.CurrentCulture,
                    DateTimeStyles.AllowWhiteSpaces, out parsed);
        }

        public void ExportXlsx(ArchiveStatsAggregate aggregate, IList<MachineHealthSummaryRow> rows,
            string outputPath, string generatedAtText)
        {
            if (string.IsNullOrWhiteSpace(outputPath)) throw new ArgumentException("导出路径不能为空。", nameof(outputPath));
            var summaries = rows ?? new List<MachineHealthSummaryRow>();
            string full = Path.GetFullPath(outputPath);
            string dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // ClosedXML 只接受 .xlsx/.xlsm 等扩展名，临时文件必须保留 .xlsx 后缀才能原子落盘。
            string temp = Path.Combine(string.IsNullOrEmpty(dir) ? "." : dir,
                Path.GetFileNameWithoutExtension(full) + ".tmp_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".xlsx");

            try
            {
                using (var wb = new XLWorkbook())
                {
                    var summary = wb.Worksheets.Add("机台体检汇总");
                    string[] headers =
                    {
                        "设备 / 机台", "体检状态", "关联任务数", "涉及项目", "有效检查项", "完成", "未完成",
                        "异常", "未记录", "不适用", "完成率", "软件更新", "问题总数", "未关闭问题", "最近归档时间"
                    };
                    WriteHeader(summary, headers);
                    int row = 2;
                    foreach (var item in summaries)
                    {
                        summary.Cell(row, 1).Value = item.MachineName;
                        summary.Cell(row, 2).Value = item.HealthStatus;
                        summary.Cell(row, 3).Value = item.TaskCount;
                        summary.Cell(row, 4).Value = item.ProjectsText;
                        summary.Cell(row, 5).Value = item.ActiveItems;
                        summary.Cell(row, 6).Value = item.Completed;
                        summary.Cell(row, 7).Value = item.NotCompleted;
                        summary.Cell(row, 8).Value = item.Abnormal;
                        summary.Cell(row, 9).Value = item.NotRecorded;
                        summary.Cell(row, 10).Value = item.NotApplicable;
                        summary.Cell(row, 11).Value = item.CompletionRate.HasValue ? item.CompletionRate.Value + "%" : "—";
                        summary.Cell(row, 12).Value = item.UpdateCount;
                        summary.Cell(row, 13).Value = item.IssueCount;
                        summary.Cell(row, 14).Value = item.OpenIssueCount;
                        summary.Cell(row, 15).Value = item.LatestArchiveTime;
                        var statusCell = summary.Cell(row, 2);
                        statusCell.Style.Font.Bold = true;
                        statusCell.Style.Fill.BackgroundColor = item.HealthStatus == "需处理" ? XLColor.FromHtml("#FCE8E7")
                            : (item.HealthStatus == "待确认" ? XLColor.FromHtml("#FFF3D9")
                            : (item.HealthStatus == "正常" ? XLColor.FromHtml("#E6F4ED") : XLColor.FromHtml("#EEF1F5")));
                        row++;
                    }
                    FormatTable(summary, row - 1, headers.Length);
                    double[] widths = { 22, 12, 12, 32, 12, 10, 10, 10, 10, 10, 10, 12, 12, 12, 22 };
                    for (int i = 0; i < widths.Length; i++) summary.Column(i + 1).Width = widths[i];

                    var details = wb.Worksheets.Add("来源归档明细");
                    string[] detailHeaders =
                    {
                        "设备 / 机台", "项目", "任务编号", "任务名称", "归档时间", "完成", "未完成", "异常",
                        "未记录", "不适用", "软件更新", "问题总数", "未关闭问题", "完整性", "签名状态", "归档文件路径"
                    };
                    WriteHeader(details, detailHeaders);
                    int detailRow = 2;
                    foreach (var item in summaries)
                    {
                        foreach (var source in item.Sources)
                        {
                            details.Cell(detailRow, 1).Value = item.MachineName;
                            details.Cell(detailRow, 2).Value = source.ProjectName ?? string.Empty;
                            details.Cell(detailRow, 3).Value = source.TaskNo ?? string.Empty;
                            details.Cell(detailRow, 4).Value = source.TaskName ?? string.Empty;
                            details.Cell(detailRow, 5).Value = source.ExportTimeText ?? "时间未记录";
                            details.Cell(detailRow, 6).Value = source.Completed;
                            details.Cell(detailRow, 7).Value = source.NotCompleted;
                            details.Cell(detailRow, 8).Value = source.Abnormal;
                            details.Cell(detailRow, 9).Value = source.NotRecorded;
                            details.Cell(detailRow, 10).Value = source.NotApplicable;
                            details.Cell(detailRow, 11).Value = (source.Updates ?? new List<ReportUpdateRow>()).Count(update => update != null);
                            details.Cell(detailRow, 12).Value = (source.Issues ?? new List<ReportIssueRow>()).Count(issue => issue != null);
                            details.Cell(detailRow, 13).Value = (source.Issues ?? new List<ReportIssueRow>()).Count(issue => issue != null && !issue.IsClosed);
                            details.Cell(detailRow, 14).Value = source.IntegrityText ?? (source.IntegrityOk ? "通过" : "失败");
                            details.Cell(detailRow, 15).Value = source.SignatureText ?? "未提供";
                            details.Cell(detailRow, 16).Value = source.FilePath ?? string.Empty;
                            detailRow++;
                        }
                    }
                    FormatTable(details, detailRow - 1, detailHeaders.Length);
                    double[] detailWidths = { 22, 22, 18, 34, 22, 10, 10, 10, 10, 10, 12, 12, 12, 14, 24, 60 };
                    for (int i = 0; i < detailWidths.Length; i++) details.Column(i + 1).Width = detailWidths[i];

                    var issueSheet = wb.Worksheets.Add("机台问题追踪");
                    string[] issueHeaders =
                    {
                        "设备 / 机台", "项目", "任务编号", "任务名称", "问题标题", "状态", "关联检查项",
                        "问题描述", "处理过程", "复测结果", "关闭信息", "处理日志数", "来源归档路径"
                    };
                    WriteHeader(issueSheet, issueHeaders);
                    int issueRow = 2;
                    foreach (var machine in summaries)
                    {
                        foreach (var issue in machine.Issues ?? new List<MachineHealthIssueRow>())
                        {
                            issueSheet.Cell(issueRow, 1).Value = issue.MachineName ?? machine.MachineName;
                            issueSheet.Cell(issueRow, 2).Value = issue.ProjectName ?? string.Empty;
                            issueSheet.Cell(issueRow, 3).Value = issue.TaskNo ?? string.Empty;
                            issueSheet.Cell(issueRow, 4).Value = issue.TaskName ?? string.Empty;
                            issueSheet.Cell(issueRow, 5).Value = issue.Title ?? string.Empty;
                            issueSheet.Cell(issueRow, 6).Value = issue.IsClosed ? "已关闭" : "处理中";
                            issueSheet.Cell(issueRow, 7).Value = issue.MetaText ?? string.Empty;
                            issueSheet.Cell(issueRow, 8).Value = issue.Description ?? string.Empty;
                            issueSheet.Cell(issueRow, 9).Value = issue.ProcessText ?? string.Empty;
                            issueSheet.Cell(issueRow, 10).Value = issue.RetestText ?? string.Empty;
                            issueSheet.Cell(issueRow, 11).Value = issue.CloseText ?? string.Empty;
                            issueSheet.Cell(issueRow, 12).Value = issue.LogCount;
                            issueSheet.Cell(issueRow, 13).Value = issue.FilePath ?? string.Empty;
                            issueRow++;
                        }
                    }
                    FormatTable(issueSheet, issueRow - 1, issueHeaders.Length);
                    double[] issueWidths = { 22, 22, 18, 30, 28, 12, 30, 48, 48, 36, 36, 12, 60 };
                    for (int i = 0; i < issueWidths.Length; i++) issueSheet.Column(i + 1).Width = issueWidths[i];
                    issueSheet.Columns(8, 11).Style.Alignment.WrapText = true;

                    var updateSheet = wb.Worksheets.Add("软件更新追踪");
                    string[] updateHeaders =
                    {
                        "设备 / 机台", "项目", "任务编号", "任务名称", "更新记录时间", "软件名称", "操作类型",
                        "版本", "产品型号", "更新文件位置", "操作人", "更新结果", "文件信息", "备注",
                        "时间异常", "来源归档时间", "来源归档路径"
                    };
                    WriteHeader(updateSheet, updateHeaders);
                    int updateRow = 2;
                    foreach (var machine in summaries)
                    {
                        foreach (var update in machine.Updates ?? new List<MachineHealthUpdateRow>())
                        {
                            updateSheet.Cell(updateRow, 1).Value = update.MachineName ?? machine.MachineName;
                            updateSheet.Cell(updateRow, 2).Value = update.ProjectName ?? string.Empty;
                            updateSheet.Cell(updateRow, 3).Value = update.TaskNo ?? string.Empty;
                            updateSheet.Cell(updateRow, 4).Value = update.TaskName ?? string.Empty;
                            updateSheet.Cell(updateRow, 5).Value = update.TimeText ?? string.Empty;
                            updateSheet.Cell(updateRow, 6).Value = update.SoftwareName ?? string.Empty;
                            updateSheet.Cell(updateRow, 7).Value = update.OperationText ?? string.Empty;
                            updateSheet.Cell(updateRow, 8).Value = update.VersionText ?? string.Empty;
                            updateSheet.Cell(updateRow, 9).Value = update.ModelText ?? string.Empty;
                            updateSheet.Cell(updateRow, 10).Value = update.PathsText ?? string.Empty;
                            updateSheet.Cell(updateRow, 11).Value = update.OperatorText ?? string.Empty;
                            updateSheet.Cell(updateRow, 12).Value = update.ResultText ?? string.Empty;
                            updateSheet.Cell(updateRow, 13).Value = update.FileText ?? string.Empty;
                            updateSheet.Cell(updateRow, 14).Value = update.Remark ?? string.Empty;
                            updateSheet.Cell(updateRow, 15).Value = update.IsTimeAnomaly ? "是" : "否";
                            updateSheet.Cell(updateRow, 16).Value = update.ArchiveTime ?? string.Empty;
                            updateSheet.Cell(updateRow, 17).Value = update.FilePath ?? string.Empty;
                            updateRow++;
                        }
                    }
                    FormatTable(updateSheet, updateRow - 1, updateHeaders.Length);
                    double[] updateWidths = { 22, 22, 18, 30, 22, 24, 16, 20, 20, 48, 18, 24, 36, 40, 12, 22, 60 };
                    for (int i = 0; i < updateWidths.Length; i++) updateSheet.Column(i + 1).Width = updateWidths[i];
                    updateSheet.Columns(10, 14).Style.Alignment.WrapText = true;

                    var excluded = wb.Worksheets.Add("未纳入体检的归档");
                    string[] excludedHeaders = { "文件名", "任务编号", "设备 / 机台", "完整性", "签名状态", "排除原因", "文件路径" };
                    WriteHeader(excluded, excludedHeaders);
                    int excludedRow = 2;
                    if (aggregate != null)
                    {
                        foreach (var source in (aggregate.Failed ?? new List<ArchiveStatsEntry>())
                            .Concat(aggregate.SignatureRisk ?? new List<ArchiveStatsEntry>()))
                        {
                            excluded.Cell(excludedRow, 1).Value = source.FileName ?? string.Empty;
                            excluded.Cell(excludedRow, 2).Value = source.TaskNo ?? string.Empty;
                            excluded.Cell(excludedRow, 3).Value = source.MachineName ?? string.Empty;
                            excluded.Cell(excludedRow, 4).Value = source.IntegrityText ?? string.Empty;
                            excluded.Cell(excludedRow, 5).Value = source.SignatureText ?? string.Empty;
                            excluded.Cell(excludedRow, 6).Value = string.Join("；", source.Problems ?? new List<string>());
                            excluded.Cell(excludedRow, 7).Value = source.FilePath ?? string.Empty;
                            excludedRow++;
                        }
                        foreach (var source in (aggregate.LatestPerTask ?? new List<ArchiveStatsEntry>()).Where(x => !HasMachineName(x)))
                        {
                            excluded.Cell(excludedRow, 1).Value = source.FileName ?? string.Empty;
                            excluded.Cell(excludedRow, 2).Value = source.TaskNo ?? string.Empty;
                            excluded.Cell(excludedRow, 3).Value = source.MachineName ?? string.Empty;
                            excluded.Cell(excludedRow, 4).Value = source.IntegrityText ?? "通过";
                            excluded.Cell(excludedRow, 5).Value = source.SignatureText ?? "未提供";
                            excluded.Cell(excludedRow, 6).Value = "缺少设备 / 机台名称，无法确认物理机台归属，未纳入机台汇总。";
                            excluded.Cell(excludedRow, 7).Value = source.FilePath ?? string.Empty;
                            excludedRow++;
                        }
                    }
                    FormatTable(excluded, excludedRow - 1, excludedHeaders.Length);
                    double[] excludedWidths = { 32, 18, 22, 14, 24, 60, 60 };
                    for (int i = 0; i < excludedWidths.Length; i++) excluded.Column(i + 1).Width = excludedWidths[i];

                    var notes = wb.Worksheets.Add("统计口径");
                    notes.Cell(1, 1).Value = "字段";
                    notes.Cell(1, 2).Value = "说明";
                    WriteHeader(notes, new[] { "字段", "说明" });
                    string[,] noteRows =
                    {
                        { "报告生成时间", generatedAtText ?? "未记录" },
                        { "数据来源", "本机已载入的正式 .fclogx 归档；仅使用完整性通过、必需载荷可解析且无签名风险的数据。" },
                        { "机台识别", "按设备 / 机台名称（去除首尾空格、不区分大小写）跨任务编号、跨项目合并；未记录机台名称的归档不猜测归属。" },
                        { "历史去重", "每个任务/机台组合仅取最新可信归档视图；同一机台不同任务的历史记录均保留并汇总。" },
                        { "状态判定", "需处理：存在异常检查项或未关闭问题；待确认：存在未完成或未记录检查项；正常：有效检查完成率 100% 且无待处理项；数据不足：无法形成有效完成率。" },
                        { "可信边界", "报告反映已归档记录，不代表实时读取设备传感器、PLC 或设备在线状态；完整性校验不等于绝对防篡改。" },
                        { "问题追踪", "机台问题明细保留标题、状态、描述、处理过程、复测/关闭信息及来源归档路径；问题总数与未关闭数按纳入汇总的有效问题明细计算，完整处理日志可在来源归档详情中查看。"},
                        { "数量口径", "软件更新数按纳入汇总的有效更新明细计算；问题数、未关闭问题数与追踪工作表明细保持一致，不直接沿用可能与载荷明细不一致的归档计数字段。"},
                        { "软件更新追踪", "按最新可信任务/机台归档视图汇总软件更新原始记录，保留版本、操作人、结果与来源归档路径。"},
                        { "未纳入数据", "完整性/载荷失败、签名风险及缺少机台名称的归档单独列于“未纳入体检的归档”工作表，不参与机台体检结论。" }
                    };
                    for (int i = 0; i < noteRows.GetLength(0); i++)
                    {
                        notes.Cell(i + 2, 1).Value = noteRows[i, 0];
                        notes.Cell(i + 2, 2).Value = noteRows[i, 1];
                    }
                    notes.Column(1).Width = 18;
                    notes.Column(2).Width = 110;
                    notes.Column(2).Style.Alignment.WrapText = true;
                    notes.SheetView.FreezeRows(1);

                    wb.SaveAs(temp);
                }

                if (File.Exists(full)) File.Replace(temp, full, null);
                else File.Move(temp, full);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }

        private static bool HasMachineName(ArchiveStatsEntry entry)
        {
            return entry != null && !string.IsNullOrWhiteSpace(entry.MachineName)
                && !string.Equals(entry.MachineName.Trim(), ArchiveStatsRules.NoMachine, StringComparison.Ordinal);
        }

        private static void WriteHeader(IXLWorksheet sheet, string[] headers)
        {
            for (int i = 0; i < headers.Length; i++) sheet.Cell(1, i + 1).Value = headers[i];
            var range = sheet.Range(1, 1, 1, headers.Length);
            range.Style.Font.Bold = true;
            range.Style.Font.FontColor = XLColor.White;
            range.Style.Fill.BackgroundColor = XLColor.FromHtml("#34445A");
            range.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            sheet.Row(1).Height = 25;
            sheet.SheetView.FreezeRows(1);
        }

        private static void FormatTable(IXLWorksheet sheet, int lastRow, int columns)
        {
            if (lastRow >= 2) sheet.Range(1, 1, lastRow, columns).SetAutoFilter();
            sheet.SheetView.FreezeRows(1);
            sheet.Style.Font.FontName = "Microsoft YaHei";
            sheet.Style.Font.FontSize = 10;
            sheet.Style.Alignment.Vertical = XLAlignmentVerticalValues.Center;
            sheet.RowsUsed().AdjustToContents();
        }
    }
}
