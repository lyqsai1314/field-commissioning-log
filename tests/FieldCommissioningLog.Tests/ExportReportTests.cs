using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
                AssertEx.True(data.Items.Any(i => i.CheckCode == "SW-002" && i.StatusText == "完成"), "SW-002 经补录完成后当前状态应为 完成");
                AssertEx.Equal(1, data.Reviews.Count);
                AssertEx.Equal("通过", data.Reviews[0].ResultText);
                AssertEx.Equal(1, data.Updates.Count);
                AssertEx.Equal("视觉检测软件", data.Updates[0].SoftwareName);
                AssertEx.Contains("2.0 → 2.1", data.Updates[0].VersionText);
                AssertEx.Contains("M100 → M200", data.Updates[0].ModelText);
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
    }
}
