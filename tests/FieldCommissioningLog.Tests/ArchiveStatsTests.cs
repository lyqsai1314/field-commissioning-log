using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    /// <summary>
    /// 阶段 2 统计口径测试（docs/统计口径说明.md）：
    /// 服务层聚合结果必须与逐条归档明细一致；不适用不计入完成率分母；同任务+同导出人只计最新版本；
    /// 不同导出人是不同视图不合并；人员执行统计按任务取最新归档防重复累计；完整性失败归档排除出正常统计。
    /// </summary>
    public static class ArchiveStatsTests
    {
        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("归档统计：单份归档统计与逐条明细一致，不适用不计入完成率分母", Stats_SingleArchive_ItemLevel));
            list.Add(new KeyValuePair<string, Action>("归档统计：同任务同导出人只计最新版本，历史版本保留在明细与排除列表", Stats_Dedup_SameTaskSameExporter));
            list.Add(new KeyValuePair<string, Action>("归档统计：不同导出人是不同视图不合并；人员执行统计按任务取最新防重复累计", Stats_MultiExporter_PersonDedup));
            list.Add(new KeyValuePair<string, Action>("归档统计：完整性失败归档被排除出正常统计并给出原因", Stats_IntegrityFailed_Excluded));
            list.Add(new KeyValuePair<string, Action>("归档统计：机台按任务+机台文本组合识别不按名称合并；空项目/空机台归类不丢弃", Stats_Machine_Project_Identity));
            list.Add(new KeyValuePair<string, Action>("归档统计：口径规则单元校验（完成率分母/去重键/人员键）", Stats_Rules_Unit));
        }

        private static string CreateTask(TestEnv env, User user, string sid, string taskNo, string taskName,
            string projectName, string machineName, string[] rowSpecs, string[] statuses)
        {
            string xlsx = Path.Combine(env.Root, "tpl_" + Guid.NewGuid().ToString("N") + ".xlsx");
            var rows = new string[rowSpecs.Length][];
            for (int i = 0; i < rowSpecs.Length; i++)
            {
                var cells = rowSpecs[i].Split('\u0001');
                cells[6] = (i + 1).ToString();
                rows[i] = cells;
            }
            TestExcelFactory.WriteStandardTemplate(xlsx, taskNo, taskName, "V1", rows, null, projectName, machineName);
            var preview = env.S.ExcelImport.ParseFile(xlsx);
            AssertEx.False(preview.HasBlockingErrors, "测试模板解析错误: " + (preview.Errors.Count > 0 ? preview.Errors[0].Describe() : ""));
            var result = env.S.Import.Commit(preview, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = preview.TaskInfo }, user, sid, null);
            string taskId = result.TaskId;
            var items = env.S.Tasks.ListItems(taskId);
            for (int i = 0; i < statuses.Length && i < items.Count; i++)
            {
                if (!string.IsNullOrEmpty(statuses[i]))
                    env.S.Execution.SetStatus(user, sid, items[i].TaskItemId, statuses[i], "统计测试备注", false);
            }
            return taskId;
        }

        private static string ExportArchive(TestEnv env, User user, string sid, string taskId, string archiveNo)
        {
            string pdfPath;
            ReportData data;
            var exp = env.S.Reports.Export(taskId, user, archiveNo, sid, out pdfPath, out data);
            var ar = env.S.Archives.Export(taskId, exp, pdfPath, data, user, sid);
            return ar.FilePath;
        }

        /// <summary>篡改归档内的 checklist.json（追加字节），使完整性校验失败。</summary>
        private static void TamperArchive(string path)
        {
            var entries = new List<KeyValuePair<string, byte[]>>();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                foreach (var e in zip.Entries)
                {
                    if (e.FullName.EndsWith("/")) continue;
                    using (var s = e.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        var bytes = ms.ToArray();
                        if (string.Equals(e.FullName, "checklist.json", StringComparison.Ordinal))
                        {
                            var extra = System.Text.Encoding.UTF8.GetBytes(" ");
                            var b2 = new byte[bytes.Length + extra.Length];
                            Array.Copy(bytes, b2, bytes.Length);
                            Array.Copy(extra, 0, b2, bytes.Length, extra.Length);
                            bytes = b2;
                        }
                        entries.Add(new KeyValuePair<string, byte[]>(e.FullName, bytes));
                    }
                }
            }
            File.Delete(path);
            using (var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
            {
                foreach (var kv in entries)
                {
                    var entry = zip.CreateEntry(kv.Key, CompressionLevel.Optimal);
                    using (var es = entry.Open()) es.Write(kv.Value, 0, kv.Value.Length);
                }
            }
        }

        private static ArchiveStatisticsService Stats(TestEnv env)
        {
            return new ArchiveStatisticsService(env.Paths, null);
        }

        private static void Stats_SingleArchive_ItemLevel()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("张三", "E8001");
                string taskId = CreateTask(env, user, sid, "ST-001", "统计一致性任务", "新能源产线改造", "机台A-01",
                    new[]
                    {
                        TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"),
                        TestData.RowSpec("SW-002", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工"),
                        TestData.RowSpec("SW-003", "检查安全门", "正常", "是", "", "机械", "电工"),
                        TestData.RowSpec("SW-004", "检查工位", "存在", "是", "", "机械", "电工")
                    },
                    new[] { ItemStatus.Completed, ItemStatus.NotCompleted, ItemStatus.Abnormal, ItemStatus.NotApplicable });
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                string p1 = ExportArchive(env, user, sid, taskId, "ARC-S1");

                var entries = Stats(env).Build(new[] { p1 });
                AssertEx.Equal(1, entries.Count);
                var e = entries[0];
                AssertEx.True(e.IntegrityOk, "完整性应通过: " + e.IntegrityText);
                AssertEx.True(e.Parsed, "载荷应解析成功: " + string.Join(";", e.Problems));
                AssertEx.True(e.FromPayloadStats, "应优先使用 task.json Stats");
                AssertEx.Equal(4, e.ActiveItems);
                AssertEx.Equal(1, e.Completed);
                AssertEx.Equal(1, e.NotCompleted);
                AssertEx.Equal(1, e.Abnormal);
                AssertEx.Equal(1, e.NotApplicable);
                AssertEx.Equal(0, e.NotRecorded);
                AssertEx.Equal(33, e.CompletionRate.Value); // 分母 = 4 - 1(不适用) = 3；1/3 ≈ 33%
                AssertEx.Equal("新能源产线改造", e.ProjectName);
                AssertEx.Equal("机台A-01", e.MachineName);
                AssertEx.Equal("张三", e.ExporterName);
                AssertEx.Equal(8, e.EventCount); // 4 条导入新增 + 4 条状态记录
                AssertEx.True(e.Executors.Count == 1, "执行人应为张三一人（导入新增不计执行）");
                AssertEx.Equal("张三", e.Executors[0].Name);
                AssertEx.Equal(4, e.Executors[0].ActionCount); // 只有 4 条状态记录计入执行

                var agg = Stats(env).Aggregate(entries, false);
                AssertEx.Equal(1, agg.ViewCount);
                AssertEx.Equal(4, agg.TotalActive);
                AssertEx.Equal(1, agg.TotalCompleted);
                AssertEx.Equal(33, agg.CompletionRate.Value);
                AssertEx.Equal(0, agg.Failed.Count);
            }
        }

        private static void Stats_Dedup_SameTaskSameExporter()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("张三", "E8001");
                string taskId = CreateTask(env, user, sid, "ST-101", "版本去重任务", "项目P1", "机台B-02",
                    new[]
                    {
                        TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"),
                        TestData.RowSpec("SW-002", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工")
                    },
                    new[] { ItemStatus.Completed, null });
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                string p1 = ExportArchive(env, user, sid, taskId, "ARC-D1");
                env.Clock.Advance(TimeSpan.FromMinutes(5));
                string p2 = ExportArchive(env, user, sid, taskId, "ARC-D2");

                var svc = Stats(env);
                var entries = svc.Build(new[] { p1, p2 });
                AssertEx.Equal(2, entries.Count);
                AssertEx.Equal(2, entries.Count(e => e.IntegrityOk && e.Parsed));

                var agg = svc.Aggregate(entries, true);
                AssertEx.Equal(2, agg.Trusted.Count);
                AssertEx.Equal(1, agg.Counted.Count, "同任务+同导出人应只计最新一份");
                AssertEx.Equal(1, agg.ExcludedByDedup.Count);
                AssertEx.Equal("ARC-D2", agg.Counted[0].ArchiveNo, "应取导出时间最新的版本");
                // 明细保留全部历史版本
                AssertEx.True(agg.All.Count == 2, "全部条目仍可用于明细查看");
            }
        }

        private static void Stats_MultiExporter_PersonDedup()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("张三", "E8001");
                string taskId = CreateTask(env, u1, sid1, "ST-201", "多导出人任务", "项目P2", "机台C-03",
                    new[]
                    {
                        TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"),
                        TestData.RowSpec("SW-002", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工")
                    },
                    new[] { ItemStatus.Completed, ItemStatus.Abnormal });
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                string p1 = ExportArchive(env, u1, sid1, taskId, "ARC-M1");
                env.Clock.Advance(TimeSpan.FromMinutes(2));

                var (u2, sid2) = env.NewUserAndLogin("李四", "E8002");
                string p2 = ExportArchive(env, u2, sid2, taskId, "ARC-M2");

                var svc = Stats(env);
                var entries = svc.Build(new[] { p1, p2 });
                var agg = svc.Aggregate(entries, true);
                AssertEx.Equal(2, agg.Counted.Count, "不同导出人是不同视图，不去重");
                AssertEx.Equal(0, agg.ExcludedByDedup.Count);

                // 张三视图：2 完成 0；李四视图：全部未记录
                var zhang = agg.Counted.Single(e => e.ExporterName == "张三");
                var li = agg.Counted.Single(e => e.ExporterName == "李四");
                AssertEx.Equal(1, zhang.Completed);
                AssertEx.Equal(2, li.NotRecorded);
                // 李四视图：分母 2（无不适用）有效，完成 0 → 完成率 0%（不是「—」）
                AssertEx.Equal(0, li.CompletionRate ?? -1);
                AssertEx.Equal(2, li.ActiveItems - li.NotApplicable);

                // 人员执行统计按任务取最新归档合并：张三 2 次状态记录只计一次，不因两份视图重复累计；导入新增不计执行
                var merged = svc.MergeExecutors(agg.LatestPerTask);
                AssertEx.True(agg.LatestPerTask.Count == 1, "同一任务应只取最新一份用于人员统计");
                AssertEx.Equal(1, merged.Count);
                AssertEx.Equal("张三", merged[0].Name);
                AssertEx.Equal(2, merged[0].ActionCount, "张三的执行动作不应因李四也导出而重复累计");
            }
        }

        private static void Stats_IntegrityFailed_Excluded()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("张三", "E8001");
                string taskId = CreateTask(env, user, sid, "ST-301", "坏归档任务", "项目P3", "机台D-04",
                    new[] { TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                string p1 = ExportArchive(env, user, sid, taskId, "ARC-B1");
                TamperArchive(p1);

                var svc = Stats(env);
                // 不存在的路径与空白路径应被跳过，不产生条目也不抛异常
                AssertEx.Equal(0, svc.Build(new[] { (string)null, "", @"Z:\不存在\缺失.fclogx", p1 }).Count(e => e == null));
                var entries = svc.Build(new[] { p1 });
                AssertEx.Equal(1, entries.Count);
                AssertEx.False(entries[0].IntegrityOk, "篡改后完整性应失败");
                AssertEx.False(entries[0].Parsed, "失败归档不参与统计");
                AssertEx.True(entries[0].Problems.Count > 0, "应给出失败原因");

                var agg = svc.Aggregate(entries, true);
                AssertEx.Equal(0, agg.Trusted.Count);
                AssertEx.Equal(1, agg.Failed.Count);
                AssertEx.Equal(0, agg.Counted.Count);
                AssertEx.Equal(0, agg.TotalActive);
                AssertEx.False(agg.CompletionRate.HasValue, "无可统计条目时完成率应为 null（显示「—」）");
            }
        }

        private static void Stats_Machine_Project_Identity()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("张三", "E8001");
                string t1 = CreateTask(env, user, sid, "ST-401", "机台识别一", "新能源产线改造", "机台A-01",
                    new[] { TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                string t2 = CreateTask(env, user, sid, "ST-402", "机台识别二", "新能源产线改造", "机台A-01",
                    new[] { TestData.RowSpec("SW-001", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                string t3 = CreateTask(env, user, sid, "ST-403", "字段缺失任务", "", "",
                    new[] { TestData.RowSpec("SW-001", "检查工位", "存在", "是", "", "机械", "电工") },
                    new[] { ItemStatus.NotApplicable });
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                var paths = new[]
                {
                    ExportArchive(env, user, sid, t1, "ARC-X1"),
                    ExportArchive(env, user, sid, t2, "ARC-X2"),
                    ExportArchive(env, user, sid, t3, "ARC-X3")
                };

                var svc = Stats(env);
                var entries = svc.Build(paths);
                var agg = svc.Aggregate(entries, true);
                AssertEx.Equal(3, agg.Counted.Count);

                var e1 = entries.Single(e => e.TaskNo == "ST-401");
                var e2 = entries.Single(e => e.TaskNo == "ST-402");
                var e3 = entries.Single(e => e.TaskNo == "ST-403");
                // 相同机台名 + 不同任务编号 → 不同机台组合，不合并
                AssertEx.Equal("机台A-01", e1.MachineName);
                AssertEx.True(e1.MachineIdentity != e2.MachineIdentity, "相同机台名不同任务不得合并为同一台机");
                // 空字段归类不丢弃
                AssertEx.Equal("（未记录机台）", e3.MachineName);
                AssertEx.Equal("（未填写项目）", e3.ProjectName);
                // 项目分组：2 份在「新能源产线改造」，1 份在「（未填写项目）」
                AssertEx.Equal(2, agg.Counted.Count(e => e.ProjectName == "新能源产线改造"));
                AssertEx.Equal(1, agg.Counted.Count(e => e.ProjectName == "（未填写项目）"));
            }
        }

        private static void Stats_Rules_Unit()
        {
            // 完成率分母：不适用不计入；有效分母 ≤ 0 → null
            AssertEx.Equal(33, ArchiveStatsRules.CompletionRate(4, 1, 1).Value);
            AssertEx.Equal(100, ArchiveStatsRules.CompletionRate(3, 3, 0).Value);
            AssertEx.Equal(50, ArchiveStatsRules.CompletionRate(5, 2, 1).Value);
            AssertEx.False(ArchiveStatsRules.CompletionRate(0, 0, 0).HasValue);
            AssertEx.False(ArchiveStatsRules.CompletionRate(2, 0, 2).HasValue);

            // 去重键：同任务+同导出人 → 同键；未识别任务编号 → 按文件隔离
            var a = new ArchiveStatsEntry { TaskNo = "T-1", ExporterUserId = "u1" };
            var b = new ArchiveStatsEntry { TaskNo = "T-1", ExporterUserId = "u1" };
            AssertEx.Equal(a.DedupKey, b.DedupKey);
            var c = new ArchiveStatsEntry { TaskNo = "T-1", ExporterUserId = "u2" };
            AssertEx.True(a.DedupKey != c.DedupKey, "不同导出人不得合并");
            var d1 = new ArchiveStatsEntry { TaskNo = null, FilePath = @"C:\a.fclogx" };
            var d2 = new ArchiveStatsEntry { TaskNo = null, FilePath = @"C:\b.fclogx" };
            AssertEx.True(d1.DedupKey != d2.DedupKey, "任务编号未识别时按文件隔离");
            // 无工号人员：仅按姓名（不与其他来源合并）
            AssertEx.Equal("张三|E1", ArchiveStatsRules.PersonKey("张三", "E1"));
            AssertEx.Equal("张三", ArchiveStatsRules.PersonKey("张三", ""));
        }
    }
}
