using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using ClosedXML.Excel;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Tests
{
    /// <summary>
    /// 标准清单默认规则与执行汇总：默认检查/默认必加独立保存、空白保持未指定；
    /// 界面与 XLSX 共用 SummaryCalculator 口径（按检测大类统计、未记录单列）。
    /// </summary>
    public static class SummaryTests
    {
        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("汇总：默认规则独立保存、按检测大类统计与执行汇总 XLSX 口径一致", Summary_DefaultsAndExport));
        }

        private static void Summary_DefaultsAndExport()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("汇总测试", "E6001");

                string fx = Path.Combine(env.Root, "ref_summary.xlsx");
                using (var wb = new XLWorkbook())
                {
                    var ws = wb.AddWorksheet("MES检测");
                    ws.Cell(1, 1).Value = "汇总测试清单";
                    ws.Cell(2, 1).Value = "检测大类"; ws.Cell(2, 2).Value = "检查细分";
                    ws.Cell(2, 3).Value = "默认检查此功能"; ws.Cell(2, 4).Value = "默认必加项"; ws.Cell(2, 5).Value = "说明";
                    ws.Cell(3, 1).Value = "软件安装";
                    ws.Cell(3, 2).Value = "数据库安装"; ws.Cell(3, 3).Value = "是"; ws.Cell(3, 4).Value = "是";
                    ws.Cell(4, 2).Value = "VS 安装"; ws.Cell(4, 3).Value = "否"; ws.Cell(4, 4).Value = "否";
                    ws.Cell(5, 1).Value = "工程规范";
                    ws.Cell(5, 2).Value = "工程备份"; ws.Cell(5, 3).Value = "是"; // 默认必加空白 → 未指定
                    ws.Cell(6, 2).Value = "工程说明"; // 两列空白 → 未指定
                    ws.Cell(7, 2).Value = "冲突行"; ws.Cell(7, 3).Value = "否"; ws.Cell(7, 4).Value = "是";
                    wb.SaveAs(fx);
                }

                var p = env.S.ExcelImport.ParseFile(fx);
                AssertEx.False(p.HasBlockingErrors, p.Errors.Count > 0 ? p.Errors[0].Describe() : "");
                AssertEx.Equal(5, p.Rows.Count);
                AssertEx.True(p.Warnings.Any(w => w.Contains("语义冲突")), "默认检查=否 且 默认必加=是 应给出冲突提示且不自动纠正");
                AssertEx.Equal(true, p.Rows[0].DefaultCheck);
                AssertEx.Equal(true, p.Rows[0].DefaultRequired);
                AssertEx.Equal(false, p.Rows[1].DefaultCheck);
                AssertEx.Equal(false, p.Rows[1].DefaultRequired);
                AssertEx.True(p.Rows[2].DefaultCheck == true && p.Rows[2].DefaultRequired == null, "默认必加空白必须保持未指定");
                AssertEx.True(p.Rows[3].DefaultCheck == null && p.Rows[3].DefaultRequired == null, "两列空白均保持未指定");
                AssertEx.Equal(true, p.Rows[4].DefaultCheck != null && p.Rows[4].DefaultCheck == false && p.Rows[4].DefaultRequired == true,
                    "冲突组合按原始值保留，不静默纠正");

                p.TaskInfo.TaskNo = "SUM-001";
                p.TaskInfo.TaskName = "汇总口径测试";
                var res = env.S.Import.Commit(p, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = p.TaskInfo }, user, sid, null);
                var items = env.S.Tasks.ListItems(res.TaskId).OrderBy(i => i.SortOrder).ToList();
                AssertEx.Equal(5, items.Count);
                AssertEx.Equal(true, items[0].DefaultCheck);
                AssertEx.Equal(true, items[0].DefaultRequired);
                AssertEx.True(items[2].DefaultCheck == true && items[2].DefaultRequired == null, "落库后默认必加仍为未指定");

                env.S.Execution.SetStatus(user, sid, items[0].TaskItemId, ItemStatus.Completed, "已装", false);
                env.S.Execution.SetStatus(user, sid, items[4].TaskItemId, ItemStatus.Abnormal, "冲突", false);

                // 第二个账号：清单/标准共享可见，但执行状态与备注必须独立，互不覆盖
                var (userB, sidB) = env.NewUserAndLogin("汇总测试B", "E6002");
                env.S.Execution.SetStatus(userB, sidB, items[0].TaskItemId, ItemStatus.NotCompleted, "B 的备注：待复核", false);
                env.S.Execution.SetStatus(userB, sidB, items[1].TaskItemId, ItemStatus.Completed, "B 完成", false);
                var statusA = env.S.Tasks.GetUserItemStatuses(res.TaskId, user.UserId);
                var statusB = env.S.Tasks.GetUserItemStatuses(res.TaskId, userB.UserId);
                AssertEx.Equal(2, statusA.Count, "A 只应有自己记录的 2 条");
                AssertEx.Equal(2, statusB.Count, "B 只应有自己记录的 2 条");
                AssertEx.Equal(ItemStatus.Completed, statusA[items[0].TaskItemId].Status, "A 的记录不被 B 覆盖");
                AssertEx.Equal("已装", statusA[items[0].TaskItemId].Remark);
                AssertEx.Equal(ItemStatus.NotCompleted, statusB[items[0].TaskItemId].Status);
                AssertEx.Equal("B 的备注：待复核", statusB[items[0].TaskItemId].Remark);

                var s = env.S.Summary.Build(res.TaskId, user.UserId);
                AssertEx.Equal(5, s.ActiveCount);
                AssertEx.Equal(2, s.DefaultCheckCount, "默认检查=是的条目 2 条（冲突行默认检查为否，不纠正）");
                AssertEx.Equal(2, s.DefaultRequiredCount, "默认必加=是的条目 2 条（含冲突行）");
                AssertEx.Equal(1, s.Completed);
                AssertEx.Equal(0, s.NotCompleted);
                AssertEx.Equal(1, s.Abnormal);
                AssertEx.Equal(0, s.NotApplicable);
                AssertEx.Equal(3, s.Unrecorded);
                AssertEx.Equal(2, s.Categories.Count);

                var sB = env.S.Summary.Build(res.TaskId, userB.UserId);
                AssertEx.Equal(1, sB.Completed, "B 本人完成 1 项（item1）");
                AssertEx.Equal(1, sB.NotCompleted, "B 本人未完成 1 项（item0）");
                AssertEx.Equal(0, sB.Abnormal, "A 的异常记录不计入 B 的汇总");
                AssertEx.Equal(3, sB.Unrecorded);
                AssertEx.Equal(1, sB.Categories[0].Completed);
                AssertEx.Equal(1, sB.Categories[0].NotCompleted);
                AssertEx.Equal(3, sB.Categories[1].Unrecorded);
                AssertEx.Equal("软件安装", s.Categories[0].Category);
                AssertEx.Equal(2, s.Categories[0].Total);
                AssertEx.Equal(1, s.Categories[0].Completed);
                AssertEx.Equal(1, s.Categories[0].DefaultRequired);
                AssertEx.Equal("工程规范", s.Categories[1].Category);
                AssertEx.Equal(3, s.Categories[1].Total);
                AssertEx.Equal(1, s.Categories[1].DefaultCheck);
                AssertEx.Equal(1, s.Categories[1].DefaultRequired);
                AssertEx.Equal(1, s.Categories[1].Abnormal);
                AssertEx.Equal(2, s.Categories[1].Unrecorded);

                string outPath = Path.Combine(env.Root, "summary.xlsx");
                env.S.ExcelExport.ExportExecutionSummaryXlsx(res.TaskId, user, outPath);
                AssertEx.True(File.Exists(outPath));
                using (var wb = new XLWorkbook(outPath))
                {
                    AssertEx.True(wb.Worksheets.Contains("任务总览"));
                    AssertEx.True(wb.Worksheets.Contains("分类汇总"));
                    AssertEx.True(wb.Worksheets.Contains("检查明细"));
                    AssertEx.True(wb.Worksheets.Contains("问题整改"));
                    AssertEx.True(wb.Worksheets.Contains("软件更新"));
                    AssertEx.True(wb.Worksheets.Contains("附件索引"));
                    var cs = wb.Worksheet("分类汇总");
                    AssertEx.Equal("软件安装", cs.Cell(2, 1).GetString());
                    AssertEx.Equal(2.0, cs.Cell(2, 2).GetDouble(), "分类汇总总项数应与页面口径一致");
                    AssertEx.Equal(1.0, cs.Cell(2, 5).GetDouble());
                    AssertEx.Equal("工程规范", cs.Cell(3, 1).GetString());
                    AssertEx.Equal(3.0, cs.Cell(3, 2).GetDouble());
                    AssertEx.Equal(1.0, cs.Cell(3, 3).GetDouble());
                    AssertEx.Equal(1.0, cs.Cell(3, 4).GetDouble());
                    AssertEx.Equal("合计", cs.Cell(4, 1).GetString());
                    AssertEx.Equal(5.0, cs.Cell(4, 2).GetDouble());
                    var dt = wb.Worksheet("检查明细");
                    AssertEx.Equal("未记录", dt.Cell(3, 6).GetString(), "item1 仅 B 完成，A 的汇总中应仍为未记录");
                    AssertEx.Equal("完成", dt.Cell(2, 6).GetString(), "item0 导出人 A 本人为完成");
                    AssertEx.Equal("已装", dt.Cell(2, 7).GetString(), "备注只取导出人本人记录，不显示 B 的备注");
                    AssertEx.Equal("工程说明", dt.Cell(5, 2).GetString());
                    AssertEx.Equal("未指定", dt.Cell(5, 4).GetString(), "空白默认检查在明细中显示未指定");
                    AssertEx.Equal("未指定", dt.Cell(5, 5).GetString());
                    AssertEx.Equal("异常", dt.Cell(6, 6).GetString(), "冲突行现场状态应为异常");
                }
            }
        }
    }
}
