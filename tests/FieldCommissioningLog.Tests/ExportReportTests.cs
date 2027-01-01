using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;
using PdfSharp.Pdf.IO;

namespace FieldCommissioningLog.Tests
{
    public static class ExportReportTests
    {
        private const string OnePixelPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

        private sealed class RichData
        {
            public User U1;
            public User U2;
            public string Sid1;
            public string Sid2;
            public string TaskId;
            public List<TaskItem> Items;
            public TaskItem Manual;
            public IssueRecord Issue;
            public List<Attachment> Attachments;
        }

        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("PDF 报告：完整内容（任务/批次/人员/条目/历史/复核/更新/问题/附件/标记/归档）与 SHA-256", Report_Export_Full));
            list.Add(new KeyValuePair<string, Action>("PDF 报告：顶部统计与下方明细同一口径（状态分类、总数、撤销条目）", Report_StatsConsistency));
            list.Add(new KeyValuePair<string, Action>("PDF 报告：重复导出文件名唯一、导出记录与归档编号入库", Report_ReExportUnique));
            list.Add(new KeyValuePair<string, Action>("PDF 报告：多来源时间异常（导入/事件/复核/更新/问题登记/问题处理/本次导出）统计严格等于明细行数", Report_AnomalyStats_MultiSource));
            list.Add(new KeyValuePair<string, Action>("PDF 发布状态机：移动失败清理临时文件与待完成记录，可再次导出", Report_Publish_MoveFailure_CleansUp));
            list.Add(new KeyValuePair<string, Action>("PDF 发布状态机：待完成记录写入失败、最终提交失败均完整补偿", Report_Publish_DbFailure_Compensates));
            list.Add(new KeyValuePair<string, Action>("PDF 发布状态机：进程中断后的启动恢复（待完成/不一致/缺失/孤儿/幂等）", Report_Publish_Recovery));
            list.Add(new KeyValuePair<string, Action>("报告预览与签名：数据快照摘要稳定、业务数据变化检测、旧摘要签署被拒绝", Report_Preview_SnapshotChangeDetection));
            list.Add(new KeyValuePair<string, Action>("报告签名：用户绑定、报告版本递增、签名记录不覆盖旧记录、签名嵌入 PDF 与归档一致", Report_Signature_RecordsAndArchive));
        }

        private static RichData BuildRich(TestEnv env)
        {
            var r = new RichData();
            var u1 = env.NewUserAndLogin("张三", "E6001", "工程部", "调试工程师");
            var u2 = env.NewUserAndLogin("李四", "E6002", "质量部", "检验员");
            r.U1 = u1.user; r.Sid1 = u1.sessionId;
            r.U2 = u2.user; r.Sid2 = u2.sessionId;

            r.TaskId = TestData.CreateTask(env, r.U1, r.Sid1, "SC-9001", "换型调试任务", "V1",
                TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"),
                TestData.RowSpec("SW-002", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工"),
                TestData.RowSpec("SW-003", "检查安全回路", "急停有效", "否", "", "硬件", "电工"));
            r.Items = env.S.Tasks.ListItems(r.TaskId);
            var i1 = r.Items[0];
            var i2 = r.Items[1];
            var i3 = r.Items[2];

            env.Clock.Advance(TimeSpan.FromMinutes(1));
            env.S.Execution.SetStatus(r.U1, r.Sid1, i1.TaskItemId, ItemStatus.NotCompleted, "等待电源", false);
            env.Clock.Advance(TimeSpan.FromMinutes(2));
            env.S.Execution.SetStatus(r.U1, r.Sid1, i1.TaskItemId, ItemStatus.Completed, "补做完成", false);
            env.Clock.Advance(TimeSpan.FromMinutes(2));
            env.S.Execution.SetStatus(r.U2, r.Sid2, i2.TaskItemId, ItemStatus.Abnormal, "PLC 通信超时", false);
            env.Clock.Advance(TimeSpan.FromMinutes(2));
            env.S.Execution.SetStatus(r.U1, r.Sid1, i3.TaskItemId, ItemStatus.NotApplicable, "", false);
            env.Clock.Advance(TimeSpan.FromMinutes(2));
            env.S.Execution.SetStatus(r.U2, r.Sid2, i2.TaskItemId, ItemStatus.Completed, "处理后复测完成（补录）", true);

            env.S.Execution.AddReview(r.U2, r.Sid2, i1.TaskItemId, ReviewResults.Pass, "复核通过", false);

            r.Manual = env.S.Execution.AddManualItem(r.U1, r.Sid1, r.TaskId, "现场新增：检查接地", "安全", "电工", "<=4Ω", true, "", "现场发现清单遗漏");
            env.S.Execution.UpdateItem(r.U1, r.Sid1, r.Manual.TaskItemId, new ItemEditFields
            {
                CheckCode = r.Manual.CheckCode, ItemName = "现场新增：检查接地电阻", Category = "安全", Post = "电工",
                CheckStandard = "<=4Ω", IsRequired = true, SortOrder = r.Manual.SortOrder, DefaultRemark = ""
            }, "补充标准");

            string srcFile = Path.Combine(env.Root, "vision_v2.1.exe");
            File.WriteAllText(srcFile, "fake update content");
            env.S.Updates.Add(r.U1, r.Sid1, r.TaskId, new SoftwareUpdate
            {
                SoftwareName = "视觉检测软件", OldVersion = "2.0", NewVersion = "2.1", UpdateContent = "升级检测模块",
                OldProductModel = "M100", NewProductModel = "M200", InstallPath = @"D:\Vision", BackupPath = @"D:\Vision\Backup_2.0",
                Result = "验证通过", Remark = "已复核"
            }, srcFile);

            r.Issue = env.S.Issues.CreateIssue(r.U2, r.Sid2, r.TaskId, i2.TaskItemId, "PLC 通讯偶发超时", "连续采集 3 次出现超时", "王工");
            env.S.Issues.AddProcess(r.U1, r.Sid1, r.Issue.IssueId, "更换网线并调整心跳参数");
            string png = Path.Combine(env.Root, "photo.png");
            File.WriteAllBytes(png, Convert.FromBase64String(OnePixelPngBase64));
            string logf = Path.Combine(env.Root, "plc.log");
            File.WriteAllText(logf, "line1\nline2\nline3");
            r.Attachments = new List<Attachment>();
            r.Attachments.Add(env.S.Attachments.AddAttachment(r.U1, r.Sid1, r.TaskId, png, i2.TaskItemId, null, r.Issue.IssueId, "现场照片"));
            r.Attachments.Add(env.S.Attachments.AddAttachment(r.U1, r.Sid1, r.TaskId, logf, i2.TaskItemId, null, null, "PLC 日志"));
            env.S.Issues.AddRetest(r.U1, r.Sid1, r.Issue.IssueId, "李四", "通过", "连续运行 30 分钟无超时");
            env.S.Issues.CloseIssue(r.U2, r.Sid2, r.Issue.IssueId, "问题关闭");

            // 时间回拨：之后的事件标记“时间异常”，不阻断
            env.Clock.UtcNow = env.Clock.UtcNow.AddHours(-2);
            env.S.Execution.SetStatus(r.U1, r.Sid1, i3.TaskItemId, ItemStatus.NotApplicable, "回拨期间记录", false);
            // 恢复正常时间
            env.Clock.UtcNow = env.Clock.UtcNow.AddHours(4);
            return r;
        }

        private static void Report_Export_Full()
        {
            using (var env = new TestEnv())
            {
                var r = BuildRich(env);
                string pdfPath;
                var exp = env.S.Reports.Export(r.TaskId, r.U1, "ARC-2026-001", r.Sid1, out pdfPath);

                AssertEx.True(File.Exists(pdfPath), "PDF 应生成");
                AssertEx.True(pdfPath.StartsWith(env.S.Paths.ReportsDir), "PDF 应位于 FieldLog_Data/Reports");
                AssertEx.True(exp.FileName.EndsWith(".pdf"));
                AssertEx.Equal(64, exp.PdfSha256.Length);
                AssertEx.Equal(exp.PdfSha256, Sha256Helper.ComputeFile(pdfPath), "记录 SHA-256 应等于文件实际 SHA-256");
                AssertEx.True(exp.ContentSha256.Length == 64, "报告内容 SHA-256 应为 64 位");
                AssertEx.Equal(new FileInfo(pdfPath).Length, exp.FileSize);

                string sidecar = pdfPath + ".sha256";
                AssertEx.True(File.Exists(sidecar), "应生成 .sha256 校验文件");
                string sidecarText = File.ReadAllText(sidecar);
                AssertEx.Contains(exp.PdfSha256, sidecarText);
                AssertEx.Contains(exp.FileName, sidecarText);

                var task = env.S.Tasks.GetTask(r.TaskId);
                AssertEx.Equal("ARC-2026-001", task.ArchiveNo, "归档编号应写入任务");
                AssertEx.True(task.IsArchived);

                var exports = env.S.Tasks.ListExports(r.TaskId);
                AssertEx.Equal(1, exports.Count);
                AssertEx.Equal(exp.ExportId, exports[0].ExportId);
                AssertEx.Equal(exp.PdfSha256, exports[0].PdfSha256);
                AssertEx.Equal("ARC-2026-001", exports[0].ArchiveNo);

                using (var pdf = PdfReader.Open(pdfPath, PdfDocumentOpenMode.Import))
                {
                    AssertEx.True(pdf.PageCount >= 2, "完整报告应为多页，实际 " + pdf.PageCount + " 页");
                }

                // 报告数据快照（与导出同一套取数逻辑）
                var data = env.S.Reports.BuildData(r.TaskId, r.U1, "ARC-2026-001", env.S.Time.PeekNow(), exp.ExportId);
                AssertEx.Equal(1, data.Batches.Count);
                AssertEx.True(data.Participants.Count >= 2, "参与人员应包含两名用户");
                AssertEx.True(data.Participants.Any(p => p.Name == "张三" && p.EmployeeNo == "E6001"));
                AssertEx.True(data.Participants.Any(p => p.Name == "李四" && p.EmployeeNo == "E6002"));
                AssertEx.True(data.Sessions.Count >= 2, "应包含参与人员的会话记录");
                AssertEx.Equal(4, data.Items.Count, "条目=3 条 Excel + 1 条手动新增");
                AssertEx.True(data.Items.Any(i => i.CheckCode == "MAN-001" && i.SourceText.Contains("手动")));
                // 状态按账号独立：导出人 U1 未记录 SW-002；由 U2 完成/补录的记录只出现在 U2 本人的报告
                AssertEx.True(data.Items.Any(i => i.CheckCode == "SW-002" && i.StatusText == "未记录"), "U1 未记录 SW-002，不应显示 U2 的完成状态");
                var dataU2 = env.S.Reports.BuildData(r.TaskId, r.U2, "ARC-2026-001", env.S.Time.PeekNow(), exp.ExportId);
                AssertEx.True(dataU2.Items.Any(i => i.CheckCode == "SW-002" && i.StatusText == "完成"), "U2 本人的 SW-002 经补录完成后状态应为 完成");
                AssertEx.Equal(1, data.Reviews.Count);
                AssertEx.Equal("通过", data.Reviews[0].ResultText);
                AssertEx.Equal(1, data.Updates.Count);
                AssertEx.Equal("视觉检测软件", data.Updates[0].SoftwareName);
                AssertEx.Contains("2.0 → 2.1", data.Updates[0].VersionText);
                AssertEx.Equal("M200", data.Updates[0].ModelText, "软件更新只展示单一产品型号，不再显示原/新对比");
                AssertEx.Equal(1, data.Issues.Count);
                AssertEx.True(data.Issues[0].IsClosed);
                AssertEx.Equal(5, data.Issues[0].Logs.Count, "问题日志应覆盖 发现/处理/附件/复测/关闭");
                AssertEx.Equal(2, data.Attachments.Count);
                AssertEx.Equal(0, data.Stats.AttachmentMissingCount);
                AssertEx.True(data.Attachments.Any(a => a.IsImage && a.Exists));

                // 补录、时间异常标记
                AssertEx.True(data.BackfillLines.Any(l => l.Contains("补录")), "应列出补录标记");
                AssertEx.True(data.AnomalyLines.Any(l => l.Contains("时间异常") || l.Contains("回拨") || l.Contains("本次导出")), "应列出时间异常");
                AssertEx.True(data.Events.Any(e => e.IsTimeAnomaly && e.FlagsText.Contains("时间异常")), "异常事件应带标记");
                AssertEx.True(data.Events.Any(e => e.IsBackfill && e.FlagsText.Contains("补录")), "补录事件应带标记");
                AssertEx.True(data.Events.Any(e => e.ChangeText.Contains("检查项目: 现场新增：检查接地 → 现场新增：检查接地电阻")), "变更历史应含修改旧值→新值");

                // 保留一份报告样本供外部（Python/pdfplumber）核对中文与页码
                try
                {
                    string keep = Path.Combine(Path.GetTempPath(), "FieldLog_Tests_Report_Sample.pdf");
                    File.Copy(pdfPath, keep, true);
                }
                catch { }
            }
        }

        private static void Report_StatsConsistency()
        {
            using (var env = new TestEnv())
            {
                var r = BuildRich(env);
                var data = env.S.Reports.BuildData(r.TaskId, r.U1, "ARC-STAT", env.S.Time.PeekNow(), Guid.NewGuid().ToString("D"));
                var s = data.Stats;

                AssertEx.Equal(data.Items.Count, s.TotalItems, "顶部总条目数应等于明细行数");
                AssertEx.Equal(data.Items.Count(i => i.IsActive), s.ActiveItems);
                AssertEx.Equal(data.Items.Count(i => !i.IsActive), s.InactiveItems);
                AssertEx.Equal(s.ActiveItems, s.ActiveCompleted + s.ActiveNotCompleted + s.ActiveAbnormal + s.ActiveNotApplicable + s.ActiveNotRecorded,
                    "状态分类之和必须等于有效条目数");
                AssertEx.Equal(data.Items.Count(i => i.IsActive && i.StatusText == "完成"), s.ActiveCompleted);
                AssertEx.Equal(data.Items.Count(i => i.IsActive && i.StatusText == "未完成"), s.ActiveNotCompleted);
                AssertEx.Equal(data.Items.Count(i => i.IsActive && i.StatusText == "异常"), s.ActiveAbnormal);
                AssertEx.Equal(data.Items.Count(i => i.IsActive && i.StatusText == "不适用"), s.ActiveNotApplicable);
                AssertEx.Equal(data.Items.Count(i => i.IsActive && i.StatusText == "未记录"), s.ActiveNotRecorded);
                AssertEx.Equal(data.Events.Count, s.EventCount);
                AssertEx.Equal(data.Reviews.Count, s.ReviewCount);
                AssertEx.Equal(data.Reviews.Count(x => x.ResultText == "通过"), s.ReviewPass);
                AssertEx.Equal(data.Reviews.Count(x => x.ResultText == "不通过"), s.ReviewFail);
                AssertEx.Equal(data.Updates.Count, s.UpdateCount);
                AssertEx.Equal(data.Issues.Count, s.IssueCount);
                AssertEx.Equal(data.Issues.Count(i => !i.IsClosed), s.OpenIssueCount);
                AssertEx.Equal(data.Attachments.Count, s.AttachmentCount);
                AssertEx.Equal(data.Attachments.Count(a => !a.Exists), s.AttachmentMissingCount);
                AssertEx.Equal(data.Events.Count(e => e.IsBackfill) + data.Reviews.Count(x => x.FlagsText.Contains("补录")), s.BackfillCount);
            }
        }

        private static void Report_ReExportUnique()
        {
            using (var env = new TestEnv())
            {
                var r = BuildRich(env);
                string p1, p2;
                var e1 = env.S.Reports.Export(r.TaskId, r.U1, "ARC-001", r.Sid1, out p1);
                var e2 = env.S.Reports.Export(r.TaskId, r.U2, "ARC-001", r.Sid2, out p2);
                AssertEx.NotEqual(p1, p2, "重复导出不得覆盖已有报告");
                AssertEx.NotEqual(e1.ExportId, e2.ExportId);
                AssertEx.NotEqual(e1.PdfSha256, e2.PdfSha256);
                AssertEx.Equal(2, env.S.Tasks.ListExports(r.TaskId).Count);
                AssertEx.True(File.Exists(p1) && File.Exists(p2));
                AssertEx.True(File.Exists(p1 + ".sha256") && File.Exists(p2 + ".sha256"));
                // 导出后校验：重新计算仍与记录一致
                AssertEx.Equal(e1.PdfSha256, Sha256Helper.ComputeFile(p1));
                AssertEx.Equal(e2.PdfSha256, Sha256Helper.ComputeFile(p2));
            }
        }

        /// <summary>§3.1：多来源同时异常时，顶部 AnomalyCount 必须严格等于 PDF 异常明细行数。</summary>
        private static void Report_AnomalyStats_MultiSource()
        {
            using (var env = new TestEnv())
            {
                var u = env.NewUserAndLogin("张三", "E6011", "工程部", "调试工程师");
                string taskId = TestData.CreateTask(env, u.user, u.sessionId, "SC-9101", "多来源异常统计", "V1",
                    TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"),
                    TestData.RowSpec("SW-002", "确认 PLC 通讯", "无报警", "是", "", "软件", "电工"));
                var items = env.S.Tasks.ListItems(taskId);
                var i1 = items[0];
                var i2 = items[1];

                // 回拨 2 小时：之后所有带 CaptureForWrite 的写入都标记“时间异常”
                env.Clock.UtcNow = env.Clock.UtcNow.AddHours(-2);

                string f2 = Path.Combine(env.Root, "append_anomaly.xlsx");
                TestExcelFactory.WriteStandardTemplate(f2, "SC-9101", "多来源异常统计", "V2", new[]
                {
                    new[] { "SW-001", "电工", "软件", "确认软件版本", "与清单一致", "是", "1", "" },
                    new[] { "SW-003", "电工", "软件", "新增检查项", "符合", "是", "2", "" }
                });
                var p2 = env.S.ExcelImport.ParseFile(f2);
                env.S.ExcelImport.Analyze(p2, env.S.Tasks.ListItems(taskId).Where(x => x.IsActive).ToList(), ImportModes.AppendImport);
                var ir = env.S.Import.Commit(p2, new ImportOptions { Mode = ImportModes.AppendImport, AppendConflictsAsNew = false }, u.user, u.sessionId, taskId);
                AssertEx.True(ir.AddedCount >= 1, "应新增导入批次");
                env.Clock.Advance(TimeSpan.FromMinutes(1));

                env.S.Execution.SetStatus(u.user, u.sessionId, i1.TaskItemId, ItemStatus.Completed, "回拨期间完成", false);
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Execution.AddReview(u.user, u.sessionId, i1.TaskItemId, ReviewResults.Pass, "回拨期间复核", false);
                env.Clock.Advance(TimeSpan.FromMinutes(1));

                string src = Path.Combine(env.Root, "plc_v2.bin");
                File.WriteAllText(src, "firmware");
                env.S.Updates.Add(u.user, u.sessionId, taskId, new SoftwareUpdate
                {
                    SoftwareName = "PLC 程序", OldVersion = "1.0", NewVersion = "2.0", UpdateContent = "升级",
                    Result = "成功", Remark = ""
                }, src);
                env.Clock.Advance(TimeSpan.FromMinutes(1));

                var issue = env.S.Issues.CreateIssue(u.user, u.sessionId, taskId, i2.TaskItemId, "回拨期间登记的问题", "描述", "张三");
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Issues.AddProcess(u.user, u.sessionId, issue.IssueId, "回拨期间处理");
                env.Clock.Advance(TimeSpan.FromMinutes(1));

                string pdfPath;
                var exp = env.S.Reports.Export(taskId, u.user, "ARC-ANOM", u.sessionId, out pdfPath);
                AssertEx.True(exp.IsTimeAnomaly, "本次导出应标记时间异常");

                // 与导出时相同的时钟状态（仍处于回拨窗口 → 本次导出本身也标记时间异常）
                var creditNow = env.S.Time.PeekNow();
                creditNow.IsAnomaly = true;
                var data = env.S.Reports.BuildData(taskId, u.user, "ARC-ANOM", creditNow, Guid.NewGuid().ToString("D"));
                string[] sources = { "导入批次", "条目事件", "复核记录", "软件更新", "问题登记", "问题处理", "本次导出" };
                foreach (var s in sources)
                {
                    AssertEx.True(data.AnomalyLines.Any(l => l.StartsWith(s)), "异常明细缺少来源：" + s);
                }
                AssertEx.True(data.AnomalyLines.All(l => l != "未检测到时间异常事件。"), "有异常时不得出现无异常占位行");
                int detailCount = data.AnomalyLines.Count;
                AssertEx.True(detailCount >= 7, "七个来源应至少 7 行明细，实际 " + detailCount);
                AssertEx.Equal(detailCount, data.Stats.AnomalyCount, "顶部异常统计必须等于明细行数");

                // 各来源与结构化明细逐项一致（不是只加总某一类）
                AssertEx.Equal(data.Batches.Count(b => b.IsTimeAnomaly), data.AnomalyLines.Count(l => l.StartsWith("导入批次")));
                AssertEx.Equal(data.Events.Count(e => e.IsTimeAnomaly), data.AnomalyLines.Count(l => l.StartsWith("条目事件")));
                AssertEx.Equal(data.Reviews.Count(x => x.FlagsText.Contains("时间异常")), data.AnomalyLines.Count(l => l.StartsWith("复核记录")));
                AssertEx.Equal(data.Updates.Count(x => x.IsTimeAnomaly), data.AnomalyLines.Count(l => l.StartsWith("软件更新")));
                AssertEx.Equal(1, data.AnomalyLines.Count(l => l.StartsWith("问题登记")));
                AssertEx.True(data.AnomalyLines.Count(l => l.StartsWith("问题处理")) >= 2, "问题发现与处理日志均应列为异常明细");
                AssertEx.Equal(data.Issues.SelectMany(x => x.Logs).Count(l => l.FlagsText.Contains("时间异常")),
                    data.AnomalyLines.Count(l => l.StartsWith("问题处理")), "问题处理明细行数应等于带时间异常标记的问题日志数");
                AssertEx.Equal(1, data.AnomalyLines.Count(l => l.StartsWith("本次导出")));

                // 无异常时：统计为 0，仅一行占位说明
                using (var env2 = new TestEnv())
                {
                    var u2 = env2.NewUserAndLogin("李四", "E6012", "工程部", "调试工程师");
                    string tid = TestData.CreateTask(env2, u2.user, u2.sessionId, "SC-9102", "无异常任务", "V1",
                        TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"));
                    var d2 = env2.S.Reports.BuildData(tid, u2.user, "", env2.S.Time.PeekNow(), Guid.NewGuid().ToString("D"));
                    AssertEx.Equal(0, d2.Stats.AnomalyCount, "无异常时统计应为 0");
                    AssertEx.Equal(1, d2.AnomalyLines.Count, "无异常时仅保留一行占位说明");
                    AssertEx.Equal("未检测到时间异常事件。", d2.AnomalyLines[0]);
                }
            }
        }

        /// <summary>§3.3：目标路径被占用导致移动失败：清理临时文件与待完成记录，不留半成品。</summary>
        private static void Report_Publish_MoveFailure_CleansUp()
        {
            using (var env = new TestEnv())
            {
                var u = env.NewUserAndLogin("张三", "E6021", "工程部", "调试工程师");
                string taskId = TestData.CreateTask(env, u.user, u.sessionId, "SC-9111", "移动失败测试", "V1",
                    TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"));
                string dir = env.S.Paths.ReportsDir;
                Directory.CreateDirectory(dir);
                // 用同名目录占住正式路径，使 File.Move 必然失败（模拟目标文件被占用/权限不足）
                string blocker = Path.Combine(dir, "SC-9111_" + env.Clock.UtcNow.ToLocalTime().ToString("yyyyMMdd_HHmmss") + "_完整报告.pdf");
                Directory.CreateDirectory(blocker);

                string pdfPath = null;
                bool threw = false;
                try { env.S.Reports.Export(taskId, u.user, "", u.sessionId, out pdfPath); }
                catch (IOException ex) { threw = ex.Message.Contains("发布失败"); }
                AssertEx.True(threw, "移动失败应抛出带“发布失败”说明的 IO 异常");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.tmp").Length, "失败后不得残留临时 PDF");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.pdf").Length, "失败后不得残留半成品 PDF");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.sha256").Length, "失败后不得残留校验文件");
                AssertEx.Equal(0, env.S.Tasks.ListExports(taskId).Count, "失败后不得出现导出记录");
                AssertEx.Equal(0L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM report_exports;")), "待完成记录应被清理");
                AssertEx.Equal(0L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'ExportPdf';")), "失败不得写导出成功审计");

                Directory.Delete(blocker);
                var exp = env.S.Reports.Export(taskId, u.user, "", u.sessionId, out pdfPath);
                AssertEx.Equal(ReportExportRepository.StatusDone, exp.Status);
                AssertEx.True(File.Exists(pdfPath), "解除占用后应能正常导出");
                AssertEx.Equal(exp.PdfSha256, Sha256Helper.ComputeFile(pdfPath));
                AssertEx.Equal(1, env.S.Tasks.ListExports(taskId).Count);
            }
        }

        /// <summary>§3.3：数据库提交失败（待完成记录写入失败、最终标记完成事务失败）均完整补偿。</summary>
        private static void Report_Publish_DbFailure_Compensates()
        {
            using (var env = new TestEnv())
            {
                var u = env.NewUserAndLogin("张三", "E6022", "工程部", "调试工程师");
                string taskId = TestData.CreateTask(env, u.user, u.sessionId, "SC-9121", "数据库失败补偿测试", "V1",
                    TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"));
                string dir = env.S.Paths.ReportsDir;
                Directory.CreateDirectory(dir);

                // ① 待完成记录写入失败：临时 PDF 已渲染，INSERT 被触发器拒绝
                env.S.Db.Write((c, t) => Sql.Exec(c, t,
                    "CREATE TRIGGER trg_fail_pending_insert BEFORE INSERT ON report_exports BEGIN SELECT RAISE(ABORT, 'simulated insert failure'); END;"));
                bool threw = false;
                string pdfPath = null;
                try { env.S.Reports.Export(taskId, u.user, "", u.sessionId, out pdfPath); }
                catch (Exception) { threw = true; }
                AssertEx.True(threw, "待完成记录写入失败应向上抛出");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.tmp").Length, "写入数据库失败后临时 PDF 应清理");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.pdf").Length, "待完成记录写入失败不得留在正式路径");
                AssertEx.Equal(0, env.S.Tasks.ListExports(taskId).Count);
                env.S.Db.Write((c, t) => Sql.Exec(c, t, "DROP TRIGGER trg_fail_pending_insert;"));

                // ② 文件已移动到正式路径，但最终“标记完成”事务失败
                env.S.Db.Write((c, t) => Sql.Exec(c, t,
                    "CREATE TRIGGER trg_fail_done BEFORE UPDATE OF status ON report_exports WHEN NEW.status = 'done' BEGIN SELECT RAISE(ABORT, 'simulated finalize failure'); END;"));
                threw = false;
                try { env.S.Reports.Export(taskId, u.user, "", u.sessionId, out pdfPath); }
                catch (Exception ex) { threw = ex.Message.IndexOf("simulated", StringComparison.OrdinalIgnoreCase) >= 0; }
                AssertEx.True(threw, "最终提交失败应向上抛出并保留原因");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.pdf").Length, "提交失败后正式文件应被补偿删除");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.sha256").Length, "提交失败后校验文件应被补偿删除");
                AssertEx.Equal(0L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM report_exports;")), "提交失败后待完成记录应被清理");
                AssertEx.Equal(0L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'ExportPdf';")), "提交失败不得写导出成功审计");
                env.S.Db.Write((c, t) => Sql.Exec(c, t, "DROP TRIGGER trg_fail_done;"));

                var exp = env.S.Reports.Export(taskId, u.user, "", u.sessionId, out pdfPath);
                AssertEx.Equal(ReportExportRepository.StatusDone, exp.Status);
                AssertEx.True(File.Exists(pdfPath) && File.Exists(pdfPath + ".sha256"), "故障排除后可正常导出");
                AssertEx.Equal(1, env.S.Tasks.ListExports(taskId).Count);
            }
        }

        private static ReportExport InsertPendingRow(TestEnv env, string taskId, string userId, string fileName, string sha, long size, string status)
        {
            var e = new ReportExport
            {
                ExportId = Guid.NewGuid().ToString("D"),
                TaskId = taskId,
                ArchiveNo = "",
                FileName = fileName,
                RelativePath = "Reports/" + fileName,
                FileSize = size,
                PdfSha256 = sha,
                ContentSha256 = new string('a', 64),
                ExportedBy = userId,
                ExportedAtUtc = TimeText.ToUtcText(env.Clock.UtcNow),
                ExportedAtOffsetMin = 0,
                IsTimeAnomaly = false,
                Status = status
            };
            env.S.Db.Write((c, t) => ReportExportRepository.Insert(c, t, e));
            return e;
        }

        /// <summary>§3.3：模拟进程中断后的启动恢复：pending+完整文件补记完成；不一致隔离；缺失清理；孤儿隔离；done 文件缺失标记失败。</summary>
        private static void Report_Publish_Recovery()
        {
            using (var env = new TestEnv())
            {
                var u = env.NewUserAndLogin("张三", "E6031", "工程部", "调试工程师");
                string taskId = TestData.CreateTask(env, u.user, u.sessionId, "SC-9131", "恢复测试", "V1",
                    TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"));
                string dir = env.S.Paths.ReportsDir;
                Directory.CreateDirectory(dir);

                string goodPdf;
                var goodExp = env.S.Reports.Export(taskId, u.user, "", u.sessionId, out goodPdf);
                byte[] bytes = File.ReadAllBytes(goodPdf);
                string sha = goodExp.PdfSha256;

                // A) 进程在“文件已移动、未标记完成”时中断：pending + 正式文件完整 → 恢复为 done
                string nameA = "SC-9131_interrupted_A.pdf";
                File.WriteAllBytes(Path.Combine(dir, nameA), bytes);
                var rowA = InsertPendingRow(env, taskId, u.user.UserId, nameA, sha, bytes.Length, ReportExportRepository.StatusPending);
                // B) pending + 文件内容与记录 SHA-256 不一致 → 隔离文件并删除 pending
                byte[] bad = Encoding.UTF8.GetBytes("tampered partial file");
                string nameB = "SC-9131_interrupted_B.pdf";
                File.WriteAllBytes(Path.Combine(dir, nameB), bad);
                var rowB = InsertPendingRow(env, taskId, u.user.UserId, nameB, new string('0', 64), bad.Length, ReportExportRepository.StatusPending);
                // C) pending + 正式文件不存在 → 删除 pending；残留 .tmp 一并清理
                var rowC = InsertPendingRow(env, taskId, u.user.UserId, "SC-9131_interrupted_C.pdf", sha, 123, ReportExportRepository.StatusPending);
                File.WriteAllText(Path.Combine(dir, "SC-9131_leftover.pdf.tmp"), "partial");
                // D) done 记录但文件缺失 → 标记 failed，保留可追踪记录
                var rowD = InsertPendingRow(env, taskId, u.user.UserId, "SC-9131_missing_D.pdf", sha, 999, ReportExportRepository.StatusDone);
                // E) 孤儿 PDF（正式目录中存在但无任何记录）→ 隔离
                File.WriteAllBytes(Path.Combine(dir, "SC-9131_orphan_E.pdf"), bytes);

                var svc = new ReportService(env.S.Db, env.S.Time, env.S.Paths);
                var rec = svc.RecoverPending();
                AssertEx.Equal(1, rec.Finalized, "A 应恢复为完成");
                AssertEx.Equal(2, rec.Dropped, "B/C 的待完成记录应清理");
                AssertEx.Equal(1, rec.MissingMarkedFailed, "D 应标记失败");
                AssertEx.Equal(1, rec.OrphansQuarantined, "E 应隔离");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.tmp").Length, "残留临时文件应清理");
                AssertEx.True(File.Exists(Path.Combine(dir, nameA)), "校验一致的正式文件应保留");
                string recoveredSidecar = Path.Combine(dir, nameA + ".sha256");
                AssertEx.True(File.Exists(recoveredSidecar), "进程中断恢复时应补齐 PDF SHA-256 校验文件");
                string recoveredReceipt = File.ReadAllText(recoveredSidecar);
                AssertEx.Contains(sha, recoveredReceipt, "恢复后的校验文件应记录正确 PDF 摘要");
                AssertEx.Contains(nameA, recoveredReceipt, "恢复后的校验文件应记录正确文件名");
                AssertEx.Equal(sha + "  " + nameA + "\r\n", recoveredReceipt, "恢复回执必须与正常导出格式一致并以 CRLF 结束");
                AssertEx.False(File.Exists(Path.Combine(dir, nameB)), "校验不一致的文件应移出正式目录");
                string quarantine = Path.Combine(dir, "_quarantine");
                AssertEx.True(Directory.Exists(quarantine) && Directory.GetFiles(quarantine).Length >= 2, "隔离目录应含不一致文件与孤儿 PDF");

                var exports = env.S.Tasks.ListExports(taskId);
                AssertEx.True(exports.Any(x => x.ExportId == rowA.ExportId), "恢复为 done 的记录应出现在正式列表");
                AssertEx.False(exports.Any(x => x.ExportId == rowB.ExportId || x.ExportId == rowC.ExportId || x.ExportId == rowD.ExportId),
                    "已清理/失败的记录不得出现在正式列表");
                var d = env.S.Db.Read(c => ReportExportRepository.GetById(c, null, rowD.ExportId));
                AssertEx.True(d != null, "文件缺失的完成记录应保留以便追踪");
                AssertEx.Equal(ReportExportRepository.StatusFailed, d.Status);
                AssertEx.Contains("文件缺失", d.ErrorText);

                // 幂等：再次恢复不再变化
                var rec2 = svc.RecoverPending();
                AssertEx.Equal(0, rec2.Finalized);
                AssertEx.Equal(0, rec2.Dropped);
                AssertEx.Equal(0, rec2.MissingMarkedFailed);
                AssertEx.Equal(0, rec2.OrphansQuarantined);

                // 恢复后仍可正常导出且不覆盖恢复文件
                string pdf2;
                var e2 = env.S.Reports.Export(taskId, u.user, "", u.sessionId, out pdf2);
                AssertEx.True(File.Exists(pdf2), "恢复后可继续导出");
                AssertEx.NotEqual(Path.Combine(dir, nameA), pdf2);
            }
        }

        /// <summary>§6：预览绑定数据快照；预览后数据变化必须提示刷新，不能用旧摘要签署导出。</summary>
        private static void Report_Preview_SnapshotChangeDetection()
        {
            using (var env = new TestEnv())
            {
                var u = env.NewUserAndLogin("张三", "E6041", "工程部", "调试工程师");
                string taskId = TestData.CreateTask(env, u.user, u.sessionId, "SC-9201", "预览快照测试", "V1",
                    TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"));
                var item = env.S.Tasks.ListItems(taskId)[0];
                string dir = env.S.Paths.ReportsDir;

                var p1 = env.S.Reports.BuildPreview(taskId, u.user, "ARC-1");
                var p1b = env.S.Reports.BuildPreview(taskId, u.user, "ARC-1");
                AssertEx.True(p1.SnapshotSha256.Length == 64, "快照摘要应为 64 位 SHA-256");
                AssertEx.Equal(p1.SnapshotSha256, p1b.SnapshotSha256, "同一业务数据重复预览摘要应一致");
                AssertEx.Equal(1, p1.NextVersion);
                var pArchive = env.S.Reports.BuildPreview(taskId, u.user, "ARC-2");
                AssertEx.NotEqual(p1.SnapshotSha256, pArchive.SnapshotSha256, "归档编号变化属于预览内容变化");
                AssertEx.Equal(0, env.S.Tasks.ListExports(taskId).Count);
                AssertEx.Equal(0L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM report_signatures;")), "预览不得写入签名记录");
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.pdf").Length, "预览不得生成 PDF");

                // 预览后业务数据发生变化
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Execution.SetStatus(u.user, u.sessionId, item.TaskItemId, ItemStatus.Completed, "预览后完成", false);
                var p2 = env.S.Reports.BuildPreview(taskId, u.user, "ARC-1");
                AssertEx.NotEqual(p1.SnapshotSha256, p2.SnapshotSha256, "业务数据变化后快照摘要必须变化");

                // 用旧摘要签署：拒绝，且不留文件/记录
                byte[] png = Convert.FromBase64String(OnePixelPngBase64);
                string pdfPath = null;
                bool threw = false;
                try { env.S.Reports.ExportSigned(taskId, u.user, "ARC-1", u.sessionId, png, p1.SnapshotSha256, out pdfPath); }
                catch (PreviewChangedException) { threw = true; }
                AssertEx.True(threw, "预览后数据变化必须拒绝使用旧快照签署导出");
                AssertEx.Equal(0, env.S.Tasks.ListExports(taskId).Count);
                AssertEx.Equal(0, Directory.GetFiles(dir, "*.pdf").Length + Directory.GetFiles(dir, "*.tmp").Length + Directory.GetFiles(dir, "*.sha256").Length);
                AssertEx.Equal(0L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM report_signatures;")), "被拒绝的签署不得写入签名记录");

                // 空签名 / 缺摘要：
                AssertEx.Throws<InvalidOperationException>(() => env.S.Reports.ExportSigned(taskId, u.user, "ARC-1", u.sessionId, new byte[0], p2.SnapshotSha256, out pdfPath));
                AssertEx.Throws<InvalidOperationException>(() => env.S.Reports.ExportSigned(taskId, u.user, "ARC-1", u.sessionId, png, null, out pdfPath));

                // 刷新后使用新摘要：通过
                ReportData used;
                var exp = env.S.Reports.ExportSigned(taskId, u.user, "ARC-1", u.sessionId, png, p2.SnapshotSha256, out pdfPath, out used);
                AssertEx.True(File.Exists(pdfPath));
                AssertEx.Equal(p2.SnapshotSha256, used.SnapshotSha256, "导出数据快照应与预览摘要一致");
                AssertEx.Equal(1, exp.ReportVersion);
                AssertEx.True(exp.SignatureId != null);
                var sig = env.S.Db.Read(c => ReportSignatureRepository.GetById(c, null, exp.SignatureId));
                AssertEx.True(sig != null);
                AssertEx.Equal(p2.SnapshotSha256, sig.SnapshotSha256);
                AssertEx.Equal(u.user.UserId, sig.UserId);
                AssertEx.Equal("张三", sig.SignerName);
                AssertEx.Equal("E6041", sig.SignerEmployeeNo);
            }
        }

        /// <summary>§6：签名绑定当前登录用户；每次生成形成新报告版本与签名记录；未签名明确标注未签署；PDF 与签名记录一致。</summary>
        private static void Report_Signature_RecordsAndArchive()
        {
            using (var env = new TestEnv())
            {
                var u1 = env.NewUserAndLogin("张三", "E6051", "工程部", "调试工程师");
                var u2 = env.NewUserAndLogin("李四", "E6052", "质量部", "检验员");
                string taskId = TestData.CreateTask(env, u1.user, u1.sessionId, "SC-9301", "签名版本测试", "V1",
                    TestData.RowSpec("SW-001", "确认软件版本", "与清单一致", "是", "", "软件", "电工"));
                byte[] png = Convert.FromBase64String(OnePixelPngBase64);
                string dir = env.S.Paths.ReportsDir;

                // R1：未签署导出
                string p1;
                var e1 = env.S.Reports.Export(taskId, u1.user, "ARC-SIG", u1.sessionId, out p1);
                AssertEx.Equal(1, e1.ReportVersion);
                AssertEx.True(string.IsNullOrEmpty(e1.SignatureId), "未签名导出不得标记已签署");
                AssertEx.Equal(0L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM report_signatures;")));
                using (var pdf = PdfReader.Open(p1, PdfDocumentOpenMode.Import))
                {
                    AssertEx.True(pdf.PageCount >= 2, "未签署报告仍应完整生成");
                }

                // R2：李四（当前登录用户）签名导出
                var pv = env.S.Reports.BuildPreview(taskId, u2.user, "ARC-SIG");
                AssertEx.Equal(2, pv.NextVersion);
                env.Clock.Advance(TimeSpan.FromSeconds(30));
                string p2; ReportData d2;
                var e2 = env.S.Reports.ExportSigned(taskId, u2.user, "ARC-SIG", u2.sessionId, png, pv.SnapshotSha256, out p2, out d2);
                AssertEx.Equal(2, e2.ReportVersion);
                AssertEx.True(!string.IsNullOrEmpty(e2.SignatureId));
                AssertEx.True(d2.IsSigned);
                AssertEx.Equal(2, d2.ReportVersion);
                AssertEx.Equal("李四", d2.SignerName);
                AssertEx.Equal("E6052", d2.SignerEmployeeNo);
                AssertEx.Equal("李四", d2.SignerName);
                var sig2 = env.S.Db.Read(c => ReportSignatureRepository.GetById(c, null, e2.SignatureId));
                AssertEx.Equal(u2.user.UserId, sig2.UserId, "签名用户应取当前登录用户");
                AssertEx.Equal("李四", sig2.SignerName);
                AssertEx.Equal("E6052", sig2.SignerEmployeeNo);
                AssertEx.Equal(2, sig2.ReportVersion);
                AssertEx.Equal(e2.ExportId, sig2.ReportExportId);
                AssertEx.Equal(pv.SnapshotSha256, sig2.SnapshotSha256);
                AssertEx.True(sig2.Png != null && sig2.Png.SequenceEqual(png), "签名图像应原样入库");
                AssertEx.True(e2.PdfSha256 != e1.PdfSha256, "签署版本与未签署版本应为不同文件");
                AssertEx.True(File.Exists(p2 + ".sha256"));

                // R3：同一数据再次签署（张三）→ 新版本 + 新签名记录，不覆盖旧记录
                var pv3 = env.S.Reports.BuildPreview(taskId, u1.user, "ARC-SIG");
                AssertEx.Equal(3, pv3.NextVersion);
                AssertEx.Equal(pv.SnapshotSha256, pv3.SnapshotSha256, "导出动作本身不改变业务数据快照");
                string p3; ReportData d3;
                var e3 = env.S.Reports.ExportSigned(taskId, u1.user, "ARC-SIG", u1.sessionId, png, pv3.SnapshotSha256, out p3, out d3);
                AssertEx.Equal(3, e3.ReportVersion);
                AssertEx.NotEqual(e2.SignatureId, e3.SignatureId, "每次签署应生成新签名记录 ID");
                var sig3 = env.S.Db.Read(c => ReportSignatureRepository.GetById(c, null, e3.SignatureId));
                AssertEx.Equal("张三", sig3.SignerName);
                AssertEx.Equal(u1.user.UserId, sig3.UserId);
                AssertEx.Equal(3, sig3.ReportVersion);
                var allSigs = env.S.Db.Read(c => ReportSignatureRepository.ListByTask(c, null, taskId));
                AssertEx.Equal(2, allSigs.Count, "旧签名记录不得被覆盖");
                var sig2Again = env.S.Db.Read(c => ReportSignatureRepository.GetById(c, null, e2.SignatureId));
                AssertEx.True(sig2Again != null && sig2Again.SnapshotSha256 == sig2.SnapshotSha256 && sig2Again.SignerName == "李四", "R2 签名记录应保持原样");
                var exports = env.S.Tasks.ListExports(taskId);
                AssertEx.Equal(3, exports.Count, "三份报告版本均应保留");
                AssertEx.Equal(3, exports.Select(x => x.ReportVersion).Distinct().Count());
                AssertEx.True(File.Exists(p1) && File.Exists(p2) && File.Exists(p3), "旧版本文件不得被覆盖");
                AssertEx.Equal(e2.PdfSha256, Sha256Helper.ComputeFile(p2), "旧版本 PDF 内容不应改变");

                // 归档与签名一致：.fclogx 内 report.pdf / signature.png / metadata 与导出记录、签名记录一致
                var archive = env.S.Archives.Export(taskId, e3, p3, d3, u1.user, u1.sessionId);
                var v = env.S.Archives.Verify(archive.FilePath);
                AssertEx.True(v.IntegrityOk, v.IntegrityText);
                AssertEx.Equal(e3.PdfSha256, Sha256Helper.ComputeBytes(v.ReportPdf), "归档内 report.pdf 必须与签署版 PDF 一致");
                AssertEx.True(v.HandSignatureMeta.IsSigned);
                AssertEx.Equal(e3.SignatureId, v.HandSignatureMeta.SignatureId);
                AssertEx.Equal("张三", v.HandSignatureMeta.SignerName);
                AssertEx.True(v.Files[ArchiveFormat.SignaturePngPath].SequenceEqual(png), "归档内签名图像应与签署笔迹一致");
                AssertEx.Equal("未提供", v.SignatureText.Replace("可信来源签名：", string.Empty), "无公司证书时归档应显示未提供数字签名");
            }
        }
    }
}
