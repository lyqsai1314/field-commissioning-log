using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    public static class ExecutionTests
    {
        private const string OnePixelPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNkYAAAAAYAAjCB0C8AAAAASUVORK5CYII=";

        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("现场执行：四态自由记录、历史保留旧值/新值/人员/时间、补做不覆盖", Execution_FourStates_History));
            list.Add(new KeyValuePair<string, Action>("现场执行：手动新增、编辑生成版本与修改事件、撤销不物理删除", Execution_ManualEditVoid));
            list.Add(new KeyValuePair<string, Action>("复核：执行完成与验收复核分离，不改变执行状态", Execution_ReviewSeparate));
            list.Add(new KeyValuePair<string, Action>("附件：JPG/PNG/TXT/LOG/CSV 拷贝入库 + 相对路径 + SHA-256 + 缺失提示", Attachments_StoreAndMissing));
            list.Add(new KeyValuePair<string, Action>("软件更新：版本/型号/路径/人员/结果记录，文件自动 SHA-256", SoftwareUpdate_ShaAndFields));
            list.Add(new KeyValuePair<string, Action>("问题整改：发现→处理→附件→复测→关闭 闭环", Issue_FullLoop));
        }

        private static void Execution_FourStates_History()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("状态测试", "E4001");
                string taskId = TestData.CreateTask(env, user, sid, "ST-001", "状态测试任务", "V1",
                    TestData.RowSpec("ST-001", "检查项1", "", "是"));
                var item = env.S.Tasks.ListItems(taskId)[0];

                // 备注/说明可留空，不阻断
                env.S.Execution.SetStatus(user, sid, item.TaskItemId, ItemStatus.Completed, "", false);
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Execution.SetStatus(user, sid, item.TaskItemId, ItemStatus.NotCompleted, "缺料", false);
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Execution.SetStatus(user, sid, item.TaskItemId, ItemStatus.Abnormal, "数值超差", false);
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Execution.SetStatus(user, sid, item.TaskItemId, ItemStatus.NotApplicable, "现场无此工位", false);
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                // 标记未完成 → 补做完成：产生新事件，不覆盖原记录
                env.S.Execution.SetStatus(user, sid, item.TaskItemId, ItemStatus.NotCompleted, "缺料", false);
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Execution.SetStatus(user, sid, item.TaskItemId, ItemStatus.Completed, "补做完成", false);

                var evs = env.S.Tasks.ListItemEvents(item.TaskItemId).Where(e => e.EventType == ItemEventTypes.StatusChange).ToList();
                AssertEx.Equal(6, evs.Count, "四种状态 + 未完成 + 补做完成 应形成 6 条状态事件");
                AssertEx.Equal(null, evs[0].OldStatus);
                AssertEx.Equal(ItemStatus.Completed, evs[0].NewStatus);
                AssertEx.Equal(ItemStatus.NotCompleted, evs[1].NewStatus);
                AssertEx.Equal(ItemStatus.Abnormal, evs[2].NewStatus);
                AssertEx.Equal(ItemStatus.NotApplicable, evs[3].NewStatus);
                AssertEx.Equal(ItemStatus.NotApplicable, evs[4].OldStatus);
                AssertEx.Equal(ItemStatus.NotCompleted, evs[4].NewStatus);
                AssertEx.Equal(ItemStatus.NotCompleted, evs[5].OldStatus, "补做事件应保留旧状态 未完成");
                AssertEx.Equal(ItemStatus.Completed, evs[5].NewStatus);
                AssertEx.Equal("补做完成", evs[5].Remark);
                AssertEx.Equal(user.UserId, evs[5].OperatorUserId);
                AssertEx.Equal(sid, evs[5].SessionId);
                AssertEx.True(evs[5].EventAtUtc.Length > 0);

                var after = env.S.Tasks.ListItems(taskId)[0];
                AssertEx.Equal(ItemStatus.Completed, after.CurrentStatus);
                AssertEx.Equal("补做完成", after.LastRemark);
                AssertEx.Equal(user.UserId, after.LastOperatorUserId);
                AssertEx.Equal(6, env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'StatusChange' AND task_id = @t;", ("@t", taskId))));

                AssertEx.Throws<ArgumentException>(() => env.S.Execution.SetStatus(user, sid, item.TaskItemId, "Unknown", "", false));
            }
        }

        private static void Execution_ManualEditVoid()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("编辑测试", "E4002");
                string taskId = TestData.CreateTask(env, user, sid, "ST-002", "编辑测试任务", "V1",
                    TestData.RowSpec("ST-001", "原检查项", "原标准", "是"));

                var manual = env.S.Execution.AddManualItem(user, sid, taskId, "现场新增：检查气压", "气路", "电工", "0.5MPa", true, "默认备注", "现场发现遗漏");
                AssertEx.Equal("MAN-001", manual.CheckCode);
                AssertEx.Equal(ItemSources.Manual, manual.Source);
                AssertEx.True(manual.IsActive);
                AssertEx.Equal(1, manual.Version);
                var created = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == manual.TaskItemId);
                AssertEx.Equal(ItemSources.Manual, created.Source);
                AssertEx.Equal(user.UserId, created.CreatedBy);
                var manualEvents = env.S.Tasks.ListItemEvents(manual.TaskItemId);
                AssertEx.Equal(1, manualEvents.Count);
                AssertEx.Equal(ItemEventTypes.ManualAdd, manualEvents[0].EventType);

                // 先执行，再修改条目内容（必须生成新版本/修改事件，不静默覆盖）
                env.S.Execution.SetStatus(user, sid, manual.TaskItemId, ItemStatus.Abnormal, "气压不足", false);
                env.Clock.Advance(TimeSpan.FromMinutes(3));
                bool changed = env.S.Execution.UpdateItem(user, sid, manual.TaskItemId, new ItemEditFields
                {
                    CheckCode = "MAN-001",
                    ItemName = "现场新增：检查气压（0.6MPa）",
                    Category = "气路",
                    Post = "电工",
                    CheckStandard = "0.6MPa",
                    IsRequired = true,
                    SortOrder = manual.SortOrder,
                    DefaultRemark = "默认备注"
                }, "按新版工艺调整");
                AssertEx.True(changed);

                var edited = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == manual.TaskItemId);
                AssertEx.Equal(2, edited.Version, "修改后版本号应递增");
                AssertEx.Equal("现场新增：检查气压（0.6MPa）", edited.ItemName);
                AssertEx.Equal(ItemStatus.Abnormal, edited.CurrentStatus, "编辑不应改变执行状态");

                var editEvent = env.S.Tasks.ListItemEvents(manual.TaskItemId).Single(e => e.EventType == ItemEventTypes.Edit);
                AssertEx.Contains("检查项目", editEvent.OldValue);
                AssertEx.Contains("现场新增：检查气压", editEvent.OldValue);
                AssertEx.Contains("现场新增：检查气压（0.6MPa）", editEvent.NewValue);
                AssertEx.Contains("检查标准", editEvent.OldValue);
                AssertEx.Equal("按新版工艺调整", editEvent.Remark);
                AssertEx.Equal(user.UserId, editEvent.OperatorUserId);

                // 无变化时不产生事件
                int evBeforeNoop = env.S.Tasks.ListItemEvents(manual.TaskItemId).Count;
                AssertEx.False(env.S.Execution.UpdateItem(user, sid, manual.TaskItemId, new ItemEditFields
                {
                    CheckCode = edited.CheckCode, ItemName = edited.ItemName, Category = edited.Category, Post = edited.Post,
                    CheckStandard = edited.CheckStandard, IsRequired = edited.IsRequired, SortOrder = edited.SortOrder, DefaultRemark = edited.DefaultRemark
                }, "无变化"));
                AssertEx.Equal(evBeforeNoop, env.S.Tasks.ListItemEvents(manual.TaskItemId).Count, "无变化不应产生新事件");

                // 撤销（不物理删除）
                int beforeVoid = env.S.Tasks.ListItems(taskId).Count;
                AssertEx.True(env.S.Execution.VoidItem(user, sid, manual.TaskItemId, "重复条目，撤销"));
                var voided = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == manual.TaskItemId);
                AssertEx.False(voided.IsActive);
                AssertEx.Equal("重复条目，撤销", voided.VoidReason);
                AssertEx.Equal(user.UserId, voided.VoidedBy);
                AssertEx.Equal(beforeVoid, env.S.Tasks.ListItems(taskId).Count, "撤销后记录仍保留（不物理删除）");
                AssertEx.Equal(1, env.S.Tasks.ListItemEvents(manual.TaskItemId).Count(e => e.EventType == ItemEventTypes.Void));
                AssertEx.False(env.S.Execution.VoidItem(user, sid, manual.TaskItemId, "再次撤销"));

                // 已撤销条目不能再记录状态
                AssertEx.Throws<InvalidOperationException>(() => env.S.Execution.SetStatus(user, sid, manual.TaskItemId, ItemStatus.Completed, "", false));

                // 第二个手动条目编号递增
                var manual2 = env.S.Execution.AddManualItem(user, sid, taskId, "第二个手动项", "", "", "", false, "", "");
                AssertEx.Equal("MAN-002", manual2.CheckCode);
            }
        }

        private static void Execution_ReviewSeparate()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("执行人", "E4003");
                var (u2, sid2) = env.NewUserAndLogin("复核人", "E4004");
                string taskId = TestData.CreateTask(env, u1, sid1, "ST-003", "复核测试", "V1",
                    TestData.RowSpec("ST-001", "检查项1", "", "是"));
                var item = env.S.Tasks.ListItems(taskId)[0];
                env.S.Execution.SetStatus(u1, sid1, item.TaskItemId, ItemStatus.Completed, "完成", false);

                env.S.Execution.AddReview(u2, sid2, item.TaskItemId, ReviewResults.Pass, "复核通过", false);
                var afterPass = env.S.Tasks.ListItems(taskId)[0];
                AssertEx.Equal(ItemStatus.Completed, afterPass.CurrentStatus, "复核不改变执行状态");

                env.Clock.Advance(TimeSpan.FromMinutes(2));
                env.S.Execution.AddReview(u2, sid2, item.TaskItemId, ReviewResults.Fail, "记录缺签字，复核不通过", true);
                var reviews = env.S.Tasks.ListReviews(taskId);
                AssertEx.Equal(2, reviews.Count);
                AssertEx.Equal(ReviewResults.Pass, reviews[0].ReviewResult);
                AssertEx.Equal(ReviewResults.Fail, reviews[1].ReviewResult);
                AssertEx.True(reviews[1].IsBackfill, "复核应支持补录标记");
                AssertEx.Equal(u2.UserId, reviews[1].ReviewerUserId);
                AssertEx.Equal(sid2, reviews[1].SessionId);

                AssertEx.Throws<ArgumentException>(() => env.S.Execution.AddReview(u2, sid2, item.TaskItemId, "Nope", "", false));
            }
        }

        private static void Attachments_StoreAndMissing()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("附件测试", "E4005");
                string taskId = TestData.CreateTask(env, user, sid, "ST-004", "附件测试", "V1",
                    TestData.RowSpec("ST-001", "检查项1", "", "是"));
                var item = env.S.Tasks.ListItems(taskId)[0];

                string png = Path.Combine(env.Root, "photo.png");
                File.WriteAllBytes(png, Convert.FromBase64String(OnePixelPngBase64));
                string log = Path.Combine(env.Root, "runtime.log");
                File.WriteAllText(log, "2026-12-30 log line");
                string csv = Path.Combine(env.Root, "data.csv");
                File.WriteAllText(csv, "a,b\n1,2\n");
                string exe = Path.Combine(env.Root, "evil.exe");
                File.WriteAllBytes(exe, new byte[] { 0x4D, 0x5A });

                var aPng = env.S.Attachments.AddAttachment(user, sid, taskId, png, item.TaskItemId, null, null, "现场照片");
                var aLog = env.S.Attachments.AddAttachment(user, sid, taskId, log, null, null, null, "运行日志");
                var aCsv = env.S.Attachments.AddAttachment(user, sid, taskId, csv, null, null, null, "");

                AssertEx.True(aPng.RelativePath.StartsWith("Attachments/"), "应保存相对路径 Attachments/…");
                AssertEx.False(aPng.RelativePath.Contains(env.Root), "不得保存绝对路径");
                AssertEx.Equal(64, aPng.Sha256.Length);
                AssertEx.Equal(Sha256Helper.ComputeFile(png), aPng.Sha256);
                AssertEx.Equal(new FileInfo(png).Length, aPng.FileSize);
                AssertEx.Equal(".png", aPng.FileExt);
                AssertEx.Equal(user.UserId, aPng.AddedBy);

                string copied = env.S.Attachments.GetFullPath(aPng);
                AssertEx.True(File.Exists(copied), "附件应拷贝到数据目录 Attachments 下");
                AssertEx.Equal(Sha256Helper.ComputeFile(png), Sha256Helper.ComputeFile(copied));

                var checkOk = env.S.Attachments.Check(aPng);
                AssertEx.True(checkOk.Exists && checkOk.ShaMatches);

                // 不支持的扩展名
                var ex = AssertEx.Throws<InvalidOperationException>(() => env.S.Attachments.AddAttachment(user, sid, taskId, exe, null, null, null, ""));
                AssertEx.Contains("仅支持", ex.Message);
                AssertEx.Equal(3, env.S.Tasks.ListAttachments(taskId).Count, "失败的附件不得留下记录");

                // 文件缺失：优雅提示不崩溃，记录保留
                File.Delete(copied);
                var missing = env.S.Attachments.Check(aPng);
                AssertEx.False(missing.Exists);
                AssertEx.Contains("缺失", missing.Error);
                AssertEx.Equal(3, env.S.Tasks.ListAttachments(taskId).Count, "附件记录仍保留");

                // 文本类附件同样校验
                AssertEx.True(env.S.Attachments.Check(aLog).ShaMatches);
                AssertEx.True(env.S.Attachments.Check(aCsv).ShaMatches);
            }
        }

        private static void SoftwareUpdate_ShaAndFields()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("更新测试", "E4006");
                string taskId = TestData.CreateTask(env, user, sid, "ST-005", "更新测试", "V1",
                    TestData.RowSpec("ST-001", "检查项1", "", "是"));

                string file = Path.Combine(env.Root, "vision_setup_2.1.0.exe");
                File.WriteAllText(file, "installation package content v2.1.0");
                string sha = Sha256Helper.ComputeFile(file);

                var upd = env.S.Updates.Add(user, sid, taskId, new SoftwareUpdate
                {
                    SoftwareName = "视觉检测软件",
                    OldVersion = "2.0.0",
                    NewVersion = "2.1.0",
                    UpdateContent = "增加缺陷分类模型",
                    OldProductModel = "M100",
                    NewProductModel = "M200",
                    InstallPath = @"D:\Vision\App",
                    BackupPath = @"D:\Vision\Backup\2.0.0",
                    Result = "验证通过"
                }, file);

                var saved = env.S.Tasks.ListUpdates(taskId).Single();
                AssertEx.Equal("视觉检测软件", saved.SoftwareName);
                AssertEx.Equal("2.0.0", saved.OldVersion);
                AssertEx.Equal("2.1.0", saved.NewVersion);
                AssertEx.Equal("M100", saved.OldProductModel);
                AssertEx.Equal("M200", saved.NewProductModel);
                AssertEx.Equal(@"D:\Vision\App", saved.InstallPath);
                AssertEx.Equal(@"D:\Vision\Backup\2.0.0", saved.BackupPath);
                AssertEx.Equal(user.UserId, saved.OperatorUserId);
                AssertEx.Equal("vision_setup_2.1.0.exe", saved.SourceFileName);
                AssertEx.Equal(new FileInfo(file).Length, saved.SourceFileSize);
                AssertEx.Equal(sha, saved.SourceFileSha256, "选择文件应自动计算 SHA-256");
                AssertEx.Equal("验证通过", saved.Result);
                AssertEx.True(saved.OperatedAtUtc.Length > 0);

                // 路径失效时仍保留原始记录
                string missingFile = Path.Combine(env.Root, "not_exists_installer.exe");
                var upd2 = env.S.Updates.Add(user, sid, taskId, new SoftwareUpdate { SoftwareName = "旧版工具", OldVersion = "1.0", NewVersion = "1.1", Result = "已部署" }, missingFile);
                var saved2 = env.S.Tasks.ListUpdates(taskId).Single(u => u.UpdateId == upd2.UpdateId);
                AssertEx.Equal(missingFile, saved2.SourceFilePath, "路径失效时仍保留原始路径");
                AssertEx.Equal("not_exists_installer.exe", saved2.SourceFileName);
            }
        }

        private static void Issue_FullLoop()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("问题发现人", "E4007");
                var (u2, sid2) = env.NewUserAndLogin("问题处理人", "E4008");
                string taskId = TestData.CreateTask(env, u1, sid1, "ST-006", "问题整改测试", "V1",
                    TestData.RowSpec("ST-001", "检查项1", "", "是"));
                var item = env.S.Tasks.ListItems(taskId)[0];

                var issue = env.S.Issues.CreateIssue(u1, sid1, taskId, item.TaskItemId, "PLC 通讯偶发超时", "连续采集 3 次超时", "王工");
                AssertEx.Equal(u1.UserId, issue.CreatedBy);
                AssertEx.Equal(u1.Name, issue.FoundBy);
                AssertEx.Equal(item.TaskItemId, issue.TaskItemId);
                AssertEx.False(issue.IsClosed);

                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Issues.AddProcess(u2, sid2, issue.IssueId, "更换网线并调整心跳参数");
                AssertEx.Contains("更换网线", env.S.Db.Read(c => IssueRepository.GetById(c, null, issue.IssueId)).Process);

                string png = Path.Combine(env.Root, "issue_photo.png");
                File.WriteAllBytes(png, Convert.FromBase64String(OnePixelPngBase64));
                env.S.Attachments.AddAttachment(u2, sid2, taskId, png, item.TaskItemId, null, issue.IssueId, "整改后照片");

                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Issues.AddRetest(u2, sid2, issue.IssueId, u2.Name, "通过", "连续运行 30 分钟无超时");
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Issues.CloseIssue(u1, sid1, issue.IssueId, "复测通过，关闭问题");

                var closed = env.S.Db.Read(c => IssueRepository.GetById(c, null, issue.IssueId));
                AssertEx.True(closed.IsClosed);
                AssertEx.True(closed.ClosedAtUtc != null);
                AssertEx.Equal("通过", closed.RetestResult);
                AssertEx.Equal(u2.Name, closed.RetestBy);

                var logs = env.S.Issues.ListLogs(issue.IssueId);
                AssertEx.Equal(5, logs.Count, "闭环日志：发现、处理、附件、复测、关闭");
                AssertEx.Equal(IssueActions.Found, logs[0].Action);
                AssertEx.Equal(IssueActions.Process, logs[1].Action);
                AssertEx.Equal(IssueActions.Attachment, logs[2].Action);
                AssertEx.Equal(IssueActions.Retest, logs[3].Action);
                AssertEx.Equal(IssueActions.Close, logs[4].Action);
                AssertEx.Equal(u1.UserId, logs[0].OperatorUserId);
                AssertEx.Equal(u2.UserId, logs[1].OperatorUserId);

                // 关闭后不能再处理/复测
                AssertEx.Throws<InvalidOperationException>(() => env.S.Issues.AddProcess(u1, sid1, issue.IssueId, "关闭后补充"));
                AssertEx.Throws<InvalidOperationException>(() => env.S.Issues.AddRetest(u1, sid1, issue.IssueId, u1.Name, "通过", ""));
                AssertEx.Throws<InvalidOperationException>(() => env.S.Issues.CloseIssue(u1, sid1, issue.IssueId, "重复关闭"));

                // 空标题拒绝
                AssertEx.Throws<ArgumentException>(() => env.S.Issues.CreateIssue(u1, sid1, taskId, null, " ", "", ""));
            }
        }
    }
}
