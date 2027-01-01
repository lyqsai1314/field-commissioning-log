using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using ClosedXML.Excel;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    /// <summary>
    /// 阶段 2 统计口径测试（docs/统计口径说明.md）：
    /// 服务层聚合结果必须与逐条归档明细一致；不适用不计入完成率分母；同任务+同机台+同导出人只计最新版本（不同机台不合并）；
    /// 不同导出人是不同视图不合并；人员执行统计按机台组合取最新防重复累计；完整性失败/必需载荷缺失排除出正常统计；
    /// 签名无效但完整性通过的归档隔离出正常统计层；复核人计入执行统计；执行人时间跨归档正确合并。
    /// </summary>
    public static class ArchiveStatsTests
    {
        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("归档统计：单份归档统计与逐条明细一致，不适用不计入完成率分母", Stats_SingleArchive_ItemLevel));
            list.Add(new KeyValuePair<string, Action>("归档统计：同任务同机台同导出人只计最新版本，历史版本保留在明细与排除列表", Stats_Dedup_SameTaskSameExporter));
            list.Add(new KeyValuePair<string, Action>("归档统计：同任务编号不同机台不去重，人员执行统计按机台组合取最新", Stats_Dedup_SameTaskNo_DiffMachine));
            list.Add(new KeyValuePair<string, Action>("归档统计：不同导出人是不同视图不合并；人员执行统计防重复累计", Stats_MultiExporter_PersonDedup));
            list.Add(new KeyValuePair<string, Action>("归档统计：完整性失败归档被排除出正常统计并给出原因", Stats_IntegrityFailed_Excluded));
            list.Add(new KeyValuePair<string, Action>("归档统计：必需载荷缺失/为空/JSON null 识别为解析失败，可选载荷缺失按兼容处理", Stats_PayloadCompleteness));
            list.Add(new KeyValuePair<string, Action>("归档统计：签名无效但完整性通过的归档隔离出正常统计层", Stats_SignatureLayering));
            list.Add(new KeyValuePair<string, Action>("归档统计：复核人计入执行统计；执行人时间跨归档正确合并", Stats_ReviewExecutor_TimeMerge));
            list.Add(new KeyValuePair<string, Action>("归档统计：机台按任务+机台文本组合识别不按名称合并；空项目/空机台归类不丢弃", Stats_Machine_Project_Identity));
            list.Add(new KeyValuePair<string, Action>("归档统计：缺少机台标识时按归档文件隔离，不自动去重", Stats_MissingMachine_Identity));
            list.Add(new KeyValuePair<string, Action>("归档统计：members.json 缺失时仍保留 history 执行人", Stats_MergeExecutors_WithoutMembersPayload));
            list.Add(new KeyValuePair<string, Action>("机台体检：同一机台名称跨任务编号与项目汇总，排除无机台名称记录", MachineHealth_CrossTaskProject));
            list.Add(new KeyValuePair<string, Action>("机台体检：XLSX 导出包含汇总、来源归档、排除项和统计口径", MachineHealth_XlsxExport));
            list.Add(new KeyValuePair<string, Action>("归档统计：口径规则单元校验（完成率分母/去重键/人员键/签名分层）", Stats_Rules_Unit));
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
                            var extra = Encoding.UTF8.GetBytes(" ");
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
            WriteZip(path, entries);
        }

        /// <summary>
        /// 把归档内指定载荷替换为新内容，并同步更新 manifest.json 与 integrity.json 中该文件的哈希登记。
        /// 模拟“内容被替换且清单同步改写”的归档：完整性校验可通过，但载荷层异常由统计服务识别。
        /// </summary>
        private static void ReplaceArchiveEntry(string path, string entryName, byte[] newContent)
        {
            string manifestJson, integrityJson;
            var files = ReadArchiveEntries(path, entryName, newContent, out manifestJson, out integrityJson);
            var manifest = JsonHelper.Deserialize<ArchiveManifest>(manifestJson);
            var integrity = JsonHelper.Deserialize<ArchiveIntegrity>(integrityJson);
            string sha = Sha256Helper.ComputeBytes(newContent);
            PatchFileEntry(manifest != null ? manifest.Files : null, entryName, newContent.LongLength, sha);
            PatchFileEntry(integrity != null ? integrity.Files : null, entryName, newContent.LongLength, sha);
            File.Delete(path);
            WriteArchive(path, files, manifest, integrity);
        }

        /// <summary>向归档追加 signing/signature.json（校验器对该路径豁免“额外文件”检查），用于构造“完整性通过但签名无效”的样本。</summary>
        private static void AddInvalidSigningFile(string path, string signatureJson)
        {
            string manifestJson, integrityJson;
            var files = ReadArchiveEntries(path, null, null, out manifestJson, out integrityJson);
            var manifest = JsonHelper.Deserialize<ArchiveManifest>(manifestJson);
            var integrity = JsonHelper.Deserialize<ArchiveIntegrity>(integrityJson);
            files.Add(new KeyValuePair<string, byte[]>(ArchiveFormat.SigningPath, Encoding.UTF8.GetBytes(signatureJson)));
            File.Delete(path);
            WriteArchive(path, files, manifest, integrity);
        }

        private static List<KeyValuePair<string, byte[]>> ReadArchiveEntries(string path, string replaceName, byte[] replaceContent,
            out string manifestJson, out string integrityJson)
        {
            manifestJson = null;
            integrityJson = null;
            var files = new List<KeyValuePair<string, byte[]>>();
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
                        if (string.Equals(e.FullName, "manifest.json", StringComparison.Ordinal))
                        {
                            manifestJson = Encoding.UTF8.GetString(bytes);
                            continue;
                        }
                        if (string.Equals(e.FullName, "integrity.json", StringComparison.Ordinal))
                        {
                            integrityJson = Encoding.UTF8.GetString(bytes);
                            continue;
                        }
                        if (replaceName != null && string.Equals(e.FullName, replaceName, StringComparison.Ordinal))
                            bytes = replaceContent;
                        files.Add(new KeyValuePair<string, byte[]>(e.FullName, bytes));
                    }
                }
            }
            return files;
        }

        private static void PatchFileEntry(List<ArchiveFileEntry> list, string entryName, long length, string sha256)
        {
            var fe = list != null ? list.FirstOrDefault(x => x != null && string.Equals(x.Path, entryName, StringComparison.Ordinal)) : null;
            AssertEx.True(fe != null, "归档清单应包含条目 " + entryName);
            fe.Length = length;
            fe.Sha256 = sha256;
        }

        private static void WriteArchive(string path, List<KeyValuePair<string, byte[]>> files, ArchiveManifest manifest, ArchiveIntegrity integrity)
        {
            byte[] manifestBytes = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(manifest));
            // 导出器把 manifest.json 本身登记在 integrity 清单中（先写 manifest 后写 integrity）——重写后必须同步更新其登记
            if (integrity != null && integrity.Files != null)
            {
                var mfe = integrity.Files.FirstOrDefault(x => x != null && string.Equals(x.Path, "manifest.json", StringComparison.Ordinal));
                if (mfe != null)
                {
                    mfe.Length = manifestBytes.LongLength;
                    mfe.Sha256 = Sha256Helper.ComputeBytes(manifestBytes);
                }
            }
            byte[] integrityBytes = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(integrity));
            var all = new List<KeyValuePair<string, byte[]>>
            {
                new KeyValuePair<string, byte[]>("manifest.json", manifestBytes),
                new KeyValuePair<string, byte[]>("integrity.json", integrityBytes)
            };
            all.AddRange(files);
            WriteZip(path, all);
        }

        private static void WriteZip(string path, List<KeyValuePair<string, byte[]>> entries)
        {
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
                AssertEx.Equal(1, e.Executors[0].StatusCompleted);
                AssertEx.Equal(1, e.Executors[0].StatusNotCompleted);
                AssertEx.Equal(1, e.Executors[0].StatusAbnormal);
                AssertEx.Equal(1, e.Executors[0].StatusNotApplicable);
                AssertEx.Equal(4, e.ExecutionRecords.Count, "应保留可追溯的实际执行事件");
                AssertEx.True(e.ExecutionRecords.Any(x => x.PersonName == "张三" && x.StatusText == "完成" && x.CheckCode == "SW-001"),
                    "个人执行事件应保留人员、状态、检查编号和来源归档");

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
                // 不存在的路径与空白路径应被跳过：不产生条目、不抛异常（严格校验输出数量为 0）
                AssertEx.Equal(0, svc.Build(new[] { (string)null, "", @"Z:\不存在\缺失.fclogx" }).Count);
                AssertEx.Equal(0, svc.Build(null).Count);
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

        private static void Stats_Dedup_SameTaskNo_DiffMachine()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("张三", "E8001");
                // 同一任务编号在两台机台上复用（单机单装下任务编号是用户手工维护的文本，可复用）
                string t1 = CreateTask(env, user, sid, "ST-501", "同编号机台一", "项目P5", "机台G-01",
                    new[] { TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                string t2 = CreateTask(env, user, sid, "ST-501", "同编号机台二", "项目P5", "机台G-02",
                    new[] { TestData.RowSpec("SW-002", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                var paths = new[]
                {
                    ExportArchive(env, user, sid, t1, "ARC-P1"),
                    ExportArchive(env, user, sid, t2, "ARC-P2")
                };

                var svc = Stats(env);
                var entries = svc.Build(paths);
                AssertEx.Equal(2, entries.Count);
                AssertEx.True(entries.All(e => e.IntegrityOk && e.Parsed), "两份归档均应完整解析");
                AssertEx.True(entries[0].MachineIdentity != entries[1].MachineIdentity, "同任务编号不同机台 → 机台组合必须不同");
                AssertEx.True(entries[0].DedupKey != entries[1].DedupKey, "同任务编号不同机台不得去重合并");

                var agg = svc.Aggregate(entries, true);
                AssertEx.Equal(2, agg.Counted.Count, "同任务编号+同导出人但不同机台：两台机都计入，不得误合并");
                AssertEx.Equal(0, agg.ExcludedByDedup.Count);
                AssertEx.Equal(2, agg.LatestPerTask.Count, "人员统计按机台组合取最新，两台机的事件集都保留");
                AssertEx.Equal(1, agg.Counted.Count(e => e.MachineName == "机台G-01"));
                AssertEx.Equal(1, agg.Counted.Count(e => e.MachineName == "机台G-02"));

                // 人员执行统计：两台机各 1 条状态记录 → 张三 2 次（按任务编号分组时会丢失一台机的记录）
                var merged = svc.MergeExecutors(agg.LatestPerTask);
                var zhang = merged.Single(x => x.Name == "张三");
                AssertEx.Equal(2, zhang.ActionCount, "两台机的执行记录都应计入同一人");
            }
        }

        private static void Stats_PayloadCompleteness()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("张三", "E8001");
                string t1 = CreateTask(env, user, sid, "ST-511", "必需载荷缺失任务", "项目P6", "机台H-01",
                    new[] { TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                string t2 = CreateTask(env, user, sid, "ST-512", "JSONnull载荷任务", "项目P6", "机台H-02",
                    new[] { TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                string t3 = CreateTask(env, user, sid, "ST-513", "可选载荷缺失任务", "项目P6", "机台H-03",
                    new[] { TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                string p1 = ExportArchive(env, user, sid, t1, "ARC-C1");
                string p2 = ExportArchive(env, user, sid, t2, "ARC-C2");
                string p3 = ExportArchive(env, user, sid, t3, "ARC-C3");
                // 清单哈希同步改写 → 完整性仍通过；但 task.json 为空 = 必需载荷缺失
                ReplaceArchiveEntry(p1, "task.json", new byte[0]);
                // history.json 内容是合法 JSON null → 必需载荷内容为空
                ReplaceArchiveEntry(p2, "history.json", Encoding.UTF8.GetBytes("null"));
                // members.json 为 JSON null → 可选载荷，兼容处理
                ReplaceArchiveEntry(p3, "members.json", Encoding.UTF8.GetBytes("null"));

                var svc = Stats(env);
                var entries = svc.Build(new[] { p1, p2, p3 });
                AssertEx.Equal(3, entries.Count);
                AssertEx.True(entries.All(e => e.IntegrityOk), "三份归档清单哈希已同步，完整性均应通过：" +
                    string.Join(" || ", entries.Select(e => e.FileName + " => " + e.IntegrityText + " [" + string.Join("; ", e.Problems) + "]")));

                var e1 = entries.Single(e => e.FileName == Path.GetFileName(p1));
                AssertEx.False(e1.Parsed, "task.json 为空是必需载荷缺失 → 解析失败");
                AssertEx.True(e1.Problems.Any(p => p.Contains("task.json")), "应给出 task.json 缺失原因: " + string.Join(";", e1.Problems));

                var e2 = entries.Single(e => e.FileName == Path.GetFileName(p2));
                AssertEx.False(e2.Parsed, "history.json 为 JSON null 是必需载荷内容为空 → 解析失败");
                AssertEx.True(e2.Problems.Any(p => p.Contains("history.json")), "应给出 history.json 原因: " + string.Join(";", e2.Problems));

                var e3 = entries.Single(e => e.FileName == Path.GetFileName(p3));
                AssertEx.True(e3.Parsed, "members.json 是可选载荷 → 其余统计继续");
                AssertEx.False(e3.HasMemberPayload, "人员信息标注不完整");
                AssertEx.True(e3.Executors.Count == 1, "执行人仍从 history.json 事件解析");
                AssertEx.Equal("张三", e3.Executors[0].Name);
                AssertEx.True(e3.Problems.Any(p => p.Contains("members.json")), "应给出人员信息不完整标注: " + string.Join(";", e3.Problems));

                var agg = svc.Aggregate(entries, true);
                AssertEx.Equal(1, agg.Trusted.Count, "仅可选载荷缺失的归档进入可信层");
                AssertEx.Equal(2, agg.Failed.Count, "必需载荷缺失的两份进失败层");
                AssertEx.Equal(1, agg.Counted.Count);
                AssertEx.Equal(0, agg.SignatureRisk.Count);
                var mergedExecutors = svc.MergeExecutors(agg.LatestPerTask);
                AssertEx.Equal(1, mergedExecutors.Count, "members.json 缺失不能导致 history 执行人从人员汇总中消失");
                AssertEx.Equal("张三", mergedExecutors[0].Name);
            }
        }

        private static void Stats_SignatureLayering()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("张三", "E8001");
                string t1 = CreateTask(env, user, sid, "ST-521", "未签名归档", "项目P7", "机台J-01",
                    new[] { TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                string t2 = CreateTask(env, user, sid, "ST-522", "签名无效归档", "项目P7", "机台J-02",
                    new[] { TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工") },
                    new[] { ItemStatus.Completed });
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                string p1 = ExportArchive(env, user, sid, t1, "ARC-SG1");
                string p2 = ExportArchive(env, user, sid, t2, "ARC-SG2");
                // 追加类型错误的签名文件（校验器对 signing 路径豁免额外文件检查）→ 完整性通过但签名无效
                AddInvalidSigningFile(p2, "{\"Type\":\"WrongSignatureType\",\"DigestAlgorithm\":\"SHA-256\",\"SignatureAlgorithm\":\"RSA-PKCS1-SHA256\"}");

                var svc = Stats(env);
                var entries = svc.Build(new[] { p1, p2 });
                AssertEx.Equal(2, entries.Count);
                AssertEx.True(entries.All(e => e.IntegrityOk), "两份归档完整性均应通过");

                var unsigned = entries.Single(e => e.FileName == Path.GetFileName(p1));
                AssertEx.Equal(ArchiveSignatureStatus.NotProvided, unsigned.SignatureStatus);
                AssertEx.False(unsigned.HasSignatureRisk, "未提供签名的归档允许参与正常统计（当前产品口径）");

                var invalid = entries.Single(e => e.FileName == Path.GetFileName(p2));
                AssertEx.Equal(ArchiveSignatureStatus.Invalid, invalid.SignatureStatus);
                AssertEx.True(invalid.HasSignatureRisk, "已携带签名但验签失败 → 签名风险层");
                AssertEx.True(invalid.Parsed, "签名风险层的载荷本身可解析（隔离原因只有签名）");

                var agg = svc.Aggregate(entries, true);
                AssertEx.Equal(1, agg.Trusted.Count, "未签名归档在可信层");
                AssertEx.Equal(1, agg.SignatureRisk.Count, "签名无效归档被隔离出正常统计");
                AssertEx.Equal(1, agg.Counted.Count, "签名无效归档不计入正常统计");
                AssertEx.Equal(0, agg.Failed.Count, "签名风险不是完整性/解析失败");
                AssertEx.Equal(1, agg.Counted[0].ActiveItems, "合计只含可信归档");
                AssertEx.Equal(1, agg.LatestPerTask.Count, "人员统计口径只含未签名归档");
                AssertEx.True(agg.LatestPerTask[0].FileName == Path.GetFileName(p1), "人员统计不含签名无效归档");
            }
        }

        private static void Stats_ReviewExecutor_TimeMerge()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("张三", "E8001");
                string t1 = CreateTask(env, u1, sid1, "ST-531", "复核与时间合并一", "项目P8", "机台K-01",
                    new[]
                    {
                        TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"),
                        TestData.RowSpec("SW-002", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工")
                    },
                    new[] { ItemStatus.Completed, ItemStatus.Abnormal });
                string time1Text = TimeText.ToLocalDisplay(env.Clock.UtcNow); // 张三在机台 K-01 的执行时间
                var (u2, sid2) = env.NewUserAndLogin("李四", "E8002");
                var items1 = env.S.Tasks.ListItems(t1);
                env.S.Execution.AddReview(u2, sid2, items1[0].TaskItemId, ReviewResults.Pass, "复核通过", false);

                env.Clock.Advance(TimeSpan.FromMinutes(5));
                string p1 = ExportArchive(env, u1, sid1, t1, "ARC-R1");

                env.Clock.Advance(TimeSpan.FromMinutes(5));
                string t2 = CreateTask(env, u1, sid1, "ST-532", "复核与时间合并二", "项目P8", "机台K-02",
                    new[] { TestData.RowSpec("SW-001", "检查工位", "存在", "是", "", "机械", "电工") },
                    new[] { ItemStatus.Completed });
                string time2Text = TimeText.ToLocalDisplay(env.Clock.UtcNow); // 张三在机台 K-02 的执行时间（更晚）
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                string p2 = ExportArchive(env, u1, sid1, t2, "ARC-R2");

                var svc = Stats(env);
                var entries = svc.Build(new[] { p1, p2 });
                AssertEx.True(entries.All(e => e.IntegrityOk && e.Parsed), "两份归档均应完整解析");

                // 复核人计入执行统计（复核事件与状态记录事件同为执行来源）
                var e1 = entries.Single(e => e.TaskNo == "ST-531");
                AssertEx.Equal(1, e1.ReviewCount);
                var zhang1 = e1.Executors.Single(x => x.Name == "张三");
                var li = e1.Executors.Single(x => x.Name == "李四");
                AssertEx.Equal(2, zhang1.ActionCount, "张三 2 条状态记录");
                AssertEx.Equal(1, li.ActionCount, "李四 1 条复核记录计入执行统计");
                AssertEx.Equal(time1Text, zhang1.FirstActionText, "首末时间应与实际执行时间一致");

                var e2 = entries.Single(e => e.TaskNo == "ST-532");
                var zhang2 = e2.Executors.Single(x => x.Name == "张三");
                AssertEx.Equal(time2Text, zhang2.LastActionText);

                // 跨归档合并时间：最早=机台K-01，最近=机台K-02（不依赖遍历/合并顺序）
                var merged = svc.MergeExecutors(aggLatest(svc, entries));
                var mz = merged.Single(x => x.Name == "张三");
                AssertEx.Equal(3, mz.ActionCount, "张三两台机 2+1 条执行记录");
                AssertEx.Equal(time1Text, mz.FirstActionText, "最早执行时间应取较早归档的时间");
                AssertEx.Equal(time2Text, mz.LastActionText, "最近执行时间应取较晚归档的时间（旧实现会停留在先合并归档的时间）");
                AssertEx.True(string.CompareOrdinal(mz.FirstActionText, mz.LastActionText) < 0, "首末时间应为时间序");
                var ml = merged.Single(x => x.Name == "李四");
                AssertEx.Equal(1, ml.ActionCount, "李四的复核只计入发生归档");
            }
        }

        private static List<ArchiveStatsEntry> aggLatest(ArchiveStatisticsService svc, List<ArchiveStatsEntry> entries)
        {
            return svc.Aggregate(entries, true).LatestPerTask;
        }

        private static void Stats_MissingMachine_Identity()
        {
            var a = new ArchiveStatsEntry
            {
                TaskNo = "T-1", ExporterUserId = "u1", MachineName = ArchiveStatsRules.NoMachine,
                FilePath = @"C:\\archives\\a.fclogx", IntegrityOk = true, Parsed = true
            };
            var b = new ArchiveStatsEntry
            {
                TaskNo = "T-1", ExporterUserId = "u1", MachineName = ArchiveStatsRules.NoMachine,
                FilePath = @"C:\\archives\\b.fclogx", IntegrityOk = true, Parsed = true
            };
            AssertEx.True(a.DedupKey != b.DedupKey, "机台标识缺失时不同归档不得因任务编号/导出人相同而去重");
            AssertEx.True(ArchiveStatsRules.MachineIdentity(a) != ArchiveStatsRules.MachineIdentity(b),
                "机台标识缺失时不同归档必须保持独立身份");
            a.MachineIdentity = ArchiveStatsRules.MachineIdentity(a);
            b.MachineIdentity = ArchiveStatsRules.MachineIdentity(b);
            var svc = new ArchiveStatisticsService(null, null);
            var aggregate = svc.Aggregate(new List<ArchiveStatsEntry> { a, b }, true);
            AssertEx.Equal(2, aggregate.Counted.Count, "无法识别机台身份时逐份归档计数");
            AssertEx.Equal(2, aggregate.LatestPerTask.Count, "机台身份缺失时人员事件也必须按归档隔离");
            var c1 = new ArchiveStatsEntry
            {
                TaskNo = "T-2", MachineName = "机台A", FilePath = @"C:\\archives\\c.fclogx",
                IntegrityOk = true, Parsed = true
            };
            var c2 = new ArchiveStatsEntry
            {
                TaskNo = "T-2", MachineName = "机台A", FilePath = @"C:\\archives\\d.fclogx",
                IntegrityOk = true, Parsed = true
            };
            AssertEx.True(c1.DedupKey != c2.DedupKey, "导出人身份也缺失时不能猜测性合并版本");
            c1.MachineIdentity = ArchiveStatsRules.MachineIdentity(c1);
            c2.MachineIdentity = ArchiveStatsRules.MachineIdentity(c2);
            var withMissingExporter = svc.Aggregate(new List<ArchiveStatsEntry> { c1, c2 }, true);
            AssertEx.Equal(2, withMissingExporter.Counted.Count, "导出人无法识别时两份归档都保留");
            AssertEx.Equal(1, withMissingExporter.LatestPerTask.Count, "人员事件仍按可识别的机台任务身份去重");
            AssertEx.Equal(0, aggregate.ExcludedByDedup.Count);
        }

        private static void Stats_MergeExecutors_WithoutMembersPayload()
        {
            var entry = new ArchiveStatsEntry
            {
                HasMemberPayload = false,
                Executors = new List<ArchiveStatsExecutor>
                {
                    new ArchiveStatsExecutor
                    {
                        Name = "张三", EmployeeNo = "E8001", ActionCount = 2,
                        FirstActionText = "2026-12-31 09:00:00",
                        LastActionText = "2026-12-31 09:10:00"
                    }
                }
            };
            var merged = new ArchiveStatisticsService(null, null).MergeExecutors(new[] { entry });
            AssertEx.Equal(1, merged.Count, "members.json 是可选载荷，不能阻断 history 中已识别的执行人");
            AssertEx.Equal("张三", merged[0].Name);
            AssertEx.Equal(2, merged[0].ActionCount);
        }

        private static void MachineHealth_CrossTaskProject()
        {
            var aggregate = new ArchiveStatsAggregate();
            aggregate.LatestPerTask = new List<ArchiveStatsEntry>
            {
                new ArchiveStatsEntry
                {
                    TaskNo = "T-001", TaskName = "换型调试", ProjectName = "项目甲", MachineName = "机台 A",
                    ActiveItems = 3, Completed = 2, NotCompleted = 1, ExportTimeText = "2026-12-30 10:00"
                },
                new ArchiveStatsEntry
                {
                    TaskNo = "T-102", TaskName = "软件升级", ProjectName = "项目乙", MachineName = " 机台 a ",
                    ActiveItems = 4, Completed = 4, IssueCount = 2, OpenIssueCount = 1,
                    UpdateCount = 1, ExportTimeText = "2026-12-31 09:00",
                    Issues = new List<ReportIssueRow>
                    {
                        new ReportIssueRow { Title = "通讯中断", IsClosed = false },
                        new ReportIssueRow { Title = "参数丢失", IsClosed = true }
                    },
                    Updates = new List<ReportUpdateRow>
                    {
                        new ReportUpdateRow { TimeText = "2026-12-31 08:30:00", SoftwareName = "PLC程序", VersionText = "V2.3" }
                    }
                },
                new ArchiveStatsEntry
                {
                    TaskNo = "T-003", TaskName = "另一台设备", ProjectName = "项目甲", MachineName = "机台 B",
                    ActiveItems = 2, Completed = 2, ExportTimeText = "2026-12-31 08:00"
                },
                new ArchiveStatsEntry
                {
                    TaskNo = "T-004", TaskName = "未填写机台", ProjectName = "项目丙", MachineName = ArchiveStatsRules.NoMachine,
                    ActiveItems = 5, Completed = 5
                }
            };
            // Counted 中的历史版本不应再次参与机台体检；构建器只读取 LatestPerTask。
            aggregate.Counted = new List<ArchiveStatsEntry>
            {
                new ArchiveStatsEntry { TaskNo = "T-001", MachineName = "机台 A", ActiveItems = 99, Completed = 99 }
            };

            var rows = new MachineHealthReportService().Build(aggregate);
            AssertEx.Equal(2, rows.Count, "同一机台跨任务/项目合并；缺少机台名称的归档不猜测归属");
            var machineA = rows.First(x => string.Equals(x.MachineName, "机台 A", StringComparison.OrdinalIgnoreCase));
            AssertEx.Equal(2, machineA.TaskCount, "同一物理机台的两个任务都应纳入");
            AssertEx.Equal(7, machineA.ActiveItems, "只累计最新任务归档视图（3 + 4），不使用 Counted 历史集合");
            AssertEx.Equal(6, machineA.Completed);
            AssertEx.Equal(1, machineA.NotCompleted);
            AssertEx.Equal(1, machineA.OpenIssueCount, "问题数按实际追踪明细计算，不直接沿用归档计数字段");
            AssertEx.Equal(1, machineA.UpdateCount);
            AssertEx.Equal("需处理", machineA.HealthStatus, "未关闭问题应将机台提升为需处理");
            AssertEx.True(machineA.ProjectsText.Contains("项目甲") && machineA.ProjectsText.Contains("项目乙"),
                "跨项目归档应合并展示涉及项目");
            AssertEx.Equal(1, rows.First(x => x.MachineName == "机台 B").TaskCount);
        }

        private static void MachineHealth_XlsxExport()
        {
            string path = Path.Combine(Path.GetTempPath(), "FieldLog_MachineHealth_" + Guid.NewGuid().ToString("N") + ".xlsx");
            try
            {
                var aggregate = new ArchiveStatsAggregate();
                aggregate.LatestPerTask.Add(new ArchiveStatsEntry
                {
                    FileName = "machine_a.fclogx", FilePath = @"C:\\archives\\machine_a.fclogx",
                    TaskNo = "T-200", TaskName = "机台调试", ProjectName = "项目甲", MachineName = "机台 A",
                    ExportTimeText = "2026-12-31 10:00", IntegrityOk = true, IntegrityText = "通过",
                    SignatureText = "未提供", ActiveItems = 2, Completed = 2, UpdateCount = 1
                });
                aggregate.LatestPerTask.Add(new ArchiveStatsEntry
                {
                    FileName = "no_machine.fclogx", FilePath = @"C:\\archives\\no_machine.fclogx",
                    TaskNo = "T-201", TaskName = "机台信息缺失", MachineName = ArchiveStatsRules.NoMachine,
                    IntegrityOk = true, IntegrityText = "通过", SignatureText = "未提供"
                });
                var summary = new MachineHealthReportService().Build(aggregate);
                new MachineHealthReportService().ExportXlsx(aggregate, summary, path, "2026-12-31 12:00");

                AssertEx.True(File.Exists(path), "XLSX 文件应生成");
                using (var wb = new XLWorkbook(path))
                {
                    AssertEx.True(wb.Worksheets.Any(x => x.Name == "机台体检汇总"));
                    AssertEx.True(wb.Worksheets.Any(x => x.Name == "来源归档明细"));
                    AssertEx.True(wb.Worksheets.Any(x => x.Name == "未纳入体检的归档"));
                    AssertEx.True(wb.Worksheets.Any(x => x.Name == "统计口径"));
                    AssertEx.Equal("机台 A", wb.Worksheet("机台体检汇总").Cell(2, 1).GetString());
                    AssertEx.Equal("T-200", wb.Worksheet("来源归档明细").Cell(2, 3).GetString());
                    AssertEx.Equal("no_machine.fclogx", wb.Worksheet("未纳入体检的归档").Cell(2, 1).GetString());
                    AssertEx.True(wb.Worksheet("未纳入体检的归档").Cell(2, 6).GetString().Contains("缺少设备"));
                }
            }
            finally
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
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

            // 去重键：同任务+同机台+同导出人 → 同键；机台不同 → 不同键（不得按任务编号误合并）；未识别任务编号 → 按文件隔离
            var a = new ArchiveStatsEntry { TaskNo = "T-1", ExporterUserId = "u1", MachineName = "机台A" };
            var b = new ArchiveStatsEntry { TaskNo = "T-1", ExporterUserId = "u1", MachineName = "机台A" };
            AssertEx.Equal(a.DedupKey, b.DedupKey);
            var c = new ArchiveStatsEntry { TaskNo = "T-1", ExporterUserId = "u2", MachineName = "机台A" };
            AssertEx.True(a.DedupKey != c.DedupKey, "不同导出人不得合并");
            var c2 = new ArchiveStatsEntry { TaskNo = "T-1", ExporterUserId = "u1", MachineName = "机台B" };
            AssertEx.True(a.DedupKey != c2.DedupKey, "同任务编号不同机台不得合并");
            var d1 = new ArchiveStatsEntry { TaskNo = null, FilePath = @"C:\a.fclogx" };
            var d2 = new ArchiveStatsEntry { TaskNo = null, FilePath = @"C:\b.fclogx" };
            AssertEx.True(d1.DedupKey != d2.DedupKey, "任务编号未识别时按文件隔离");
            // 无工号人员：仅按姓名（不与其他来源合并）
            AssertEx.Equal("张三|E1", ArchiveStatsRules.PersonKey("张三", "E1"));
            AssertEx.Equal("张三", ArchiveStatsRules.PersonKey("张三", ""));

            // 签名分层：已携带签名但未通过完整验证 → 风险层；未提供/有效 → 正常统计层
            AssertEx.True(ArchiveStatsRules.IsSignatureRisk(ArchiveSignatureStatus.Invalid), "签名无效 → 风险");
            AssertEx.True(ArchiveStatsRules.IsSignatureRisk(ArchiveSignatureStatus.Untrusted), "证书不受信任 → 风险");
            AssertEx.True(ArchiveStatsRules.IsSignatureRisk(ArchiveSignatureStatus.Expired), "证书过期 → 风险");
            AssertEx.True(ArchiveStatsRules.IsSignatureRisk(ArchiveSignatureStatus.Error), "验证失败 → 风险");
            AssertEx.False(ArchiveStatsRules.IsSignatureRisk(ArchiveSignatureStatus.NotProvided), "未提供签名 → 正常统计（当前产品口径）");
            AssertEx.False(ArchiveStatsRules.IsSignatureRisk(ArchiveSignatureStatus.Valid), "签名有效 → 正常统计");
            AssertEx.False(ArchiveStatsRules.IsSignatureRisk(null), "状态未知按未提供处理");
        }
    }
}
