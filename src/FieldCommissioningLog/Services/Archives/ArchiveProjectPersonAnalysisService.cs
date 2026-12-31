using System;
using System.Collections.Generic;
using System.Linq;

namespace FieldCommissioningLog.Services
{
    /// <summary>项目分析行：状态数据来自去重后的有效归档视图。</summary>
    public sealed class ArchiveProjectAnalysis
    {
        public string ProjectName { get; set; }
        public int ArchiveCount { get; set; }
        public int MachineCount { get; set; }
        public int ExecutorCount { get; set; }
        public int ActiveItems { get; set; }
        public int Completed { get; set; }
        public int NotCompleted { get; set; }
        public int Abnormal { get; set; }
        public int NotApplicable { get; set; }
        public int NotRecorded { get; set; }
        public int? CompletionRate { get { return ArchiveStatsRules.CompletionRate(ActiveItems, Completed, NotApplicable); } }
        public List<string> MachineIdentities { get; set; }
        public List<string> ExecutorKeys { get; set; }
    }

    /// <summary>实际执行人员汇总：只统计归档 history 中可确认的现场执行/复核事件。</summary>
    public sealed class ArchivePersonAnalysis
    {
        public string IdentityKey { get; set; }
        public string Name { get; set; }
        public string EmployeeNo { get; set; }
        public int ActionCount { get; set; }
        public int StatusCompleted { get; set; }
        public int StatusNotCompleted { get; set; }
        public int StatusAbnormal { get; set; }
        public int StatusNotApplicable { get; set; }
        public int StatusNotRecorded { get; set; }
        public int ProjectCount { get; set; }
        public int MachineCount { get; set; }
        public int SourceArchiveCount { get; set; }
        public string FirstActionText { get; set; }
        public string LastActionText { get; set; }
        public List<string> ProjectNames { get; set; }
        public List<string> MachineIdentities { get; set; }
    }

    /// <summary>个人 × 机台汇总：明确是某个人在某台机上的执行事件，不代表机台整体结果。</summary>
    public sealed class ArchivePersonMachineAnalysis
    {
        public string PersonKey { get; set; }
        public string PersonName { get; set; }
        public string EmployeeNo { get; set; }
        public string MachineIdentity { get; set; }
        public string MachineName { get; set; }
        public string ProjectName { get; set; }
        public int ActionCount { get; set; }
        public int StatusCompleted { get; set; }
        public int StatusNotCompleted { get; set; }
        public int StatusAbnormal { get; set; }
        public int StatusNotApplicable { get; set; }
        public int StatusNotRecorded { get; set; }
        public int SourceArchiveCount { get; set; }
        public string FirstActionText { get; set; }
        public string LastActionText { get; set; }
        public List<string> ArchivePaths { get; set; }
    }

