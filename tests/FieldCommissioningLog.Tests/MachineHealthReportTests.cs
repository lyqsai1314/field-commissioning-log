using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using FieldCommissioningLog.Services;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Tests
{
    /// <summary>阶段五：机台整体体检跨任务汇总、风险判定与 XLSX 输出。</summary>
    public static class MachineHealthReportTests
    {
        public static void Register(List<KeyValuePair<string, Action>> tests)
        {
            tests.Add(new KeyValuePair<string, Action>("MachineHealth_CrossTaskMachineMerge", CrossTaskMachineMerge));
            tests.Add(new KeyValuePair<string, Action>("MachineHealth_MachineFieldWhitespaceVariants", MachineFieldWhitespaceVariants));
            tests.Add(new KeyValuePair<string, Action>("MachineHealth_LatestSnapshotCaseInsensitive", LatestSnapshotCaseInsensitive));
            tests.Add(new KeyValuePair<string, Action>("MachineHealth_StatusPriority", StatusPriority));
            tests.Add(new KeyValuePair<string, Action>("MachineHealth_ExportWorkbook", ExportWorkbook));
        }

        private static ArchiveStatsEntry Entry(string machine, string task, string project, int completed,
            int active, int abnormal = 0, int openIssues = 0, string time = "2026-12-31 10:00")
        {
            var entry = new ArchiveStatsEntry
            {
                MachineName = machine,
                TaskNo = task,
                TaskName = "调试任务 " + task,
                ProjectName = project,
                Completed = completed,
                NotCompleted = Math.Max(0, active - completed),
                ActiveItems = active,
                Abnormal = abnormal,
                OpenIssueCount = openIssues,
                IssueCount = openIssues,
                UpdateCount = 1,
                ExportTimeText = time,
                IntegrityOk = true,
                IntegrityText = "通过",
                SignatureText = "未提供",
                FileName = task + ".fclogx",
                FilePath = Path.Combine(Path.GetTempPath(), task + ".fclogx")
            };
            // 机台体检按实际追踪明细统计问题数，测试夹具必须同时提供明细。
            for (int i = 0; i < openIssues; i++)
                entry.Issues.Add(new ReportIssueRow { Title = "未关闭问题 " + (i + 1), IsClosed = false });
            return entry;
        }

        private static void CrossTaskMachineMerge()
        {
            var aggregate = new ArchiveStatsAggregate
            {
                LatestPerTask = new List<ArchiveStatsEntry>
                {
                    Entry("  机台-A ", "TASK-01", "项目甲", 8, 10),
                    Entry("机台-a", "TASK-02", "项目乙", 9, 10),
                    Entry("机台-B", "TASK-03", "项目丙", 4, 5),
                    Entry(ArchiveStatsRules.NoMachine, "TASK-04", "项目丁", 5, 5)
                }
            };

            var rows = new MachineHealthReportService().Build(aggregate);
            AssertEx.Equal(2, rows.Count, "缺少机台名称的记录不得猜测归属");
            var machineA = rows.Single(x => x.MachineName.Equals("机台-A", StringComparison.OrdinalIgnoreCase));
            AssertEx.Equal(2, machineA.TaskCount, "同一机台跨任务编号应合并");
            AssertEx.Equal(17, machineA.Completed);
            AssertEx.Equal(20, machineA.ActiveItems);
            AssertEx.Equal("项目乙、项目甲", machineA.ProjectsText);
            AssertEx.Equal(2, machineA.Sources.Count);
        }

        private static void MachineFieldWhitespaceVariants()
        {
            var fields = new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("设备／机台", "  机台-兼容  ")
            };
            AssertEx.Equal("机台-兼容", ArchiveStatsRules.MachineField(fields),
                "设备/机台字段应兼容空格与全角斜杠差异");
        }

        private static void LatestSnapshotCaseInsensitive()
        {
            var older = Entry("Machine-A", " task-case ", "项目", 3, 5, time: "2026-12-30 10:00");
            older.ExporterUserId = "user-1";
            older.MachineIdentity = ArchiveStatsRules.MachineIdentity(older);
            older.ExportTimeUtc = "2026-12-30T02:00:00Z";
            older.Parsed = true;
            var latest = Entry(" machine-a ", "TASK-CASE", "项目", 5, 5, time: "2026-12-31 10:00");
            latest.ExporterUserId = "user-1";
            latest.MachineIdentity = ArchiveStatsRules.MachineIdentity(latest);
            latest.ExportTimeUtc = "2026-12-31T02:00:00Z";
            latest.Parsed = true;

            var aggregate = new ArchiveStatisticsService(null).Aggregate(new List<ArchiveStatsEntry> { older, latest });
            AssertEx.Equal(1, aggregate.LatestPerTask.Count, "同一任务编号和机台名称仅大小写/首尾空格不同，也必须视为同一机台快照");
            AssertEx.Equal(1, aggregate.Counted.Count, "统计版本去重也应兼容任务编号的大小写与首尾空格差异");
            AssertEx.Equal(1, aggregate.ExcludedByDedup.Count, "旧版本应进入去重排除列表");
            AssertEx.Equal(5, aggregate.LatestPerTask[0].Completed, "应保留最新可信归档视图");
        }

        private static void StatusPriority()
        {
            var service = new MachineHealthReportService();
            var rows = service.Build(new ArchiveStatsAggregate
            {
                LatestPerTask = new List<ArchiveStatsEntry>
                {
                    Entry("异常机台", "T-1", "项目", 9, 10, abnormal: 1),
                    Entry("问题机台", "T-2", "项目", 10, 10, openIssues: 1),
                    Entry("待确认机台", "T-3", "项目", 8, 10),
                    Entry("正常机台", "T-4", "项目", 10, 10),
                    Entry("数据不足机台", "T-5", "项目", 0, 0)
                }
            });

            AssertEx.Equal("需处理", rows.Single(x => x.MachineName == "异常机台").HealthStatus);
            AssertEx.Equal("需处理", rows.Single(x => x.MachineName == "问题机台").HealthStatus);
            AssertEx.Equal("待确认", rows.Single(x => x.MachineName == "待确认机台").HealthStatus);
            AssertEx.Equal("正常", rows.Single(x => x.MachineName == "正常机台").HealthStatus);
            AssertEx.Equal("数据不足", rows.Single(x => x.MachineName == "数据不足机台").HealthStatus);
        }

        private static void ExportWorkbook()
        {
            string path = Path.Combine(Path.GetTempPath(), "FieldLog_MachineHealth_" + Guid.NewGuid().ToString("N") + ".xlsx");
            try
            {
                var entry = Entry("机台-导出", "T-EXPORT", "导出项目", 5, 5);
                entry.Issues.Add(new ReportIssueRow { Title = "通讯异常", Description = "设备通讯中断", ProcessText = "检查网线", RetestText = "复测正常", CloseText = "已恢复", IsClosed = true });
                entry.Issues.Add(new ReportIssueRow { Title = "传感器告警", Description = "告警仍待确认", IsClosed = false });
                // 故意让来源计数字段与明细不一致，验证机台报告以实际追踪明细为准。
                entry.IssueCount = 99;
                entry.OpenIssueCount = 99;
                entry.Updates.Add(new ReportUpdateRow { TimeText = "2026-12-31 08:30:00", SoftwareName = "PLC程序", VersionText = "V2.3", OperatorText = "张工", ResultText = "更新成功", PathsText = @"D:\Update\plc.zip" });
                entry.Updates.Add(new ReportUpdateRow { TimeText = "2026-12-30T08:30:00Z", SoftwareName = "旧版程序", VersionText = "V2.2" });
                entry.UpdateCount = 99;
                var aggregate = new ArchiveStatsAggregate
                {
                    LatestPerTask = new List<ArchiveStatsEntry> { entry },
                    Trusted = new List<ArchiveStatsEntry> { entry },
                    Failed = new List<ArchiveStatsEntry>(),
                    SignatureRisk = new List<ArchiveStatsEntry>()
                };
                var rows = new MachineHealthReportService().Build(aggregate);
                AssertEx.Equal(1, rows.Count, "应生成一台机台汇总");
                AssertEx.Equal(2, rows[0].IssueCount, "问题总数应与实际追踪明细一致，不受来源计数字段偏差影响");
                AssertEx.Equal(1, rows[0].OpenIssueCount, "未关闭问题数应按实际问题明细状态计算");
                AssertEx.Equal(2, rows[0].Updates.Count, "机台汇总应保留真实软件更新明细");
                AssertEx.Equal(2, rows[0].UpdateCount, "软件更新数应与实际更新追踪明细一致");
                AssertEx.Equal("PLC程序", rows[0].Updates[0].SoftwareName, "更新软件名称应来自归档载荷");
                AssertEx.Equal("旧版程序", rows[0].Updates[1].SoftwareName, "机台更新明细应按真实更新时间倒序排列");
                AssertEx.Equal(entry.FilePath, rows[0].Updates[0].FilePath, "软件更新应保留来源归档路径");

                var orderedUpdates = MachineHealthReportService.OrderUpdatesNewestFirst(new[]
                {
                    new MachineHealthUpdateRow { TimeText = "2026-12-30T08:00:00Z", SoftwareName = "较早" },
                    new MachineHealthUpdateRow { TimeText = "2026/12/31 08:30:00", SoftwareName = "较新" },
                    new MachineHealthUpdateRow { TimeText = "时间格式异常", ArchiveTime = "2026-12-29 12:00:00", SoftwareName = "回退归档时间" }
                });
                AssertEx.Equal("较新", orderedUpdates[0].SoftwareName, "不同时间格式应按实际日期排序，而不是按文本排序");
                AssertEx.Equal("较早", orderedUpdates[1].SoftwareName, "较早更新应排在较新更新之后");
                AssertEx.Equal("回退归档时间", orderedUpdates[2].SoftwareName, "无法解析更新时应回退到来源归档时间");
                new MachineHealthReportService().ExportXlsx(aggregate, rows, path, "2027-01-01 09:00");

                AssertEx.True(File.Exists(path), "应生成机台体检 XLSX");
                using (var wb = new XLWorkbook(path))
                {
                    AssertEx.Equal(6, wb.Worksheets.Count, "应包含六个约定工作表");
                    AssertEx.Equal("机台体检汇总", wb.Worksheet(1).Name);
                    AssertEx.Equal("机台-导出", wb.Worksheet("机台体检汇总").Cell(2, 1).GetString());
                    AssertEx.Equal("来源归档明细", wb.Worksheet(2).Name);
                    AssertEx.Equal("2", wb.Worksheet("来源归档明细").Cell(2, 11).GetString(), "来源明细的软件更新数应按有效更新记录计算");
                    AssertEx.Equal("2", wb.Worksheet("来源归档明细").Cell(2, 12).GetString(), "来源明细的问题总数应按有效问题记录计算");
                    AssertEx.Equal("1", wb.Worksheet("来源归档明细").Cell(2, 13).GetString(), "来源明细的未关闭问题数应按问题状态计算");
                    AssertEx.Equal("机台问题追踪", wb.Worksheet(3).Name);
                    AssertEx.Equal("通讯异常", wb.Worksheet("机台问题追踪").Cell(2, 5).GetString());
                    AssertEx.Equal("软件更新追踪", wb.Worksheet(4).Name);
                    AssertEx.Equal("PLC程序", wb.Worksheet("软件更新追踪").Cell(2, 6).GetString());
                    AssertEx.Equal("未纳入体检的归档", wb.Worksheet(5).Name);
                    AssertEx.Equal("统计口径", wb.Worksheet(6).Name);
                }
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
    }
}
