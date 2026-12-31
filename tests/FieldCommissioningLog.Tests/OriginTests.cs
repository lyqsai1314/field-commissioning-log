using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClosedXML.Excel;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    /// <summary>§7.5 导入原始内容保护与个人内容归属；§7.6 软件更新履历本机共享。</summary>
    public static class OriginTests
    {
        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("§7.5 来源基线：导入原文不可改写，个人修订/补充新增记录并保留前后版本/账号/时间/原因", Origin_ImportImmutable_Changes));
            list.Add(new KeyValuePair<string, Action>("§7.5 个人归属：仅创建者本人可修改/撤销本人新增条目，他人被拒绝", Origin_ManualOwnerOnly));
            list.Add(new KeyValuePair<string, Action>("§7.5 替换清单：旧批次与原始快照/个人变更保留，新批次作为新来源版本", Origin_ReplaceList_Traceability));
            list.Add(new KeyValuePair<string, Action>("§7.5 一致性：来源基线与个人变更在数据库、界面口径、PDF 报告数据与 XLSX 中一致", Origin_Consistency_Db_Report_Xlsx_Pdf));
            list.Add(new KeyValuePair<string, Action>("§7.5 修订异常：AfterJson 损坏时有效视图退回来源内容并写入 Logs 日志", Origin_CorruptRevision_Fallback_Log));
            list.Add(new KeyValuePair<string, Action>("§7.6 更新履历：两个本地账号共享全部更新条目及操作人/时间，修改/补充保留历史", Updates_SharedAcrossAccounts));
        }

        private static ItemEditFields FieldsOf(TaskItem it)
        {
            return new ItemEditFields
            {
                CheckCode = it.CheckCode,
                ItemName = it.ItemName,
                Category = it.Category,
                Post = it.Post,
                CheckStandard = it.CheckStandard,
                IsRequired = it.IsRequired,
                SortOrder = it.SortOrder,
                DefaultRemark = it.DefaultRemark,
                Supplement = string.Empty
            };
        }

        /// <summary>修订 AfterJson 损坏（历史异常数据）时：有效视图退回来源内容、不崩溃，且必须写入 Logs 日志留痕。</summary>
        private static void Origin_CorruptRevision_Fallback_Log()
        {
            using (var env = new TestEnv())
            {
                LogService.Init(env.Paths.LogsDir);
                try
                {
                    var (u1, sid1) = env.NewUserAndLogin("王强", "E7201");
                    var (u2, sid2) = env.NewUserAndLogin("赵敏", "E7202");
                    string taskId = TestData.CreateTask(env, u1, sid1, "OR-010", "修订异常退回测试", "V1",
                        TestData.RowSpec("OR-010", "检查急停按钮", "按下后立即停机", "是", "", "电气", "OP20"));
                    var item = env.S.Tasks.ListItems(taskId).Single();

                    // 正常产生一条个人修订
                    env.Clock.Advance(TimeSpan.FromMinutes(1));
                    var f = FieldsOf(item);
                    f.ItemName = "检查急停按钮（修订）";
                    f.CheckStandard = "按下后 0.5 秒内停机";
                    AssertEx.True(env.S.Execution.UpdateItem(u2, sid2, item.TaskItemId, f, "破坏前的正常修订"));
                    AssertEx.Equal(1, env.S.Tasks.ListItemChanges(taskId).Count);

                    // 直接在数据库中把该修订记录的 AfterJson 破坏（模拟历史异常数据）
                    env.S.Db.Write((c, t) => Sql.Exec(c, t,
                        "UPDATE item_changes SET after_json = '{\"检查项目\": 损坏的JSON' WHERE task_item_id = @id;",
                        ("@id", item.TaskItemId)));

                    // 解析失败：修订人有效视图退回来源内容，不抛异常、不崩溃
                    var changes = env.S.Tasks.ListItemChanges(taskId);
                    var effU2 = ItemContentResolver.Effective(item, changes, u2.UserId);
                    AssertEx.Equal("检查急停按钮", effU2.ItemName, "AfterJson 损坏时修订人有效视图应退回来源内容");
                    AssertEx.Equal("按下后立即停机", effU2.CheckStandard, "AfterJson 损坏时标准字段也应退回来源内容");
                    var effU1 = ItemContentResolver.Effective(item, changes, u1.UserId);
                    AssertEx.Equal("检查急停按钮", effU1.ItemName, "他人有效视图不受损坏修订影响");

                    // 留痕：必须写入 Logs 日志（避免损坏修订被静默忽略）
                    string logFile = Path.Combine(env.Paths.LogsDir, "app-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                    AssertEx.True(File.Exists(logFile), "AfterJson 解析失败必须写入 Logs 日志文件: " + logFile);
                    string logText = File.ReadAllText(logFile, Encoding.UTF8);
                    AssertEx.Contains("AfterJson 解析失败", logText, "日志应包含修订解析失败标记");
                    AssertEx.Contains(item.TaskItemId, logText, "日志应记录出问题的条目 ID");
                    AssertEx.Contains("WARN", logText, "解析失败应为 WARN 级别");
                }
                finally
                {
                    LogService.Init(null); // 还原：不影响其他用例写日志
                }
            }
        }

        private static void Origin_ImportImmutable_Changes()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("张伟", "E7101");
                var (u2, sid2) = env.NewUserAndLogin("李娜", "E7102");
                string taskId = TestData.CreateTask(env, u1, sid1, "OR-001", "原始内容保护测试", "V1",
                    TestData.RowSpec("OR-001", "检查门锁锁紧", "锁紧并确认无松动", "是", "初始备注", "机械", "OP10"));

                var item = env.S.Tasks.ListItems(taskId).Single();
                string originBefore = item.OriginJson;
                AssertEx.True(originBefore.Length > 0, "导入条目必须写入来源基线 origin_json");
                var origin = ItemOrigin.Parse(originBefore);
                AssertEx.Equal(ItemOrigin.TypeImport, origin.OriginType);
                AssertEx.Equal(ItemSources.Excel, origin.Source);
                AssertEx.Equal(1, origin.BatchSeq, "首批导入应为第 1 批");
                AssertEx.Equal(ImportModes.NewTask, origin.BatchMode);
                var batch = env.S.Tasks.ListBatches(taskId).Single();
                AssertEx.Equal(batch.BatchId, origin.BatchId, "来源基线应记录导入批次");
                AssertEx.Equal(batch.SourceFileName, origin.SourceFileName, "来源基线应记录来源文件");
                AssertEx.Equal(batch.SourceFileSha256, origin.SourceFileSha256);
                AssertEx.Equal(64, origin.SourceFileSha256.Length);
                AssertEx.Equal(item.CreatedAtUtc, origin.ImportTimeUtc, "来源基线应记录导入时间");
                AssertEx.Equal(u1.UserId, origin.ImportedBy, "来源基线应记录导入人");
                AssertEx.Equal("检查门锁锁紧", origin.Values["检查项目"]);
                AssertEx.Equal("锁紧并确认无松动", origin.Values["检查标准"]);
                AssertEx.Equal("是", origin.Values["是否必做"]);
                AssertEx.Equal("初始备注", origin.Values["默认备注"]);
                AssertEx.Equal("OP10", origin.Values["岗位"]);

                // 1) 另一账号修订导入条目：只追加个人变更记录，不改写来源基线
                env.Clock.Advance(TimeSpan.FromMinutes(5));
                var f1 = FieldsOf(item);
                f1.ItemName = "检查门锁锁紧（现场修订）";
                f1.CheckStandard = "锁紧至 8N·m";
                f1.Supplement = "补充：A/B 两套夹具均适用";
                AssertEx.True(env.S.Execution.UpdateItem(u2, sid2, item.TaskItemId, f1, "现场实测扭矩标准更新"));

                var after1 = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == item.TaskItemId);
                AssertEx.Equal(1, after1.Version, "来源层版本不因个人修订而推进");
                AssertEx.Equal("检查门锁锁紧", after1.ItemName, "来源层内容只读：导入原文不得被个人修订覆盖");
                AssertEx.Equal("锁紧并确认无松动", after1.CheckStandard, "来源层标准保持原文");
                AssertEx.Equal(originBefore, after1.OriginJson, "普通业务编辑不得改写来源基线");
                string dbOrigin = env.S.Db.Read(c => Sql.Str(c, null, "SELECT origin_json FROM task_items WHERE task_item_id = @id;", ("@id", item.TaskItemId)));
                AssertEx.Equal(originBefore, dbOrigin, "数据库中来源基线必须保持原样");
                var originAfterEdit = ItemOrigin.Parse(after1.OriginJson);
                AssertEx.Equal("检查门锁锁紧", originAfterEdit.Values["检查项目"], "原始值仍保留在来源基线中");
                AssertEx.Equal("锁紧并确认无松动", originAfterEdit.Values["检查标准"]);

                // 个人修订只进入修订记录与本人的有效视图；他人修订不进入另一账号的有效视图
                var changesAll1 = env.S.Tasks.ListItemChanges(taskId);
                var effU2 = ItemContentResolver.Effective(after1, changesAll1, u2.UserId);
                AssertEx.Equal("检查门锁锁紧（现场修订）", effU2.ItemName, "修订人本人的有效视图应体现其个人修订");
                AssertEx.Equal("锁紧至 8N·m", effU2.CheckStandard);
                var effU1 = ItemContentResolver.Effective(after1, changesAll1, u1.UserId);
                AssertEx.Equal("检查门锁锁紧", effU1.ItemName, "他人修订不得进入另一账号的有效视图");
                AssertEx.Equal("锁紧并确认无松动", effU1.CheckStandard);

                var ch1 = env.S.Tasks.ListItemChanges(taskId).Single();
                AssertEx.Equal(ItemChangeTypes.Revision, ch1.ChangeType);
                AssertEx.Equal(u2.UserId, ch1.OperatorUserId, "个人变更必须记录当前登录账号");
                AssertEx.Equal(sid2, ch1.SessionId);
                AssertEx.Equal("现场实测扭矩标准更新", ch1.Reason);
                AssertEx.Equal("补充：A/B 两套夹具均适用", ch1.Supplement);
                AssertEx.Equal(2, ch1.VersionAfter);
                AssertEx.Equal(TimeText.ToUtcText(env.Clock.UtcNow), ch1.ChangedAtUtc);
                AssertEx.Contains("检查项目", ch1.ChangedFields);
                AssertEx.Contains("检查标准", ch1.ChangedFields);
                AssertEx.Contains("检查门锁锁紧", ch1.BeforeJson, "变更记录应保留完整旧值");
                AssertEx.Contains("锁紧并确认无松动", ch1.BeforeJson);
                AssertEx.Contains("检查门锁锁紧（现场修订）", ch1.AfterJson, "变更记录应保留完整新值");
                AssertEx.Contains("8N·m", ch1.AfterJson);
                AssertEx.Contains("初始备注", ch1.BeforeJson, "未修改字段也应包含在完整前后快照中");

                var editEvent = env.S.Tasks.ListItemEvents(item.TaskItemId).Single(e => e.EventType == ItemEventTypes.Edit);
                AssertEx.Contains("检查门锁锁紧", editEvent.OldValue);
                AssertEx.Contains("检查门锁锁紧（现场修订）", editEvent.NewValue);
                AssertEx.Contains("现场实测扭矩标准更新", editEvent.Remark);
                AssertEx.Contains("补充：", editEvent.Remark);
                long editsAudit = env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'ItemEdit' AND user_id = @u;", ("@u", u2.UserId)));
                AssertEx.Equal(1L, editsAudit, "修订操作必须写入审计历史");

                // 2) 仅追加个人补充说明：不修改任何字段，同样保留前后快照与操作人/时间
                env.Clock.Advance(TimeSpan.FromMinutes(2));
                var f2 = FieldsOf(after1);
                f2.Supplement = "补充：该门锁需双人确认";
                AssertEx.True(env.S.Execution.UpdateItem(u1, sid1, item.TaskItemId, f2, "补充说明"));
                var after2 = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == item.TaskItemId);
                AssertEx.Equal(1, after2.Version, "补充说明不推进来源层版本");
                AssertEx.Equal("检查门锁锁紧", after2.ItemName, "补充说明不应改变来源层内容");
                AssertEx.Equal(originBefore, after2.OriginJson, "补充说明不得改写来源基线");
                var changes2 = env.S.Tasks.ListItemChanges(taskId);
                AssertEx.Equal(2, changes2.Count);
                var ch2 = changes2[1];
                AssertEx.Equal(ItemChangeTypes.Supplement, ch2.ChangeType);
                AssertEx.Equal(u1.UserId, ch2.OperatorUserId);
                AssertEx.Equal("补充：该门锁需双人确认", ch2.Supplement);
                AssertEx.Equal("补充说明", ch2.Reason);
                AssertEx.Equal(string.Empty, ch2.ChangedFields);
                AssertEx.Equal(ch2.BeforeJson, ch2.AfterJson, "补充记录的前后完整快照应一致");
                AssertEx.Equal(3, ch2.VersionAfter);

                // 3) 无变化且无补充：不产生记录（与本人有效视图比较：与修订人生效内容相同即视为无变化）
                var effU2Now = ItemContentResolver.Effective(
                    env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == item.TaskItemId),
                    env.S.Tasks.ListItemChanges(taskId), u2.UserId);
                var f3 = FieldsOf(effU2Now);
                AssertEx.False(env.S.Execution.UpdateItem(u2, sid2, item.TaskItemId, f3, "无变化"));
                AssertEx.Equal(2, env.S.Tasks.ListItemChanges(taskId).Count, "无变化不得产生新的个人变更记录");
                AssertEx.Equal(1, env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == item.TaskItemId).Version);

                // 4) 逻辑撤销：保留原记录、来源基线与个人变更记录，不物理删除
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                int rowsBefore = env.S.Tasks.ListItems(taskId).Count;
                string snapshotBeforeVoid = after2.OriginJson;
                AssertEx.True(env.S.Execution.VoidItem(u1, sid1, item.TaskItemId, "现场确认取消该检查项"));
                var voided = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == item.TaskItemId);
                AssertEx.False(voided.IsActive, "撤销后应 is_active=0");
                AssertEx.Equal("现场确认取消该检查项", voided.VoidReason);
                AssertEx.Equal(u1.UserId, voided.VoidedBy);
                AssertEx.Equal(rowsBefore, env.S.Tasks.ListItems(taskId).Count, "撤销不得物理删除原始导入记录");
                AssertEx.Equal(snapshotBeforeVoid, voided.OriginJson, "撤销不得改写来源基线");
                AssertEx.Equal("检查门锁锁紧", voided.ItemName, "撤销只改有效性，不改写内容字段；来源层保持原文");
                AssertEx.Equal(2, env.S.Tasks.ListItemChanges(taskId).Count, "个人变更记录仍应保留");
                AssertEx.Equal(1, env.S.Tasks.ListItemEvents(item.TaskItemId).Count(e => e.EventType == ItemEventTypes.Void));
                AssertEx.False(env.S.Execution.VoidItem(u1, sid1, item.TaskItemId, "重复撤销"));
                AssertEx.True(env.S.Execution.VoidItem(u2, sid2, item.TaskItemId, "重复撤销") == false, "已撤销条目重复撤销应返回 false");
                string voidAudit = env.S.Db.Read(c => Sql.Str(c, null, "SELECT detail FROM audit_events WHERE action = 'ItemVoid' ORDER BY rowid DESC LIMIT 1;"));
                AssertEx.Contains("逻辑撤销", voidAudit);
                AssertEx.Contains("不物理删除", voidAudit);
                AssertEx.False(voidAudit.Contains("已删除"), "不得把撤销显示/记录为已删除");
            }
        }

        private static void Origin_ManualOwnerOnly()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("张伟", "E7201");
                var (u2, sid2) = env.NewUserAndLogin("李娜", "E7202");
                string taskId = TestData.CreateTask(env, u1, sid1, "OR-002", "个人内容归属测试", "V1",
                    TestData.RowSpec("OR-010", "原始检查项", "", "是"));

                var manual = env.S.Execution.AddManualItem(u1, sid1, taskId, "现场新增：急停回弹测试", "安全与验收", "OP20",
                    "按下急停应立即停止并手动复位", true, "现场临时增加", "现场发现遗漏");
                AssertEx.Equal(ItemSources.Manual, manual.Source);
                string originManual = manual.OriginJson;
                AssertEx.True(originManual.Length > 0, "个人新增条目也应记录初始基线");
                var origin = ItemOrigin.Parse(originManual);
                AssertEx.Equal(ItemOrigin.TypeManual, origin.OriginType);
                AssertEx.Equal(u1.UserId, origin.ImportedBy, "个人新增应记录创建者");
                AssertEx.Equal("现场新增：急停回弹测试", origin.Values["检查项目"]);
                AssertEx.Equal("按下急停应立即停止并手动复位", origin.Values["检查标准"]);
                AssertEx.Equal(u1.UserId, manual.CreatedBy);

                // 其他账号可以执行状态记录（业务执行共享），但不能冒充创建者修改/撤销个人新增内容
                env.S.Execution.SetStatus(u2, sid2, manual.TaskItemId, ItemStatus.Completed, "按标准执行", false);

                var f = FieldsOf(manual);
                f.ItemName = "被他人冒名修改";
                f.CheckStandard = "被篡改的标准";
                var ex1 = AssertEx.Throws<InvalidOperationException>(() => env.S.Execution.UpdateItem(u2, sid2, manual.TaskItemId, f, "尝试修改他人个人条目"));
                AssertEx.Contains("仅创建者", ex1.Message);
                var ex2 = AssertEx.Throws<InvalidOperationException>(() => env.S.Execution.VoidItem(u2, sid2, manual.TaskItemId, "尝试撤销他人个人条目"));
                AssertEx.Contains("仅创建者", ex2.Message);

                var afterU2 = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == manual.TaskItemId);
                AssertEx.Equal("现场新增：急停回弹测试", afterU2.ItemName, "他人修改必须被拒绝");
                AssertEx.Equal(1, afterU2.Version, "被拒绝的修改不得产生新版本");
                AssertEx.True(afterU2.IsActive, "他人撤销必须被拒绝");
                AssertEx.Equal(originManual, afterU2.OriginJson);
                AssertEx.Equal(0, env.S.Tasks.ListItemChanges(taskId).Count, "被拒绝的修改不得产生个人变更记录");
                AssertEx.False(env.S.Tasks.ListItemEvents(manual.TaskItemId).Any(e => e.EventType == ItemEventTypes.Edit), "被拒绝的修改不得产生事件");
                AssertEx.Equal(0, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'ItemEdit';")), "被拒绝的修改不得写入成功审计");

                // 本人修改自己的个人内容：成功，且初始基线保持不变
                env.Clock.Advance(TimeSpan.FromMinutes(3));
                var f2 = FieldsOf(afterU2);
                f2.ItemName = "现场新增：急停回弹测试（修订）";
                f2.CheckStandard = "按下急停应立即停止并手动复位";
                f2.Supplement = "补充：双工位各测 3 次";
                AssertEx.True(env.S.Execution.UpdateItem(u1, sid1, manual.TaskItemId, f2, "按现场工艺补充"));
                var afterU1 = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == manual.TaskItemId);
                AssertEx.Equal(2, afterU1.Version);
                AssertEx.Equal("现场新增：急停回弹测试（修订）", afterU1.ItemName);
                AssertEx.Equal(originManual, afterU1.OriginJson, "本人修改也不得覆盖初始基线");
                AssertEx.Equal(u1.UserId, afterU1.CreatedBy, "创建者不因修改而改变");
                var ch = env.S.Tasks.ListItemChanges(taskId).Single();
                AssertEx.Equal(ItemChangeTypes.Revision, ch.ChangeType);
                AssertEx.Equal(u1.UserId, ch.OperatorUserId);
                AssertEx.Contains("现场新增：急停回弹测试", ch.BeforeJson);
                AssertEx.Contains("现场新增：急停回弹测试（修订）", ch.AfterJson);
                AssertEx.Equal("双工位各测 3 次", ch.Supplement.Replace("补充：", string.Empty));

                // 本人仅补充说明
                var f3 = FieldsOf(afterU1);
                f3.Supplement = "补充：记录时附现场照片";
                AssertEx.True(env.S.Execution.UpdateItem(u1, sid1, manual.TaskItemId, f3, "补充说明"));
                AssertEx.Equal(3, env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == manual.TaskItemId).Version);
                AssertEx.Equal(2, env.S.Tasks.ListItemChanges(taskId).Count);
                AssertEx.Equal(ItemChangeTypes.Supplement, env.S.Tasks.ListItemChanges(taskId)[1].ChangeType);

                // 本人撤销：保留原记录与历史
                AssertEx.True(env.S.Execution.VoidItem(u1, sid1, manual.TaskItemId, "现场确认无需此项"));
                var voided = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == manual.TaskItemId);
                AssertEx.False(voided.IsActive);
                AssertEx.Equal(originManual, voided.OriginJson);
                AssertEx.Equal(2, env.S.Tasks.ListItemChanges(taskId).Count);
                AssertEx.True(env.S.Tasks.ListItemEvents(manual.TaskItemId).Any(e => e.EventType == ItemEventTypes.Void));
                AssertEx.Equal(2, env.S.Tasks.ListItems(taskId).Count, "个人新增条目撤销后仍保留在清单中");
            }
        }

        private static void Origin_ReplaceList_Traceability()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("张伟", "E7301");
                var (u2, sid2) = env.NewUserAndLogin("李娜", "E7302");
                string taskId = TestData.CreateTask(env, u1, sid1, "OR-003", "替换批次溯源测试", "V1",
                    TestData.RowSpec("RP-001", "旧版检查项目", "旧标准", "是", "旧备注", "机械", "OP10"),
                    TestData.RowSpec("RP-002", "旧版保留项", "标准2", "是", "", "机械", "OP20"));

                var batch1 = env.S.Tasks.ListBatches(taskId).Single();
                var old1 = env.S.Tasks.ListItems(taskId).Single(i => i.CheckCode == "RP-001");
                var old2 = env.S.Tasks.ListItems(taskId).Single(i => i.CheckCode == "RP-002");
                string oldOrigin1 = old1.OriginJson;
                string oldOrigin2 = old2.OriginJson;

                // 替换前对旧条目做个人修订
                env.Clock.Advance(TimeSpan.FromMinutes(2));
                var f = FieldsOf(old1);
                f.ItemName = "旧版检查项目（个人修订）";
                AssertEx.True(env.S.Execution.UpdateItem(u2, sid2, old1.TaskItemId, f, "替换前现场修订"));

                // 新批次替换清单（V2：同编号 RP-001 内容变化 + 新增 RP-003）
                env.Clock.Advance(TimeSpan.FromMinutes(3));
                string f2 = Path.Combine(env.Root, "replace_v2.xlsx");
                TestExcelFactory.WriteStandardTemplate(f2, "OR-003", "替换批次溯源测试", "V2", new[]
                {
                    new[] { "RP-001", "OP10", "机械", "新版检查项目 V2", "新标准 V2", "是", "1", "新备注" },
                    new[] { "RP-003", "OP30", "电气", "新增检查项 V2", "新增标准", "是", "2", "" }
                });
                var p2 = env.S.ExcelImport.ParseFile(f2);
                var active = env.S.Tasks.ListItems(taskId).Where(i => i.IsActive).ToList();
                env.S.ExcelImport.Analyze(p2, active, ImportModes.ReplaceList);
                var r2 = env.S.Import.Commit(p2, new ImportOptions { Mode = ImportModes.ReplaceList, VoidManualItemsOnReplace = false }, u1, sid1, taskId);
                AssertEx.Equal(2, r2.AddedCount);
                AssertEx.Equal(2, r2.VoidedCount);

                // 旧条目全部保留（逻辑撤销），旧批次、原始快照、个人变更记录完整保留
                var all = env.S.Tasks.ListItems(taskId);
                AssertEx.Equal(4, all.Count, "替换清单不得物理删除旧批次条目");
                var old1After = all.Single(i => i.TaskItemId == old1.TaskItemId);
                AssertEx.False(old1After.IsActive, "旧批次条目应被逻辑撤销");
                AssertEx.Equal("替换清单（批次 " + r2.BatchId.Substring(0, 8) + "）", old1After.VoidReason);
                AssertEx.Equal(batch1.BatchId, old1After.ImportBatchId, "旧条目的导入批次不得被改写");
                AssertEx.Equal(oldOrigin1, old1After.OriginJson, "旧条目的来源基线不得被新批次覆盖");
                var old1Changes = env.S.Tasks.ListItemChanges(taskId).Where(c => c.TaskItemId == old1.TaskItemId).ToList();
                AssertEx.Equal(1, old1Changes.Count, "旧条目的个人变更记录应保留");
                AssertEx.Equal("替换前现场修订", old1Changes[0].Reason);
                AssertEx.Equal("旧版检查项目", old1After.ItemName, "旧条目来源层保持原文，替换前个人修订不覆盖来源内容");
                var old1EffU2 = ItemContentResolver.Effective(old1After, old1Changes, u2.UserId);
                AssertEx.Equal("旧版检查项目（个人修订）", old1EffU2.ItemName, "替换前的个人修订保留在修订层并进入修订人生效视图");
                var old1Origin = ItemOrigin.Parse(old1After.OriginJson);
                AssertEx.Equal("旧版检查项目", old1Origin.Values["检查项目"], "旧条目原文仍为旧版值");
                AssertEx.Equal("旧标准", old1Origin.Values["检查标准"]);
                AssertEx.Equal(1, old1Origin.BatchSeq);
                AssertEx.Equal(batch1.BatchId, old1Origin.BatchId);

                var old2After = all.Single(i => i.TaskItemId == old2.TaskItemId);
                AssertEx.False(old2After.IsActive);
                AssertEx.Equal(oldOrigin2, old2After.OriginJson);
                AssertEx.Equal("旧版保留项", ItemOrigin.Parse(old2After.OriginJson).Values["检查项目"]);
                AssertEx.Equal(batch1.BatchId, old2After.ImportBatchId);

                // 新批次作为新的来源版本进入（新 UUID、新批次序号与批次信息）
                var newItems = all.Where(i => i.IsActive).ToList();
                AssertEx.Equal(2, newItems.Count);
                var new1 = newItems.Single(i => i.CheckCode == "RP-001");
                AssertEx.NotEqual(old1.TaskItemId, new1.TaskItemId, "同编号新条目必须使用新 UUID");
                AssertEx.Equal(null, new1.CurrentStatus, "新条目状态从“未记录”开始，不继承旧条目");
                AssertEx.Equal(r2.BatchId, new1.ImportBatchId);
                var newOrigin1 = ItemOrigin.Parse(new1.OriginJson);
                AssertEx.Equal(2, newOrigin1.BatchSeq, "替换批次应为该任务第 2 批来源");
                AssertEx.Equal(ImportModes.ReplaceList, newOrigin1.BatchMode);
                AssertEx.Equal(r2.BatchId, newOrigin1.BatchId);
                AssertEx.Equal(p2.Sha256, newOrigin1.SourceFileSha256);
                AssertEx.Equal("新版检查项目 V2", newOrigin1.Values["检查项目"]);
                AssertEx.Equal("新标准 V2", newOrigin1.Values["检查标准"]);
                AssertEx.Equal("新备注", newOrigin1.Values["默认备注"]);
                AssertEx.Equal(0, env.S.Tasks.ListItemChanges(taskId).Count(c => c.TaskItemId == new1.TaskItemId), "新批次条目没有旧的个人变更记录");

                // 两个批次均可在批次表追溯
                var batches = env.S.Tasks.ListBatches(taskId);
                AssertEx.Equal(2, batches.Count, "替换后旧批次记录必须保留");
                var b1 = batches.Single(b => b.BatchId == batch1.BatchId);
                AssertEx.Equal(ImportModes.NewTask, b1.Mode);
                AssertEx.Equal(batch1.SourceFileSha256, b1.SourceFileSha256);
                AssertEx.Equal(batch1.SourceFileName, b1.SourceFileName);
                var b2 = batches.Single(b => b.BatchId == r2.BatchId);
                AssertEx.Equal(ImportModes.ReplaceList, b2.Mode);
                AssertEx.Equal(p2.Sha256, b2.SourceFileSha256);
                AssertEx.Equal(1, env.S.Tasks.ListItemEvents(old1.TaskItemId).Count(e => e.EventType == ItemEventTypes.Void), "旧条目应有撤销事件");
            }
        }

        private static void Origin_Consistency_Db_Report_Xlsx_Pdf()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("张伟", "E7401");
                var (u2, sid2) = env.NewUserAndLogin("李娜", "E7402");
                string taskId = TestData.CreateTask(env, u1, sid1, "OR-004", "来源基线一致性测试", "V1",
                    TestData.RowSpec("CS-001", "原始检查项目", "原始检查标准", "是", "原始备注", "机械", "OP10"),
                    TestData.RowSpec("CS-002", "保持原样项目", "标准B", "是", "", "机械", "OP20"));

                var cs1 = env.S.Tasks.ListItems(taskId).Single(i => i.CheckCode == "CS-001");
                string cs1Origin = cs1.OriginJson;
                env.Clock.Advance(TimeSpan.FromMinutes(2));
                var f1 = FieldsOf(cs1);
                f1.ItemName = "修订后检查项目";
                f1.CheckStandard = "修订后检查标准";
                f1.Supplement = "补充：以现场工艺卡为准";
                AssertEx.True(env.S.Execution.UpdateItem(u2, sid2, cs1.TaskItemId, f1, "现场工艺变更"));
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                var cs1Now = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == cs1.TaskItemId);
                var f2 = FieldsOf(cs1Now);
                f2.Supplement = "补充：复核时需核对工艺卡编号";
                AssertEx.True(env.S.Execution.UpdateItem(u1, sid1, cs1.TaskItemId, f2, "追加补充"));

                env.Clock.Advance(TimeSpan.FromMinutes(1));
                var manual = env.S.Execution.AddManualItem(u1, sid1, taskId, "现场新增：检查接地", "电气", "电工",
                    "接地电阻≤4Ω", true, "", "现场发现遗漏");
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                var fm = FieldsOf(manual);
                fm.CheckStandard = "接地电阻≤1Ω";
                AssertEx.True(env.S.Execution.UpdateItem(u1, sid1, manual.TaskItemId, fm, "按新规范修订"));

                // 数据库：来源基线与来源层内容均为原文（导入条目修订只进个人层），个人变更记录 3 条
                var dbItems = env.S.Tasks.ListItems(taskId);
                AssertEx.Equal(cs1Origin, dbItems.Single(i => i.TaskItemId == cs1.TaskItemId).OriginJson);
                AssertEx.Equal("原始检查项目", dbItems.Single(i => i.TaskItemId == cs1.TaskItemId).ItemName, "导入条目来源层内容保持只读");
                AssertEx.Equal("接地电阻≤4Ω", ItemOrigin.Parse(dbItems.Single(i => i.TaskItemId == manual.TaskItemId).OriginJson).Values["检查标准"]);
                var changes = env.S.Tasks.ListItemChanges(taskId);
                AssertEx.Equal(3, changes.Count);

                // 统一表达口径（界面 RowFactory 与 PDF/XLSX 共用同一格式化函数）
                var users = env.S.Tasks.UserMap();
                string expectedOriginCs1 = ItemContentFormatter.FormatOrigin(ItemOrigin.Parse(cs1Origin), users);
                string expectedChangesCs1 = ItemContentFormatter.FormatChanges(changes.Where(c => c.TaskItemId == cs1.TaskItemId).ToList(), users);
                AssertEx.Contains("来源基线（导入原文）", expectedOriginCs1);
                AssertEx.Contains("原始检查项目", expectedOriginCs1);
                AssertEx.Contains("原始检查标准", expectedOriginCs1);
                AssertEx.Contains("原始备注", expectedOriginCs1);
                AssertEx.Contains("张伟（E7401）", expectedOriginCs1);
                AssertEx.Contains("个人修订", expectedChangesCs1);
                AssertEx.Contains("李娜（E7402）", expectedChangesCs1);
                AssertEx.Contains("原始检查项目 → 修订后检查项目", expectedChangesCs1);
                AssertEx.Contains("原始检查标准 → 修订后检查标准", expectedChangesCs1);
                AssertEx.Contains("现场工艺变更", expectedChangesCs1);
                AssertEx.Contains("补充：以现场工艺卡为准", expectedChangesCs1);
                AssertEx.Contains("个人补充", expectedChangesCs1);
                AssertEx.Contains("追加补充", expectedChangesCs1);
                string expectedOriginManual = ItemContentFormatter.FormatOrigin(ItemOrigin.Parse(manual.OriginJson), users);
                AssertEx.Contains("个人新增基线", expectedOriginManual);
                AssertEx.Contains("接地电阻≤4Ω", expectedOriginManual);
                AssertEx.Contains("张伟（E7401）", expectedOriginManual);

                // 报告数据（PDF 渲染的同一输入）
                var data = env.S.Reports.BuildData(taskId, u1, "ARC-OR-04", env.S.Time.PeekNow(), "exp-consistency");
                var r1 = data.Items.Single(i => i.CheckCode == "CS-001");
                AssertEx.Equal(expectedOriginCs1, r1.OriginText, "报告数据中的来源基线应与统一口径一致");
                AssertEx.Equal(expectedChangesCs1, r1.ChangesText, "报告数据中的个人变更应与统一口径一致");
                AssertEx.Equal(2, r1.ChangeCount);
                // 内容两层模型：导出人 u1 只做过补充说明（无字段修订），其有效视图仍为来源原文；
                // 修订人 u2 的有效视图才体现修订后的内容。
                AssertEx.Equal("原始检查项目", r1.Name, "u1（未做字段修订）的报告有效内容应为来源原文");
                AssertEx.Equal("原始检查标准", r1.Standard);
                var dataU2 = env.S.Reports.BuildData(taskId, u2, "ARC-OR-04-U2", env.S.Time.PeekNow(), "exp-consistency-u2");
                var r1u2 = dataU2.Items.Single(i => i.CheckCode == "CS-001");
                AssertEx.Equal("修订后检查项目", r1u2.Name, "u2（修订人）的报告有效内容应体现其个人修订");
                AssertEx.Equal("修订后检查标准", r1u2.Standard);
                var rm = data.Items.Single(i => i.CheckCode == "MAN-001");
                AssertEx.Equal(expectedOriginManual, rm.OriginText);
                AssertEx.Equal(1, rm.ChangeCount);
                AssertEx.Contains("接地电阻≤4Ω → 接地电阻≤1Ω", rm.ChangesText);
                AssertEx.Contains("按新规范修订", rm.ChangesText);
                var r2 = data.Items.Single(i => i.CheckCode == "CS-002");
                AssertEx.Contains("保持原样项目", r2.OriginText, "未修订条目也应展示来源基线");
                AssertEx.Equal(string.Empty, r2.ChangesText);
                AssertEx.Equal(0, r2.ChangeCount);

                // XLSX 执行明细：检查明细列 + 个人变更记录表
                string xlsx = Path.Combine(env.Root, "origin_consistency.xlsx");
                env.S.ExcelExport.ExportExecutionDetailXlsx(taskId, u1, xlsx);
                using (var wb = new XLWorkbook(xlsx))
                {
                    var ws = wb.Worksheet("检查明细");
                    AssertEx.Equal("来源基线（导入原文 / 个人新增初始值）", ws.Cell(1, 17).GetString());
                    AssertEx.Equal("个人变更/补充记录", ws.Cell(1, 18).GetString());
                    var rows = ws.RowsUsed().Skip(1).ToList();
                    var row1 = rows.Single(r => r.Cell(1).GetString() == "CS-001");
                    AssertEx.Equal("原始检查项目", row1.Cell(4).GetString(), "检查明细应为导出人（u1，未做字段修订）的有效内容 = 来源原文");
                    AssertEx.Equal(expectedOriginCs1, row1.Cell(17).GetString(), "XLSX 来源基线应与界面/PDF 口径一致");
                    AssertEx.Equal(expectedChangesCs1, row1.Cell(18).GetString(), "XLSX 个人变更应与界面/PDF 口径一致");
                    var rowM = rows.Single(r => r.Cell(1).GetString() == "MAN-001");
                    AssertEx.Equal(expectedOriginManual, rowM.Cell(17).GetString());
                    AssertEx.Equal("接地电阻≤1Ω", rowM.Cell(5).GetString());
                    var row2 = rows.Single(r => r.Cell(1).GetString() == "CS-002");
                    AssertEx.Contains("保持原样项目", row2.Cell(17).GetString());
                    AssertEx.Equal("无个人变更/补充记录", row2.Cell(18).GetString());

                    AssertEx.True(wb.Worksheets.Contains("个人变更记录"), "执行明细应包含个人变更记录表");
                    var chWs = wb.Worksheet("个人变更记录");
                    var chRows = chWs.RowsUsed().Skip(1).ToList();
                    AssertEx.Equal(3, chRows.Count, "个人变更记录表应有 3 条记录");
                    var h1 = chRows[0];
                    AssertEx.Equal("个人修订", h1.Cell(4).GetString());
                    AssertEx.Contains("检查项目", h1.Cell(5).GetString());
                    AssertEx.Contains("检查标准", h1.Cell(5).GetString());
                    AssertEx.Contains("原始检查项目", h1.Cell(6).GetString(), "变更前完整快照应保留原始值（含来源基线原文）");
                    AssertEx.Contains("原始检查标准", h1.Cell(6).GetString());
                    AssertEx.Contains("修订后检查项目", h1.Cell(7).GetString(), "变更后完整快照应保留新值");
                    AssertEx.Contains("修订后检查标准", h1.Cell(7).GetString());
                    AssertEx.Equal("补充：以现场工艺卡为准", h1.Cell(8).GetString());
                    AssertEx.Equal("现场工艺变更", h1.Cell(9).GetString());
                    AssertEx.Equal("李娜", h1.Cell(10).GetString());
                    AssertEx.Equal("E7402", h1.Cell(11).GetString());
                    AssertEx.Equal("2", h1.Cell(12).GetString());
                    var h2 = chRows[1];
                    AssertEx.Equal("个人补充", h2.Cell(4).GetString());
                    AssertEx.Equal(string.Empty, h2.Cell(5).GetString());
                    AssertEx.Equal(h2.Cell(6).GetString(), h2.Cell(7).GetString(), "补充记录前后完整快照应一致");
                    AssertEx.Equal("补充：复核时需核对工艺卡编号", h2.Cell(8).GetString());
                    AssertEx.Equal("追加补充", h2.Cell(9).GetString());
                    AssertEx.Equal("张伟", h2.Cell(10).GetString());
                    var h3 = chRows[2];
                    AssertEx.Equal("个人修订", h3.Cell(4).GetString());
                    AssertEx.Contains("接地电阻≤4Ω", h3.Cell(6).GetString());
                    AssertEx.Contains("接地电阻≤1Ω", h3.Cell(7).GetString());
                    AssertEx.Equal("张伟", h3.Cell(10).GetString());
                    AssertEx.Equal("E7401", h3.Cell(11).GetString());
                }

                // PDF：导出使用的数据与报告数据一致，且 PDF 真实生成并通过 SHA-256 回执
                string pdfPath;
                ReportData used;
                var exp = env.S.Reports.Export(taskId, u1, "ARC-OR-04", sid1, out pdfPath, out used);
                AssertEx.True(File.Exists(pdfPath), "PDF 应成功生成");
                AssertEx.Equal(exp.PdfSha256, Sha256Helper.ComputeFile(pdfPath), "PDF 文件 SHA-256 应与回执一致");
                var ur1 = used.Items.Single(i => i.CheckCode == "CS-001");
                AssertEx.Equal(expectedOriginCs1, ur1.OriginText, "PDF 渲染输入的来源基线应与统一口径一致");
                AssertEx.Equal(expectedChangesCs1, ur1.ChangesText, "PDF 渲染输入的个人变更应与统一口径一致");
                var urm = used.Items.Single(i => i.CheckCode == "MAN-001");
                AssertEx.Equal(expectedOriginManual, urm.OriginText);
                AssertEx.Contains("接地电阻≤4Ω → 接地电阻≤1Ω", urm.ChangesText);
                try
                {
                    File.Copy(pdfPath, Path.Combine(Path.GetTempPath(), "FieldLog_Tests_Origin_Sample.pdf"), true);
                    File.Copy(xlsx, Path.Combine(Path.GetTempPath(), "FieldLog_Tests_Origin_Sample.xlsx"), true);
                }
                catch
                {
                }
            }
        }

        private static void Updates_SharedAcrossAccounts()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("张伟", "E7501");
                var (u2, sid2) = env.NewUserAndLogin("李娜", "E7502");
                string taskId = TestData.CreateTask(env, u1, sid1, "OR-005", "更新履历共享测试", "V1",
                    TestData.RowSpec("OR-050", "原始检查项", "", "是"));

                string file = Path.Combine(env.Root, "vision_pkg_1.1.zip");
                File.WriteAllText(file, "vision package v1.1");
                string sha = Sha256Helper.ComputeFile(file);
                var upd1 = env.S.Updates.Add(u1, sid1, taskId, new SoftwareUpdate
                {
                    SoftwareName = "视觉检测软件",
                    OldVersion = "1.0",
                    NewVersion = "1.1",
                    UpdateContent = "初始安装",
                    Result = "成功",
                    Remark = "首次安装"
                }, file);
                string upd1At = upd1.OperatedAtUtc;

                env.Clock.Advance(TimeSpan.FromMinutes(10));
                var upd2 = env.S.Updates.Add(u2, sid2, taskId, new SoftwareUpdate
                {
                    SoftwareName = "PLC 编程工具",
                    OldVersion = "2.0",
                    NewVersion = "2.1",
                    UpdateContent = "补丁升级",
                    Result = "成功"
                }, "");
                string upd2At = upd2.OperatedAtUtc;

                // 两个本地账号看到完全相同的全部更新条目（不按登录账号隔离）
                for (int round = 0; round < 2; round++)
                {
                    var list = env.S.Tasks.ListUpdates(taskId);
                    AssertEx.Equal(2, list.Count, "同一数据目录下所有本地账号均可查看全部更新条目");
                    AssertEx.True(list.Any(x => x.UpdateId == upd1.UpdateId && x.OperatorUserId == u1.UserId && x.OperatedAtUtc == upd1At && x.SourceFileSha256 == sha));
                    AssertEx.True(list.Any(x => x.UpdateId == upd2.UpdateId && x.OperatorUserId == u2.UserId && x.OperatedAtUtc == upd2At));
                    var users = env.S.Tasks.UserMap();
                    AssertEx.Equal("张伟", users[list.Single(x => x.UpdateId == upd1.UpdateId).OperatorUserId].Name);
                    AssertEx.Equal("E7501", users[list.Single(x => x.UpdateId == upd1.UpdateId).OperatorUserId].EmployeeNo);
                    AssertEx.Equal("李娜", users[list.Single(x => x.UpdateId == upd2.UpdateId).OperatorUserId].Name);
                    AssertEx.Equal("E7502", users[list.Single(x => x.UpdateId == upd2.UpdateId).OperatorUserId].EmployeeNo);
                    AssertEx.Equal(0, env.S.Tasks.ListUpdateHistory(taskId).Count, "新增时无修改历史");
                }

                // 账号 2 修改账号 1 新增的记录：保留原始操作人/时间，并写入变更历史（操作人=账号2）
                env.Clock.Advance(TimeSpan.FromMinutes(3));
                var before = env.S.Tasks.ListUpdates(taskId).Single(x => x.UpdateId == upd1.UpdateId);
                var edit = new SoftwareUpdate
                {
                    SoftwareName = before.SoftwareName,
                    OldVersion = before.OldVersion,
                    NewVersion = "1.2",
                    UpdateContent = before.UpdateContent,
                    OldProductModel = before.OldProductModel,
                    NewProductModel = before.NewProductModel,
                    InstallPath = before.InstallPath,
                    BackupPath = before.BackupPath,
                    Result = before.Result,
                    Remark = "首次安装；现场补丁"
                };
                AssertEx.True(env.S.Updates.Update(u2, sid2, upd1.UpdateId, edit, "现场确认版本号录入笔误", "补充：已回滚测试通过"));
                var after1 = env.S.Tasks.ListUpdates(taskId).Single(x => x.UpdateId == upd1.UpdateId);
                AssertEx.Equal("1.2", after1.NewVersion, "当前生效值为修订后的版本");
                AssertEx.Equal("首次安装；现场补丁", after1.Remark);
                AssertEx.Equal(2, after1.Version);
                AssertEx.Equal(u1.UserId, after1.OperatorUserId, "原新增操作人不得被改写");
                AssertEx.Equal(upd1At, after1.OperatedAtUtc, "原新增时间不得被改写");
                AssertEx.Equal(sha, after1.SourceFileSha256, "原文件 SHA-256 不得被改写");
                AssertEx.Equal(u2.UserId, after1.UpdatedBy);
                AssertEx.Equal(TimeText.ToUtcText(env.Clock.UtcNow), after1.UpdatedAtUtc);

                var hist = env.S.Tasks.ListUpdateHistory(taskId);
                AssertEx.Equal(1, hist.Count);
                AssertEx.Equal(ItemChangeTypes.Revision, hist[0].ChangeType);
                AssertEx.Equal(u2.UserId, hist[0].OperatorUserId, "修改历史必须记录实际操作人");
                AssertEx.Equal(sid2, hist[0].SessionId);
                AssertEx.Equal("现场确认版本号录入笔误", hist[0].Reason);
                AssertEx.Equal("补充：已回滚测试通过", hist[0].Supplement);
                AssertEx.Contains("新版本", hist[0].ChangedFields);
                AssertEx.Contains("备注", hist[0].ChangedFields);
                AssertEx.Contains("1.1", hist[0].BeforeJson, "历史应保留完整旧值");
                AssertEx.Contains("1.2", hist[0].AfterJson, "历史应保留完整新值");
                AssertEx.Equal(2, hist[0].VersionAfter);

                // 账号 1 对账号 2 可见的同一条记录仅追加补充说明：同样生成历史，不覆盖前一条
                env.Clock.Advance(TimeSpan.FromMinutes(2));
                var after1b = env.S.Tasks.ListUpdates(taskId).Single(x => x.UpdateId == upd1.UpdateId);
                var edit2 = new SoftwareUpdate
                {
                    SoftwareName = after1b.SoftwareName,
                    OldVersion = after1b.OldVersion,
                    NewVersion = after1b.NewVersion,
                    UpdateContent = after1b.UpdateContent,
                    OldProductModel = after1b.OldProductModel,
                    NewProductModel = after1b.NewProductModel,
                    InstallPath = after1b.InstallPath,
                    BackupPath = after1b.BackupPath,
                    Result = after1b.Result,
                    Remark = after1b.Remark
                };
                AssertEx.True(env.S.Updates.Update(u1, sid1, upd1.UpdateId, edit2, "补充说明", "补充：现场留档截图见附件"));
                var after2 = env.S.Tasks.ListUpdates(taskId).Single(x => x.UpdateId == upd1.UpdateId);
                AssertEx.Equal(3, after2.Version);
                AssertEx.Equal(u1.UserId, after2.OperatorUserId, "原新增操作人仍保持不变");
                var hist2 = env.S.Tasks.ListUpdateHistory(taskId);
                AssertEx.Equal(2, hist2.Count, "追加补充不得覆盖已有修改历史");
                AssertEx.Equal(ItemChangeTypes.Supplement, hist2[1].ChangeType);
                AssertEx.Equal(u1.UserId, hist2[1].OperatorUserId);
                AssertEx.Equal("补充：现场留档截图见附件", hist2[1].Supplement);
                AssertEx.Equal(string.Empty, hist2[1].ChangedFields);
                AssertEx.Equal(hist2[1].BeforeJson, hist2[1].AfterJson);

                // 无变化不产生历史
                AssertEx.False(env.S.Updates.Update(u2, sid2, upd1.UpdateId, edit2, "无变化", ""));
                AssertEx.Equal(2, env.S.Tasks.ListUpdateHistory(taskId).Count);

                // 任一账号再次读取：列表与历史完整且一致（不因切换账号隐藏他人记录）
                var finalList = env.S.Tasks.ListUpdates(taskId);
                AssertEx.Equal(2, finalList.Count);
                AssertEx.True(finalList.Any(x => x.OperatorUserId == u1.UserId && x.UpdateId == upd1.UpdateId));
                AssertEx.True(finalList.Any(x => x.OperatorUserId == u2.UserId && x.UpdateId == upd2.UpdateId));
                var usersFinal = env.S.Tasks.UserMap();
                var la = SoftwareUpdateHistoryFormatter.FormatAll(hist2, usersFinal);
                AssertEx.Contains("李娜（E7502）", la);
                AssertEx.Contains("张伟（E7501）", la);
                AssertEx.Contains("个人修订", la);
                AssertEx.Contains("个人补充", la);
                AssertEx.Contains("1.1 → 1.2", la);
                long editAudit = env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'SoftwareUpdateEdit';"));
                AssertEx.Equal(2L, editAudit, "每次修改/补充均写入审计历史");

                // 报告数据中同样可见其他账号创建的更新记录与修改历史
                var data = env.S.Reports.BuildData(taskId, u1, "ARC-OR-05", env.S.Time.PeekNow(), "exp-upd");
                AssertEx.Equal(2, data.Updates.Count, "报告应列出全部账号新增的更新记录");
                AssertEx.True(data.Updates.Any(x => x.SoftwareName == "PLC 编程工具" && x.OperatorText.Contains("李娜")), "报告应保留另一账号新增记录及操作人");
                var ru = data.Updates.Single(x => x.SoftwareName == "视觉检测软件");
                AssertEx.Contains("张伟（E7501）", ru.OperatorText);
                AssertEx.Contains("修改/补充历史", ru.Remark);
                AssertEx.Contains("李娜（E7502）", ru.Remark);
                AssertEx.Contains("补充：现场留档截图见附件", ru.Remark);
            }
        }
    }
}