    /// <summary>
    /// 阶段 4 项目/人员分析聚合。项目状态使用 Counted（导出人有效视图）；
    /// 人员与个人机台使用 LatestPerTask（按机台组合去重的实际执行事件），两种口径绝不混算。
    /// </summary>
    public sealed class ArchiveProjectPersonAnalysisService
    {
        public List<ArchiveProjectAnalysis> BuildProjects(ArchiveStatsAggregate aggregate)
        {
            if (aggregate == null) return new List<ArchiveProjectAnalysis>();
            var counted = aggregate.Counted ?? new List<ArchiveStatsEntry>();
            var executorSource = aggregate.LatestPerTask ?? new List<ArchiveStatsEntry>();

            return counted.GroupBy(e => NormalizeProject(e.ProjectName), StringComparer.OrdinalIgnoreCase)
                .Select(g =>
                {
                    var identities = g.Where(IsMachineIdentified).Select(e => e.MachineIdentity)
                        .Distinct(StringComparer.Ordinal).ToList();
                    var projectExecutors = executorSource
                        .Where(e => string.Equals(NormalizeProject(e.ProjectName), g.Key, StringComparison.OrdinalIgnoreCase))
                        .SelectMany(e => e.Executors ?? new List<ArchiveStatsExecutor>())
                        .Where(x => x != null && !string.IsNullOrWhiteSpace(x.IdentityKey))
                        .Select(x => x.IdentityKey).Distinct(StringComparer.Ordinal).ToList();

                    return new ArchiveProjectAnalysis
                    {
                        ProjectName = g.Key,
                        ArchiveCount = g.Count(),
                        MachineCount = identities.Count,
                        ExecutorCount = projectExecutors.Count,
                        ActiveItems = g.Sum(e => e.ActiveItems),
                        Completed = g.Sum(e => e.Completed),
                        NotCompleted = g.Sum(e => e.NotCompleted),
                        Abnormal = g.Sum(e => e.Abnormal),
                        NotApplicable = g.Sum(e => e.NotApplicable),
                        NotRecorded = g.Sum(e => e.NotRecorded),
                        MachineIdentities = identities,
                        ExecutorKeys = projectExecutors
                    };
                })
                .OrderByDescending(x => x.Abnormal + x.NotCompleted)
                .ThenByDescending(x => x.ArchiveCount)
                .ThenBy(x => x.ProjectName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public List<ArchivePersonAnalysis> BuildPeople(ArchiveStatsAggregate aggregate)
        {
            var entries = aggregate == null ? null : aggregate.LatestPerTask;
            if (entries == null) return new List<ArchivePersonAnalysis>();

            var records = entries.SelectMany(e => (e.Executors ?? new List<ArchiveStatsExecutor>())
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.IdentityKey))
                .Select(x => new { Entry = e, Executor = x }));
            return records.GroupBy(x => x.Executor.IdentityKey, StringComparer.Ordinal)
                .Select(g =>
                {
                    var projects = g.Select(x => NormalizeProject(x.Entry.ProjectName))
                        .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    var machines = g.Select(x => x.Entry.MachineIdentity)
                        .Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.Ordinal).ToList();
                    return new ArchivePersonAnalysis
                    {
                        IdentityKey = g.Key,
                        Name = g.First().Executor.Name,
                        EmployeeNo = g.First().Executor.EmployeeNo,
                        ActionCount = g.Sum(x => x.Executor.ActionCount),
                        StatusCompleted = g.Sum(x => x.Executor.StatusCompleted),
                        StatusNotCompleted = g.Sum(x => x.Executor.StatusNotCompleted),
                        StatusAbnormal = g.Sum(x => x.Executor.StatusAbnormal),
                        StatusNotApplicable = g.Sum(x => x.Executor.StatusNotApplicable),
                        StatusNotRecorded = g.Sum(x => x.Executor.StatusNotRecorded),
                        ProjectCount = projects.Count(x => !string.Equals(x, ArchiveStatsRules.NoProject, StringComparison.OrdinalIgnoreCase)),
                        MachineCount = g.Select(x => x.Entry).Where(IsMachineIdentified)
                            .Select(x => x.MachineIdentity).Distinct(StringComparer.Ordinal).Count(),
                        SourceArchiveCount = g.Select(x => x.Entry.FilePath).Where(x => !string.IsNullOrWhiteSpace(x))
                            .Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                        FirstActionText = g.Select(x => x.Executor.FirstActionText).Where(x => !string.IsNullOrWhiteSpace(x))
                            .OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault(),
                        LastActionText = g.Select(x => x.Executor.LastActionText).Where(x => !string.IsNullOrWhiteSpace(x))
                            .OrderByDescending(x => x, StringComparer.Ordinal).FirstOrDefault(),
                        ProjectNames = projects,
                        MachineIdentities = machines
                    };
                })
                .OrderByDescending(x => x.ActionCount)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public List<ArchiveStatsExecutionRecord> BuildRecentExecutions(ArchiveStatsAggregate aggregate, string personKey,
            string machineIdentity = null, int limit = 30)
        {
            if (aggregate == null || string.IsNullOrWhiteSpace(personKey))
                return new List<ArchiveStatsExecutionRecord>();
            return (aggregate.LatestPerTask ?? new List<ArchiveStatsEntry>())
                .Where(e => machineIdentity == null || string.Equals(e.MachineIdentity, machineIdentity, StringComparison.Ordinal))
                .SelectMany(e => e.ExecutionRecords ?? new List<ArchiveStatsExecutionRecord>())
                .Where(x => x != null && string.Equals(x.PersonKey, personKey, StringComparison.Ordinal))
                .OrderByDescending(x => x.TimeText ?? string.Empty, StringComparer.Ordinal)
                .Take(Math.Max(1, limit))
                .ToList();
        }

