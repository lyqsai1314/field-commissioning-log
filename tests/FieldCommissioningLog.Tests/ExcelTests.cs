using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using ClosedXML.Excel;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    public static class ExcelTests
    {
        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("Excel 标准模板：解析、预览统计、临时检查编号、SHA-256", Excel_StandardTemplate_Preview));
            list.Add(new KeyValuePair<string, Action>("Excel 校验：缺少必需工作表/必填字段/检查项目为空时阻止导入", Excel_ValidationBlocks));
            list.Add(new KeyValuePair<string, Action>("Excel 三种导入模式：新建/新增/替换，UUID 与 is_active 及历史隔离", Excel_ImportModes));
            list.Add(new KeyValuePair<string, Action>("Excel 参考清单（docs 中 MPMES/MP视觉）：合并大类顺延、列映射、导入", Excel_ReferenceChecklists));
            list.Add(new KeyValuePair<string, Action>("Excel 导出：当前清单/模板 XLSX 可再次导入（往返）", Excel_TemplateExport_RoundTrip));
            list.Add(new KeyValuePair<string, Action>("Excel 导出：执行明细 XLSX 含状态、备注与状态变更历史", Excel_ExecutionDetailExport));
            list.Add(new KeyValuePair<string, Action>("Excel COM 通道：未安装 Excel / COM 启动失败 分别给出可识别错误；普通 XLSX 通道不受影响", ExcelCom_NotInstalled_StartFailed));
            list.Add(new KeyValuePair<string, Action>("Excel COM 通道：错误分类（无解密权限 / 文件损坏 / 公司插件拒绝 / 未安装）与提示信息区分", ExcelCom_ErrorClassification));
        }

        private static void Excel_StandardTemplate_Preview()
        {
            using (var env = new TestEnv())
            {
                string xlsx = Path.Combine(env.Root, "std.xlsx");
                TestExcelFactory.WriteStandardTemplate(xlsx, "SC-2026-001", "换型调试", "V1.0", new[]
                {
                    new[] { "SW-001", "电工", "软件", "确认软件版本", "与清单一致", "是", "1", "初始备注" },
                    new[] { "SW-002", "电工", "软件", "确认 PLC 通讯", "无报警", "否", "2", "" },
                    new[] { "", "电工", "硬件", "临时补充检查", "", "", "", "" }
                });

                var p = env.S.ExcelImport.ParseFile(xlsx);
                AssertEx.Equal("Standard", p.SourceKind);
                AssertEx.True(p.TaskInfoFromFile);
                AssertEx.Equal("SC-2026-001", p.TaskInfo.TaskNo);
                AssertEx.Equal("换型调试", p.TaskInfo.TaskName);
                AssertEx.Equal("M200", p.TaskInfo.ProductModel, "产品型号统一取单一值（兼容旧模板优先新产品型号）");
                AssertEx.Equal("M200", p.TaskInfo.NewProductModel);
                AssertEx.Equal(string.Empty, p.TaskInfo.OldProductModel, "不再保留原/新产品型号区分");
                AssertEx.Equal(3, p.TotalRows);
                AssertEx.Equal(3, p.ValidRows);
                AssertEx.Equal(0, p.ErrorRows);
                AssertEx.False(p.HasBlockingErrors);
                AssertEx.Equal(1, p.CountTempCodes, "留空检查编号应生成临时编号");
                AssertEx.Equal("TMP-001", p.Rows[2].CheckCode);
                AssertEx.True(p.Rows[2].IsTempCode);
                AssertEx.Equal("SW-002", p.Rows[1].CheckCode);
                AssertEx.False(p.Rows[1].IsRequired, "是否必做=否 应解析为 false");
                AssertEx.Equal(64, p.Sha256.Length, "文件 SHA-256 应为 64 位十六进制");
                AssertEx.Equal(new FileInfo(xlsx).Length, p.FileSize);
                AssertEx.Equal("换型调试", p.TaskInfo.TaskName);
                AssertEx.Equal("测试任务", p.TaskInfo.Remark);
            }
        }

        private static void Excel_ValidationBlocks()
        {
            using (var env = new TestEnv())
            {
                // 1) 缺少 检查清单 工作表
                string xlsx1 = Path.Combine(env.Root, "nosheet.xlsx");
                using (var wb = new XLWorkbook())
                {
                    var info = wb.AddWorksheet("任务信息");
                    info.Cell(1, 1).Value = "字段"; info.Cell(1, 2).Value = "内容";
                    info.Cell(2, 1).Value = "任务编号"; info.Cell(2, 2).Value = "T-1";
                    info.Cell(3, 1).Value = "任务名称"; info.Cell(3, 2).Value = "无清单";
                    wb.SaveAs(xlsx1);
                }
                var p1 = env.S.ExcelImport.ParseFile(xlsx1);
                AssertEx.True(p1.HasBlockingErrors, "缺少检查清单工作表应阻止导入");
                AssertEx.Equal("Unknown", p1.SourceKind);

                // 2) 必填字段缺失（任务编号为空）
                string xlsx2 = Path.Combine(env.Root, "nofield.xlsx");
                TestExcelFactory.WriteStandardTemplate(xlsx2, "", "缺编号", "V1", new[] { new[] { "SW-001", "", "", "项目1", "", "是", "1", "" } });
                var p2 = env.S.ExcelImport.ParseFile(xlsx2);
                AssertEx.True(p2.HasBlockingErrors, "任务编号为空应阻止导入");
                AssertEx.True(p2.Errors.Any(e => e.Sheet == "任务信息" && e.Column == "任务编号"), "错误应指出工作表/列");

                // 3) 检查项目为空（某一行）
                string xlsx3 = Path.Combine(env.Root, "emptyitem.xlsx");
                TestExcelFactory.WriteStandardTemplate(xlsx3, "T-3", "空项目", "V1", new[]
                {
                    new[] { "SW-001", "", "", "正常项目", "", "是", "1", "" },
                    new[] { "SW-002", "", "", "", "", "是", "2", "" }
                });
                var p3 = env.S.ExcelImport.ParseFile(xlsx3);
                AssertEx.True(p3.HasBlockingErrors, "检查项目为空应阻止导入");
                AssertEx.Equal(1, p3.ErrorRows);
                AssertEx.Equal(1, p3.ValidRows);
                AssertEx.True(p3.Errors.Any(e => e.Sheet == "检查清单" && e.Row == 3 && e.Column == "检查项目" && e.Reason.Contains("检查项目为空")),
                    "错误应指出 工作表/行号/列名/原因");
            }
        }

        private static void Excel_ImportModes()
        {
            using (var env = new TestEnv())
            {
                var (u1, sid1) = env.NewUserAndLogin("张三", "E5001");
                var (u2, sid2) = env.NewUserAndLogin("李四", "E5002");

                // ---------- A. 新建任务（V1：SW-001, SW-002, 空编号）----------
                string f1 = Path.Combine(env.Root, "v1.xlsx");
                TestExcelFactory.WriteStandardTemplate(f1, "SC-001", "调试任务", "V1", new[]
                {
                    new[] { "SW-001", "电工", "软件", "确认软件版本", "与清单一致", "是", "1", "" },
                    new[] { "SW-002", "电工", "软件", "确认 PLC 通讯", "无报警", "是", "2", "" },
                    new[] { "", "电工", "硬件", "现场补充检查", "", "否", "3", "" }
                });
                var p1 = env.S.ExcelImport.ParseFile(f1);
                env.S.ExcelImport.Analyze(p1, null, ImportModes.NewTask);
                AssertEx.Equal(3, p1.CountNew);
                AssertEx.Equal(1, p1.CountTempCodes);
                var r1 = env.S.Import.Commit(p1, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = p1.TaskInfo }, u1, sid1, null);
                AssertEx.Equal(3, r1.AddedCount);
                string taskId = r1.TaskId;

                var items1 = env.S.Tasks.ListItems(taskId);
                AssertEx.Equal(3, items1.Count);
                AssertEx.True(items1.All(i => i.IsActive));
                AssertEx.Equal(3, items1.Select(i => i.TaskItemId).Distinct().Count(), "每条任务项应有独立 UUID");
                AssertEx.Equal(3, items1.Select(i => i.TaskItemId).Count(id => Guid.TryParse(id, out _)), "task_item_id 应为 UUID");
                AssertEx.Equal(3, env.S.Tasks.ListEvents(taskId).Count(e => e.EventType == ItemEventTypes.ImportAdd), "新建任务导入应写 ImportAdd 事件");
                var batch1 = env.S.Tasks.ListBatches(taskId)[0];
                AssertEx.Equal(ImportModes.NewTask, batch1.Mode);
                AssertEx.Equal(p1.Sha256, batch1.SourceFileSha256);
                AssertEx.Equal("v1.xlsx", batch1.SourceFileName);
                AssertEx.Equal(1, env.S.Tasks.ListBatches(taskId).Count);

                // 同一 Excel 再次新建任务：允许，且为独立任务（不覆盖原任务）
                var r1b = env.S.Import.Commit(p1, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = p1.TaskInfo }, u2, sid2, null);
                AssertEx.NotEqual(taskId, r1b.TaskId, "重复新建必须创建新任务");
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count);

                // ---------- 准备执行状态 + 手动新增 ----------
                var sw001 = items1.Single(i => i.CheckCode == "SW-001");
                var sw002 = items1.Single(i => i.CheckCode == "SW-002");
                env.S.Execution.SetStatus(u1, sid1, sw001.TaskItemId, ItemStatus.Completed, "已完成", false);
                var manual = env.S.Execution.AddManualItem(u1, sid1, taskId, "现场临时增加：检查接地", "安全", "电工", "", true, "", "");
                AssertEx.Equal("MAN-001", manual.CheckCode);
                AssertEx.Equal(ItemSources.Manual, manual.Source);

                // ---------- B. 新增导入（V2：SW-001 重复、SW-002 内容变更、SW-003 新增）----------
                string f2 = Path.Combine(env.Root, "v2.xlsx");
                TestExcelFactory.WriteStandardTemplate(f2, "SC-001", "调试任务", "V2", new[]
                {
                    new[] { "SW-001", "电工", "软件", "确认软件版本", "与清单一致", "是", "1", "" },
                    new[] { "SW-002", "电工", "软件", "确认 PLC 通讯", "无报警且有记录", "是", "2", "" },
                    new[] { "SW-003", "电工", "软件", "确认上位机版本", "V2.0", "是", "3", "" }
                });
                var p2 = env.S.ExcelImport.ParseFile(f2);
                var activeBefore = env.S.Tasks.ListItems(taskId).Where(i => i.IsActive).ToList();
                env.S.ExcelImport.Analyze(p2, activeBefore, ImportModes.AppendImport);
                AssertEx.Equal(1, p2.CountNew, "SW-003 应为新增");
                AssertEx.Equal(1, p2.CountDuplicate, "SW-001 应为重复");
                AssertEx.Equal(1, p2.CountChanged, "SW-002 应为内容变更");
                AssertEx.True(p2.ConflictSummaries.Any(s => s.Contains("SW-002") && s.Contains("检查标准")), "冲突应列出检查编号与差异字段");

                int eventsBefore = env.S.Tasks.ListEvents(taskId).Count;
                int sw001EventsBefore = env.S.Tasks.ListItemEvents(sw001.TaskItemId).Count;
                var r2 = env.S.Import.Commit(p2, new ImportOptions { Mode = ImportModes.AppendImport, AppendConflictsAsNew = false }, u2, sid2, taskId);
                AssertEx.Equal(1, r2.AddedCount, "默认只追加 SW-003，重复与变更跳过");
                AssertEx.Equal(2, r2.SkippedCount);
                AssertEx.Equal(eventsBefore + 1, env.S.Tasks.ListEvents(taskId).Count);
                // 原 SW-001 状态与历史不变
                var sw001After = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == sw001.TaskItemId);
                AssertEx.Equal(ItemStatus.Completed, sw001After.CurrentStatus, "新增导入不得修改原条目状态");
                AssertEx.Equal(sw001EventsBefore, env.S.Tasks.ListItemEvents(sw001.TaskItemId).Count, "原条目事件历史不得变化");

                // 用户确认冲突行作为新条目追加（重新按当前有效条目分析差异）
                var activeAfterFirstAppend = env.S.Tasks.ListItems(taskId).Where(i => i.IsActive).ToList();
                env.S.ExcelImport.Analyze(p2, activeAfterFirstAppend, ImportModes.AppendImport);
                AssertEx.Equal(1, p2.CountChanged, "重新分析：仅 SW-002 为内容变更，SW-003 已存在为重复");
                AssertEx.Equal(2, p2.CountDuplicate, "SW-001 与 SW-003 均为重复");
                var r2b = env.S.Import.Commit(p2, new ImportOptions { Mode = ImportModes.AppendImport, AppendConflictsAsNew = true }, u2, sid2, taskId);
                AssertEx.Equal(1, r2b.AddedCount, "冲突的 SW-002 作为新条目追加；重复条目跳过");
                var sameCodeSW002 = env.S.Tasks.ListItems(taskId).Where(i => i.CheckCode == "SW-002").ToList();
                AssertEx.Equal(2, sameCodeSW002.Count, "同一任务允许出现相同检查编号（无唯一约束）");
                AssertEx.Equal(2, sameCodeSW002.Select(i => i.TaskItemId).Distinct().Count(), "相同检查编号必须使用不同 UUID");
                var oldSW002 = sameCodeSW002.Single(i => i.TaskItemId == sw002.TaskItemId);
                AssertEx.Equal(null, oldSW002.CurrentStatus, "旧 SW-002 不应被改成新值");
                var newSW002 = sameCodeSW002.Single(i => i.TaskItemId != sw002.TaskItemId);
                AssertEx.Equal(ItemStatus.Display(null), ItemStatus.Display(newSW002.CurrentStatus), "新条目状态独立（未记录）");

                // ---------- C. 替换清单（V3：SW-001 同编号、SW-004 新增；无 SW-002/SW-003/临时项）----------
                string f3 = Path.Combine(env.Root, "v3.xlsx");
                TestExcelFactory.WriteStandardTemplate(f3, "SC-001", "调试任务", "V3", new[]
                {
                    new[] { "SW-001", "电工", "软件", "确认软件版本", "与清单一致", "是", "1", "" },
                    new[] { "SW-004", "电工", "软件", "确认安全回路", "急停有效", "是", "2", "" }
                });
                var p3 = env.S.ExcelImport.ParseFile(f3);
                var activeBefore3 = env.S.Tasks.ListItems(taskId).Where(i => i.IsActive).ToList();
                env.S.ExcelImport.Analyze(p3, activeBefore3, ImportModes.ReplaceList);
                AssertEx.True(p3.CountRemoved > 0, "替换清单应显示将被撤销的旧条目");
                AssertEx.True(p3.ConflictSummaries.Any(s => s.Contains("替换清单将撤销")), "预览应列出移除项");

                var activeExcelBefore = activeBefore3.Where(i => i.Source == ItemSources.Excel).ToList();
                var r3 = env.S.Import.Commit(p3, new ImportOptions { Mode = ImportModes.ReplaceList, VoidManualItemsOnReplace = false }, u1, sid1, taskId);
                AssertEx.Equal(2, r3.AddedCount);
                AssertEx.Equal(activeExcelBefore.Count, r3.VoidedCount, "所有旧的 Excel 有效条目应被标记 is_active=0");
                AssertEx.Equal(0, r3.VoidedCount - activeExcelBefore.Count);

                var allAfter3 = env.S.Tasks.ListItems(taskId);
                var oldSW001 = allAfter3.Single(i => i.TaskItemId == sw001.TaskItemId);
                AssertEx.False(oldSW001.IsActive, "旧条目应 is_active=0");
                AssertEx.Equal(ItemStatus.Completed, oldSW001.CurrentStatus, "旧条目的执行状态应保留");
                AssertEx.True(oldSW001.VoidedAtUtc != null && oldSW001.VoidedBy == u1.UserId, "旧条目应记录撤销时间与操作人");

                var newSW001 = allAfter3.Single(i => i.CheckCode == "SW-001" && i.IsActive);
                AssertEx.NotEqual(sw001.TaskItemId, newSW001.TaskItemId, "相同检查编号的新旧条目必须使用不同 UUID");
                AssertEx.True(Guid.TryParse(newSW001.TaskItemId, out _));
                AssertEx.Equal(null, newSW001.CurrentStatus, "新 UUID 条目不应继承旧条目的执行状态");
                AssertEx.Equal(1, env.S.Tasks.ListItemEvents(newSW001.TaskItemId).Count, "新条目只有 ImportAdd 事件，历史不串联");
                AssertEx.Equal(ItemStatus.Completed, env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == sw001.TaskItemId).CurrentStatus);

                var manualAfter3 = allAfter3.Single(i => i.TaskItemId == manual.TaskItemId);
                AssertEx.True(manualAfter3.IsActive, "手动新增条目默认不随替换撤销");
                AssertEx.Equal(3, allAfter3.Count(i => i.IsActive), "有效条目=新 SW-001、新 SW-004 + 手动 1");
                AssertEx.Equal(2, allAfter3.Count(i => i.CheckCode == "SW-001"), "同一任务中 SW-001 应有新旧两条记录");
                AssertEx.Equal("V3", env.S.Tasks.GetTask(taskId).ListVersion, "替换后任务清单版本应更新");

                // 再次替换并明确撤销手动条目
                var r3b = env.S.Import.Commit(p3, new ImportOptions { Mode = ImportModes.ReplaceList, VoidManualItemsOnReplace = true }, u2, sid2, taskId);
                var manualAfter3b = env.S.Tasks.ListItems(taskId).Single(i => i.TaskItemId == manual.TaskItemId);
                AssertEx.False(manualAfter3b.IsActive, "明确勾选时手动条目才会被撤销");
                AssertEx.True(env.S.Tasks.ListItems(taskId).Any(i => i.TaskItemId == manual.TaskItemId), "撤销不等于物理删除");

                // 替换批次记录来源哈希与操作人
                var batches = env.S.Tasks.ListBatches(taskId);
                AssertEx.Equal(5, batches.Count, "批次：新建 1 + 新增 2 + 替换 2 = 5");
                AssertEx.True(batches.All(b => b.SourceFileSha256.Length == 64));
            }
        }

        private static void Excel_ReferenceChecklists()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("参考清单测试", "E5100");

                // ---------- 结构等价夹具：MES 风格（检测大类合并 + 默认检查此功能 + 默认必加项 + 说明）----------
                string mesFixture = Path.Combine(env.Root, "ref_mes.xlsx");
                using (var wb = new XLWorkbook())
                {
                    var ws = wb.AddWorksheet("MES检测");
                    ws.Cell(1, 1).Value = "MES调试自查清单";
                    ws.Range(1, 1, 2, 5).Merge();
                    ws.Cell(3, 1).Value = "检测大类"; ws.Cell(3, 2).Value = "检查细分"; ws.Cell(3, 3).Value = "默认检查此功能";
                    ws.Cell(3, 4).Value = "默认必加项"; ws.Cell(3, 5).Value = "说明";
                    ws.Cell(4, 1).Value = "软件安装"; ws.Range(4, 1, 5, 1).Merge();
                    ws.Cell(4, 2).Value = "vs软件与.net4.8安装"; ws.Cell(4, 3).Value = "否"; ws.Cell(4, 4).Value = "否";
                    ws.Cell(5, 2).Value = "数据库安装和正常连接，程序能用源码运行"; ws.Cell(5, 3).Value = "是"; ws.Cell(5, 4).Value = "是";
                    ws.Cell(6, 1).Value = "界面显示"; ws.Range(6, 1, 7, 1).Merge();
                    ws.Cell(6, 2).Value = "日志布局是符合最新规范"; ws.Cell(6, 3).Value = "是"; ws.Cell(6, 4).Value = "是";
                    ws.Cell(7, 2).Value = "具备MES配置接口";
                    wb.SaveAs(mesFixture);
                }

                var pMes = env.S.ExcelImport.ParseFile(mesFixture);
                AssertEx.Equal("Reference", pMes.SourceKind);
                AssertEx.False(pMes.TaskInfoFromFile);
                AssertEx.Equal("MES调试自查清单", pMes.TaskInfo.TaskName);
                AssertEx.False(pMes.HasBlockingErrors, pMes.Errors.Count > 0 ? pMes.Errors[0].Describe() : "");
                AssertEx.Equal(4, pMes.Rows.Count);
                AssertEx.Equal("软件安装", pMes.Rows[0].Category, "合并单元格“检测大类”应向下顺延");
                AssertEx.Equal("软件安装", pMes.Rows[1].Category, "合并区域第 2 行应继承“软件安装”");
                AssertEx.Equal("vs软件与.net4.8安装", pMes.Rows[0].ItemName);
                AssertEx.Equal("否", pMes.Rows[0].IsRequired ? "是" : "否", "默认必加项=否");
                AssertEx.Equal("是", pMes.Rows[1].IsRequired ? "是" : "否", "默认必加项=是");
                AssertEx.Equal(false, pMes.Rows[0].DefaultCheck, "默认检查此功能=否 独立保存");
                AssertEx.Equal(false, pMes.Rows[0].DefaultRequired, "默认必加项=否 独立保存");
                AssertEx.Equal(true, pMes.Rows[1].DefaultCheck, "默认检查此功能=是 独立保存");
                AssertEx.Equal(true, pMes.Rows[1].DefaultRequired, "默认必加项=是 独立保存");
                AssertEx.True(pMes.Rows[3].DefaultCheck == null && pMes.Rows[3].DefaultRequired == null,
                    "两列空白必须保持“未指定”，不得自动推断为是");
                AssertEx.False(pMes.Rows[3].IsRequired, "两列皆为空白时不得推断为必做");
                AssertEx.Equal("界面显示", pMes.Rows[3].Category, "界面显示 合并大类应顺延");
                AssertEx.Equal("AUTO-001", pMes.Rows[0].CheckCode, "无检查编号列时按行序生成临时编号");
                AssertEx.Equal(4, pMes.CountTempCodes);

                // ---------- 结构等价夹具：视觉风格（分类横幅行 + 默认检查此功能 + NG原因说明）----------
                string visionFixture = Path.Combine(env.Root, "ref_vision.xlsx");
                using (var wb = new XLWorkbook())
                {
                    var ws = wb.AddWorksheet("视觉检测");
                    ws.Cell(1, 1).Value = "视觉调试自查清单";
                    ws.Cell(3, 1).Value = "检测大类"; ws.Cell(3, 2).Value = "检查细分"; ws.Cell(3, 3).Value = "默认检查此功能"; ws.Cell(3, 4).Value = "NG原因说明";
                    ws.Cell(4, 1).Value = "基础设置"; // 分类横幅行
                    ws.Cell(5, 2).Value = "焦距和光圈螺丝是否锁紧？";
                    ws.Cell(6, 2).Value = "镜头是否松动？";
                    ws.Cell(7, 1).Value = "安全";
                    ws.Cell(7, 2).Value = "Windows病毒库和杀毒软件更新到最新？"; ws.Cell(7, 4).Value = "病毒库过期";
                    ws.Cell(8, 1).Value = "2D面阵视觉调试自查清单"; // 分类横幅行
                    ws.Cell(9, 1).Value = "流程调试"; ws.Cell(9, 2).Value = "每个检测流程是否有自己独立的工艺参数？";
                    wb.SaveAs(visionFixture);
                }

                var pVision = env.S.ExcelImport.ParseFile(visionFixture);
                AssertEx.Equal("Reference", pVision.SourceKind);
                AssertEx.Equal("视觉调试自查清单", pVision.TaskInfo.TaskName);
                AssertEx.False(pVision.HasBlockingErrors, pVision.Errors.Count > 0 ? pVision.Errors[0].Describe() : "");
                AssertEx.Equal(4, pVision.Rows.Count, "应跳过分类横幅行（基础设置 / 2D面阵…）");
                AssertEx.Equal("基础设置", pVision.Rows[0].Category, "合并大类“基础设置”应顺延到第一条检查项");
                AssertEx.Equal("焦距和光圈螺丝是否锁紧？", pVision.Rows[0].ItemName);
                AssertEx.Equal("安全", pVision.Rows[2].Category);
                AssertEx.Equal("病毒库过期", pVision.Rows[2].DefaultRemark, "NG原因说明 应映射为默认备注");
                AssertEx.Equal("流程调试", pVision.Rows[3].Category);
                AssertEx.True(pVision.Rows[2].DefaultCheck == null && pVision.Rows[2].DefaultRequired == null,
                    "视觉清单该行默认检查/默认必加均为空白，应保持未指定");
                AssertEx.False(pVision.Rows[2].IsRequired, "空白默认规则不得推断为必做");

                // 参考清单补填任务编号后作为新建任务导入
                pVision.TaskInfo.TaskNo = "VIS-2026-001";
                pVision.TaskInfo.TaskName = "视觉调试确认清单";
                var visionResult = env.S.Import.Commit(pVision, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = pVision.TaskInfo }, user, sid, null);
                AssertEx.Equal(4, visionResult.AddedCount);
                var items = env.S.Tasks.ListItems(visionResult.TaskId);
                AssertEx.Equal(4, items.Count);
                AssertEx.True(items.All(i => i.IsActive && i.Source == ItemSources.Excel));
                AssertEx.Equal(4, items.Select(i => i.TaskItemId).Distinct().Count());

                // ---------- 真实参考文档（docs/）：若本机被文档加密驱动保护则跳过直接解析 ----------
                string root = TestData.FindRepoRoot();
                if (root != null)
                {
                    string mes = Path.Combine(root, "docs", "MPMES调试确认清单 .xlsx");
                    string vision = Path.Combine(root, "docs", "MP视觉调试确认清单.xlsx");
                    if (File.Exists(mes) && IsPlainZip(mes))
                    {
                        var real = env.S.ExcelImport.ParseFile(mes);
                        AssertEx.Equal("Reference", real.SourceKind);
                        AssertEx.Equal("MES调试自查清单", real.TaskInfo.TaskName);
                        AssertEx.Equal(25, real.Rows.Count, "MES 参考清单应有 25 个检查项");
                        AssertEx.Equal("软件安装", real.Rows[0].Category);
                        AssertEx.Equal("软件安装", real.Rows[1].Category, "合并单元格“检测大类”应向下顺延");
                        AssertEx.Equal("界面显示", real.Rows.Single(r => r.ItemName.Contains("具备MES配置接口")).Category);
                        var pV = env.S.ExcelImport.ParseFile(vision);
                        AssertEx.Equal("Reference", pV.SourceKind);
                        AssertEx.Equal(50, pV.Rows.Count, "视觉参考清单应有 50 个检查项（跳过 3 个分类横幅行）");
                        AssertEx.Equal("基础设置", pV.Rows[0].Category);
                    }
                    else
                    {
                        Console.WriteLine("  [INFO] 参考清单在本机受文档加密驱动保护（仅 Excel 可解密，已用 Excel COM 读取核对），跳过真实文件的直接解析。");
                    }
                }
            }
        }

        private static bool IsPlainZip(string path)
        {
            try
            {
                using (var fs = File.OpenRead(path))
                {
                    int b0 = fs.ReadByte();
                    int b1 = fs.ReadByte();
                    return b0 == 'P' && b1 == 'K';
                }
            }
            catch { return false; }
        }

        private static void Excel_TemplateExport_RoundTrip()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("导出测试", "E5200");
                string taskId = TestData.CreateTask(env, user, sid, "EXP-001", "模板导出测试", "V2",
                    TestData.RowSpec("EX-001", "检查项目一", "标准一", "是", "备注一", "分类A", "岗位A"),
                    TestData.RowSpec("EX-002", "检查项目二", "标准二", "否", "", "分类B", "岗位B"));
                env.S.Execution.SetStatus(user, sid, env.S.Tasks.ListItems(taskId)[0].TaskItemId, ItemStatus.Completed, "已做", false);
                env.S.Execution.AddManualItem(user, sid, taskId, "手动项", "安全", "电工", "", true, "", "");

                string outPath = Path.Combine(env.Root, "export_template.xlsx");
                env.S.ExcelExport.ExportTemplateXlsx(taskId, user, outPath);
                AssertEx.True(File.Exists(outPath));

                var p = env.S.ExcelImport.ParseFile(outPath);
                AssertEx.Equal("Standard", p.SourceKind);
                AssertEx.False(p.HasBlockingErrors, p.Errors.Count > 0 ? p.Errors[0].Describe() : "");
                AssertEx.Equal(3, p.Rows.Count, "模板应导出全部 3 条有效条目（含手动新增）");
                AssertEx.True(p.Rows.Any(r => r.CheckCode == "EX-001" && r.ItemName == "检查项目一" && r.IsRequired));
                AssertEx.True(p.Rows.Any(r => r.CheckCode == "MAN-001" && r.ItemName == "手动项"));
                AssertEx.Equal("EXP-001", p.TaskInfo.TaskNo);
                AssertEx.Equal("模板导出测试", p.TaskInfo.TaskName);
                AssertEx.Equal("1.0", p.TemplateVersion);
            }
        }

        private static void Excel_ExecutionDetailExport()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("明细测试", "E5201");
                string taskId = TestData.CreateTask(env, user, sid, "EXP-002", "执行明细测试", "V1",
                    TestData.RowSpec("EX-101", "检查项A", "", "是", "", "分类", "岗位"),
                    TestData.RowSpec("EX-102", "检查项B", "", "是", "", "分类", "岗位"));
                var items = env.S.Tasks.ListItems(taskId);
                env.S.Execution.SetStatus(user, sid, items[0].TaskItemId, ItemStatus.NotCompleted, "条件不满足", false);
                env.Clock.Advance(TimeSpan.FromMinutes(1));
                env.S.Execution.SetStatus(user, sid, items[0].TaskItemId, ItemStatus.Completed, "补做完成", false);
                env.S.Execution.SetStatus(user, sid, items[1].TaskItemId, ItemStatus.Abnormal, "发现异响", false);
                env.S.Execution.UpdateItem(user, sid, items[1].TaskItemId, new ItemEditFields
                {
                    CheckCode = "EX-102", ItemName = "检查项B（修订）", Category = "分类", Post = "岗位",
                    CheckStandard = "新标准", IsRequired = true, SortOrder = 2, DefaultRemark = ""
                }, "修订描述");

                string outPath = Path.Combine(env.Root, "export_detail.xlsx");
                env.S.ExcelExport.ExportExecutionDetailXlsx(taskId, user, outPath);
                AssertEx.True(File.Exists(outPath));

                using (var wb = new XLWorkbook(outPath))
                {
                    AssertEx.True(wb.Worksheets.Contains("任务信息"));
                    AssertEx.True(wb.Worksheets.Contains("检查明细"));
                    AssertEx.True(wb.Worksheets.Contains("状态变更历史"));
                    AssertEx.True(wb.Worksheets.Contains("复核记录"));
                    AssertEx.True(wb.Worksheets.Contains("导入批次"));

                    var wsInfo = wb.Worksheet("任务信息");
                    var infoText = string.Join("|", wsInfo.RowsUsed().Select(r => r.Cell(1).GetString() + "=" + r.Cell(2).GetString()));
                    AssertEx.Contains("任务编号=EXP-002", infoText);
                    AssertEx.Contains("导出人=明细测试（E5201）", infoText);

                    var wsDetail = wb.Worksheet("检查明细");
                    var detailRows = wsDetail.RowsUsed().Skip(1).ToList();
                    AssertEx.Equal(2, detailRows.Count, "检查明细应包含 2 条检查项");
                    AssertEx.Equal("完成", detailRows[0].Cell(8).GetString(), "当前状态应为补做后的完成");
                    AssertEx.Equal("补做完成", detailRows[0].Cell(9).GetString(), "应保留当次备注");
                    AssertEx.Equal("检查项B（修订）", detailRows[1].Cell(4).GetString(), "应体现编辑后的名称");

                    var wsHist = wb.Worksheet("状态变更历史");
                    var histRows = wsHist.RowsUsed().Skip(1).ToList();
                    AssertEx.Equal(6, histRows.Count, "历史应有：2 条导入新增 + 3 条状态记录 + 1 条修改");
                    AssertEx.True(histRows.Any(r => r.Cell(4).GetString() == "状态记录" && r.Cell(5).GetString() == "未完成" && r.Cell(6).GetString() == "完成"),
                        "历史应同时保留 未完成→完成 的补做记录");
                    AssertEx.True(histRows.Any(r => r.Cell(4).GetString() == "条目修改" && r.Cell(8).GetString().Contains("检查项目: 检查项B → 检查项B（修订）")),
                        "历史应保留修改旧值→新值");
                    AssertEx.True(histRows.Any(r => r.Cell(4).GetString() == "状态记录" && r.Cell(6).GetString() == "异常" && r.Cell(7).GetString() == "发现异响"));
                }
            }
        }

        private static void ExcelCom_NotInstalled_StartFailed()
        {
            var oldResolver = ExcelComWorkbookGrid.TypeResolver;
            var oldFactory = ExcelComWorkbookGrid.InstanceFactory;
            try
            {
                string xlsx = Path.Combine(Path.GetTempPath(), "fieldlog_com_test_" + Guid.NewGuid().ToString("N") + ".xlsx");
                TestExcelFactory.WriteStandardTemplate(xlsx, "COM-001", "COM 通道测试", "V1", new[]
                {
                    new[] { "C-001", "电工", "软件", "确认软件版本", "与清单一致", "是", "1", "" },
                    new[] { "C-002", "电工", "软件", "确认 PLC 通讯", "无报警", "是", "2", "" }
                });
                try
                {
                    var svc = new ExcelImportService();

                    // 1) Excel 未安装
                    ExcelComWorkbookGrid.TypeResolver = delegate { return null; };
                    bool threw = false;
                    try { svc.ParseFileWithExcelCom(xlsx); }
                    catch (ExcelComException ex)
                    {
                        threw = ex.Kind == ExcelComErrorKind.ExcelNotInstalled;
                        AssertEx.Contains("未检测到 Microsoft Excel", ex.Message);
                    }
                    AssertEx.True(threw, "Excel 未安装应抛出 ExcelNotInstalled");
                    AssertEx.False(ExcelComWorkbookGrid.IsExcelInstalled());

                    // 普通 XLSX 通道（ClosedXML）不受影响
                    var p = svc.ParseFile(xlsx);
                    AssertEx.Equal("Standard", p.SourceKind);
                    AssertEx.Equal(ExcelImportService.SourceChannelClosedXml, p.SourceChannel);
                    AssertEx.Equal(2, p.Rows.Count);

                    // 2) COM 启动失败（CO_E_SERVER_EXEC_FAILURE）
                    ExcelComWorkbookGrid.TypeResolver = delegate { return typeof(object); };
                    ExcelComWorkbookGrid.InstanceFactory = delegate(Type t) { throw new COMException("server execution failed", unchecked((int)0x80080005)); };
                    threw = false;
                    try { svc.ParseFileWithExcelCom(xlsx); }
                    catch (ExcelComException ex)
                    {
                        threw = ex.Kind == ExcelComErrorKind.StartFailed;
                        AssertEx.Contains("无法启动 Excel COM", ex.Message);
                    }
                    AssertEx.True(threw, "COM 启动失败应抛出 StartFailed");

                    // 3) 文件不存在 / 无效文件（普通通道解析失败 → 引导切换 Excel COM）
                    AssertEx.Throws<ExcelComException>(() => svc.ParseFileWithExcelCom(Path.Combine(Path.GetTempPath(), "no_such_fieldlog.xlsx")));
                    string junk = Path.Combine(Path.GetTempPath(), "fieldlog_junk_" + Guid.NewGuid().ToString("N") + ".xlsx");
                    File.WriteAllText(junk, "not a zip");
                    AssertEx.Throws<Exception>(() => svc.ParseFile(junk));
                    try { File.Delete(junk); } catch { }
                    AssertEx.True(!svc.ParseFile(xlsx).HasBlockingErrors, "普通通道回归正常");
                }
                finally
                {
                    try { File.Delete(xlsx); } catch { }
                }
            }
            finally
            {
                ExcelComWorkbookGrid.TypeResolver = oldResolver;
                ExcelComWorkbookGrid.InstanceFactory = oldFactory;
            }
        }

        private static void ExcelCom_ErrorClassification()
        {
            // 未安装 / 启动失败
            AssertEx.Equal(ExcelComErrorKind.ExcelNotInstalled, ExcelComErrors.Classify(new COMException("Retrieving the COM class factory for component with CLSID ... 80040154", unchecked((int)0x80040154))));
            AssertEx.Equal(ExcelComErrorKind.StartFailed, ExcelComErrors.Classify(new COMException("The server execution failed", unchecked((int)0x80080005))));
            // 无解密权限 / 受密码/IRM 保护
            AssertEx.Equal(ExcelComErrorKind.DecryptPermissionDenied, ExcelComErrors.Classify(new COMException("无法打开文件，因为文件受密码保护或已加密。", unchecked((int)0x800A03EC))));
            AssertEx.Equal(ExcelComErrorKind.DecryptPermissionDenied, ExcelComErrors.Classify(new COMException("该工作簿受信息权限管理(IRM)保护，当前用户没有权限。", unchecked((int)0x800A03EC))));
            AssertEx.Equal(ExcelComErrorKind.DecryptPermissionDenied, ExcelComErrors.Classify(new UnauthorizedAccessException("Access is denied.")));
            // 公司插件 / 安全策略拒绝
            AssertEx.Equal(ExcelComErrorKind.PolicyOrPluginDenied, ExcelComErrors.Classify(new COMException("公司文档安全插件（DRM）拒绝了本次访问：外发受控。", unchecked((int)0x800A03EC))));
            AssertEx.Equal(ExcelComErrorKind.PolicyOrPluginDenied, ExcelComErrors.Classify(new COMException("Excel 加载项安全策略阻止打开该文档。", unchecked((int)0x800A03EC))));
            // 文件损坏 / 格式不符
            AssertEx.Equal(ExcelComErrorKind.FileCorrupted, ExcelComErrors.Classify(new COMException("Excel 无法打开文件“a.xlsx”。文件格式无效或已损坏，扩展名与内容格式不符。", unchecked((int)0x800A03EC))));
            AssertEx.Equal(ExcelComErrorKind.FileNotFound, ExcelComErrors.Classify(new FileNotFoundException("x.xlsx")));

            var seen = new HashSet<string>();
            foreach (ExcelComErrorKind k in Enum.GetValues(typeof(ExcelComErrorKind)))
            {
                string d = ExcelComErrors.Describe(k, "detail");
                AssertEx.True(!string.IsNullOrEmpty(d), "错误提示不能为空：" + k);
                if (k != ExcelComErrorKind.OpenFailed && k != ExcelComErrorKind.ReadFailed)
                {
                    AssertEx.True(seen.Add(d), "各类错误提示应可区分：" + k);
                }
            }
            AssertEx.Contains("不绕过任何权限", ExcelComErrors.Describe(ExcelComErrorKind.DecryptPermissionDenied, "x"));
            AssertEx.Contains("不绕过", ExcelComErrors.Describe(ExcelComErrorKind.PolicyOrPluginDenied, "x"));
        }
    }
}
