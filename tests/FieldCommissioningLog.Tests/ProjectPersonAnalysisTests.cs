using System;
using System.Collections.Generic;
using System.Linq;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    public static class ProjectPersonAnalysisTests
    {
        public static void Register(List<KeyValuePair<string, Action>> tests)
        {
            tests.Add(new KeyValuePair<string, Action>("阶段四：项目分析与实际执行人/个人机台聚合使用各自正确口径", Build_ProjectPersonAndMachineViews));
        }

        private static void Build_ProjectPersonAndMachineViews()
        {
            var a = Entry("P-01", "项目甲", "机台A", "machine|A", "归档A", "张三", "E01", 5, "2026-12-01 09:00:00", "2026-12-01 10:00:00");
            var b = Entry("P-02", "项目甲", "机台B", "machine|B", "归档B", "张三", "E01", 3, "2026-12-02 09:00:00", "2026-12-02 10:00:00");
            var c = Entry("P-03", "项目乙", "机台C", "machine|C", "归档C", "李四", "E02", 2, "2026-12-03 09:00:00", "2026-12-03 10:00:00");
            var aggregate = new ArchiveStatsAggregate
            {
                Counted = new List<ArchiveStatsEntry> { a, b, c },
                LatestPerTask = new List<ArchiveStatsEntry> { a, b, c }
            };

            var service = new ArchiveProjectPersonAnalysisService();
            var projects = service.BuildProjects(aggregate);
            var projectA = projects.Single(x => x.ProjectName == "项目甲");
            AssertEx.Equal(2, projectA.ArchiveCount);
            AssertEx.Equal(2, projectA.MachineCount);
            AssertEx.Equal(1, projectA.ExecutorCount);
            AssertEx.Equal(4, projectA.Completed); // 两条归档各完成 2 项，项目视图按去重归档求和
            AssertEx.Equal(50, projectA.CompletionRate.Value);

            var people = service.BuildPeople(aggregate);
            var zhang = people.Single(x => x.EmployeeNo == "E01");
            AssertEx.Equal(8, zhang.ActionCount);
            AssertEx.Equal(1, zhang.ProjectCount);
            AssertEx.Equal(2, zhang.MachineCount);
            AssertEx.Equal(2, zhang.SourceArchiveCount);
            AssertEx.Equal(8, zhang.StatusCompleted);
            AssertEx.Equal(2, zhang.StatusAbnormal);
            AssertEx.Equal("2026-12-01 09:00:00", zhang.FirstActionText);
            AssertEx.Equal("2026-12-02 10:00:00", zhang.LastActionText);

            var personalMachines = service.BuildPersonMachines(aggregate, zhang.IdentityKey);
            AssertEx.Equal(2, personalMachines.Count);
            AssertEx.Equal(5, personalMachines.Single(x => x.MachineName == "机台A").ActionCount);
            AssertEx.Equal(3, personalMachines.Single(x => x.MachineName == "机台B").ActionCount);
            AssertEx.Equal(5, personalMachines.Single(x => x.MachineName == "机台A").StatusCompleted);
            AssertEx.True(personalMachines.All(x => x.PersonKey == zhang.IdentityKey));
            AssertEx.Equal(0, service.BuildPersonMachines(aggregate, "不存在|E99").Count);
            var recent = service.BuildRecentExecutions(aggregate, zhang.IdentityKey, null, 20);
            AssertEx.Equal(2, recent.Count);
            AssertEx.Equal(1, service.BuildRecentExecutions(aggregate, zhang.IdentityKey, "machine|A", 20).Count);
            AssertEx.Equal("归档A.fclogx", recent.Single(x => x.MachineIdentity == "machine|A").FilePath);
        }

        private static ArchiveStatsEntry Entry(string taskNo, string project, string machine, string machineIdentity,
            string fileName, string person, string employeeNo, int actions, string first, string last)
        {
            return new ArchiveStatsEntry
            {
                FilePath = fileName + ".fclogx",
                FileName = fileName + ".fclogx",
                TaskNo = taskNo,
                ProjectName = project,
                MachineName = machine,
                MachineIdentity = machineIdentity,
                IntegrityOk = true,
                Parsed = true,
                ExporterUserId = "exporter-" + fileName,
                ActiveItems = 4,
                Completed = 2,
                NotCompleted = 1,
                Abnormal = 1,
                NotApplicable = 0,
                NotRecorded = 0,
                ExecutionRecords = new List<ArchiveStatsExecutionRecord>
                {
                    new ArchiveStatsExecutionRecord
                    {
                        PersonKey = ArchiveStatsRules.PersonKey(person, employeeNo),
                        PersonName = person,
                        EmployeeNo = employeeNo,
                        ActionType = "状态记录",
                        CheckCode = "T-01",
                        ItemName = "测试检查项",
                        StatusText = "完成",
                        TimeText = last,
                        FilePath = fileName + ".fclogx",
                        TaskNo = taskNo,
                        MachineIdentity = machineIdentity,
                        MachineName = machine,
                        ProjectName = project
                    }
                },
                Executors = new List<ArchiveStatsExecutor>
                {
                    new ArchiveStatsExecutor
                    {
                        Name = person,
                        EmployeeNo = employeeNo,
                        ActionCount = actions,
                        StatusCompleted = actions,
                        StatusAbnormal = 1,
                        FirstActionText = first,
                        LastActionText = last
                    }
                }
            };
        }
    }
}