        public List<ArchivePersonMachineAnalysis> BuildPersonMachines(ArchiveStatsAggregate aggregate, string personKey)
        {
            if (aggregate == null || string.IsNullOrWhiteSpace(personKey))
                return new List<ArchivePersonMachineAnalysis>();
            var entries = aggregate.LatestPerTask ?? new List<ArchiveStatsEntry>();
            var records = entries.SelectMany(e => (e.Executors ?? new List<ArchiveStatsExecutor>())
                .Where(x => x != null && string.Equals(x.IdentityKey, personKey, StringComparison.Ordinal))
                .Select(x => new { Entry = e, Executor = x }));
            return records.GroupBy(x => x.Entry.MachineIdentity ?? ("archive|" + x.Entry.FilePath), StringComparer.Ordinal)
                .Select(g =>
                {
                    var first = g.First();
                    return new ArchivePersonMachineAnalysis
                    {
                        PersonKey = personKey,
                        PersonName = first.Executor.Name,
                        EmployeeNo = first.Executor.EmployeeNo,
                        MachineIdentity = first.Entry.MachineIdentity,
                        MachineName = IsMachineIdentified(first.Entry) ? first.Entry.MachineName : "机台未识别 · " + (first.Entry.TaskNo ?? "归档记录"),
                        ProjectName = NormalizeProject(first.Entry.ProjectName),
                        ActionCount = g.Sum(x => x.Executor.ActionCount),
                        StatusCompleted = g.Sum(x => x.Executor.StatusCompleted),
                        StatusNotCompleted = g.Sum(x => x.Executor.StatusNotCompleted),
                        StatusAbnormal = g.Sum(x => x.Executor.StatusAbnormal),
                        StatusNotApplicable = g.Sum(x => x.Executor.StatusNotApplicable),
                        StatusNotRecorded = g.Sum(x => x.Executor.StatusNotRecorded),
                        SourceArchiveCount = g.Select(x => x.Entry.FilePath).Where(x => !string.IsNullOrWhiteSpace(x))
                            .Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                        FirstActionText = g.Select(x => x.Executor.FirstActionText).Where(x => !string.IsNullOrWhiteSpace(x))
                            .OrderBy(x => x, StringComparer.Ordinal).FirstOrDefault(),
                        LastActionText = g.Select(x => x.Executor.LastActionText).Where(x => !string.IsNullOrWhiteSpace(x))
                            .OrderByDescending(x => x, StringComparer.Ordinal).FirstOrDefault(),
                        ArchivePaths = g.Select(x => x.Entry.FilePath).Where(x => !string.IsNullOrWhiteSpace(x))
                            .Distinct(StringComparer.OrdinalIgnoreCase).ToList()
                    };
                })
                .OrderByDescending(x => x.ActionCount)
                .ThenBy(x => x.MachineName, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static bool IsMachineIdentified(ArchiveStatsEntry entry)
        {
            return entry != null && entry.TaskNoRecognized
                && !string.IsNullOrWhiteSpace(entry.MachineName)
                && entry.MachineName != ArchiveStatsRules.NoMachine
                && !string.IsNullOrWhiteSpace(entry.MachineIdentity)
                && !entry.MachineIdentity.StartsWith("archive|", StringComparison.Ordinal);
        }

        private static string NormalizeProject(string value)
        {
            return string.IsNullOrWhiteSpace(value) ? ArchiveStatsRules.NoProject : value.Trim();
        }
    }
}
