using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    /// <summary>
    /// 开发辅助（非测试用例）：为界面冒烟验证生成一份真实数据目录。
    /// 用法：FieldCommissioningLog.Tests.exe --seed-ui &lt;...\FieldLog_Data&gt;
    /// 使用系统时钟与真实的 SQLite/附件/报告服务写入，数据与正常操作产生的完全一致。
    /// </summary>
    public static class UiSeed
    {
        private static readonly byte[] Png1x1 = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

        private static string[] R(string code, string post, string cat, string name, string std, string req, string remark)
        {
            return new[] { code, post, cat, name, std, req, "0", remark };
        }

        public static int Run(string dataDir)
        {
            if (string.IsNullOrWhiteSpace(dataDir)) { Console.WriteLine("usage: --seed-ui <dataDir>"); return 2; }
            string full = Path.GetFullPath(dataDir);
            string root = Path.GetDirectoryName(full.TrimEnd(Path.DirectorySeparatorChar));
            if (Directory.Exists(full)) Directory.Delete(full, true);
            var paths = AppPaths.ForDataDir(full);
            var svc = AppServices.Create(paths, new AppSettings());
            svc.InitializeDatabase();
            string src = Path.Combine(root, "_seed_src");
            Directory.CreateDirectory(src);

            var r1 = svc.Auth.Register("张伟", "E1001", "制造工程部", "调试工程师", "123456", "123456");
            if (!r1.Success) throw new Exception(r1.Error);
            var r2 = svc.Auth.Register("李娜", "E1002", "质量部", "质量工程师", "123456", "123456");
            if (!r2.Success) throw new Exception(r2.Error);

            var login1 = svc.Auth.Login("E1001", "123456");
            if (!login1.Success) throw new Exception(login1.Error);
            User u1 = login1.User;
            string sid = login1.SessionId;

            // ============ 任务 1：标准模板导入 ============
            var rows = new List<string[]>
            {
                R("SC-001", "OP10", "硬件安装", "相机安装与固定检查", "相机支架牢固无松动，镜头清洁无遮挡", "是", "确认支架螺丝紧固并画力矩标记"),
                R("SC-002", "OP10", "硬件安装", "镜头焦距与光圈调整", "图像清晰，视野覆盖检测区域，无虚焦", "是", ""),
                R("SC-003", "OP10", "硬件安装", "光源安装与亮度检查", "环形光源安装角度正确，亮度均匀无频闪", "是", ""),
                R("SC-004", "OP20", "电气连接", "传感器与 PLC I/O 接线检查", "接线与电气图一致，端子紧固，线号齐全", "是", "核对 I/O 点表"),
                R("SC-005", "OP20", "电气连接", "电源与接地检查", "24V/220V 电源稳定，保护接地电阻 ≤ 4Ω", "是", ""),
                R("SC-006", "OP20", "电气连接", "网络交换机与网线检查", "千兆链路正常，端口无丢包，线缆标签清晰", "是", ""),
                R("", "OP30", "软件配置", "视觉软件版本确认", "软件版本与工艺要求一致（VisionSuite 2.1.0）", "是", "记录软件版本号"),
                R("SC-008", "OP30", "软件配置", "配方参数导入与核对", "产品配方齐全，参数与工艺文件一致", "是", ""),
                R("SC-009", "OP30", "软件配置", "标定与坐标验证", "使用标定板完成标定，重复精度满足要求", "是", "标定板到货后执行"),
                R("SC-010", "OP30", "软件配置", "通信联调：PLC 信号握手", "视觉结果与 PLC 握手信号时序正确，连续 20 次无漏触发", "是", ""),
                R("SC-011", "OP40", "安全与验收", "安全防护罩与急停测试", "防护罩联锁有效，急停按钮按下后设备立即停止", "是", ""),
                R("SC-012", "OP40", "安全与验收", "暗箱 / 防护卫生清理", "暗箱内无杂物、无灰尘，走线整齐", "否", ""),
                R("", "OP40", "安全与验收", "连续运行 30 分钟稳定性观察", "连续运行 30 分钟无报警、无误判、无停机", "是", ""),
                R("SC-014", "OP40", "安全与验收", "现场操作人员培训与交接", "操作人员掌握配方切换与日常点检，完成交接签字", "否", ""),
            };
            for (int i = 0; i < rows.Count; i++) rows[i][6] = (i + 1).ToString();
            string xlsx1 = Path.Combine(src, "T-2026-001_视觉检测调试清单.xlsx");
            TestExcelFactory.WriteStandardTemplate(xlsx1, "T-2026-001", "1号线视觉检测系统调试", "V1.0", rows.ToArray(), "现场首轮调试（2026-12）", "1号线视觉检测项目");
            var preview = svc.ExcelImport.ParseFile(xlsx1);
            if (preview.HasBlockingErrors) throw new Exception(preview.Errors[0].Describe());
            var res1 = svc.Import.Commit(preview, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = preview.TaskInfo }, u1, sid, null);
            string taskId = res1.TaskId;

            Func<string, TaskItem> it = delegate(string code)
            {
                var x = svc.Tasks.ListItems(taskId).FirstOrDefault(i => i.CheckCode == code && i.IsActive);
                if (x == null) throw new Exception("seed: item not found " + code);
                return x;
            };

            svc.Execution.SetStatus(u1, sid, it("SC-001").TaskItemId, ItemStatus.Completed, "支架已紧固，力矩标记已画", false);
            svc.Execution.SetStatus(u1, sid, it("SC-002").TaskItemId, ItemStatus.Completed, "视野覆盖完整，图像清晰", false);
            svc.Execution.SetStatus(u1, sid, it("SC-003").TaskItemId, ItemStatus.Completed, "", false);
            svc.Execution.SetStatus(u1, sid, it("SC-004").TaskItemId, ItemStatus.NotCompleted, "端子排 3 根线缆缺线号套管，待整改后复检", false);
            svc.Execution.SetStatus(u1, sid, it("SC-005").TaskItemId, ItemStatus.Completed, "接地电阻实测 1.8Ω", false);
            svc.Execution.SetStatus(u1, sid, it("SC-006").TaskItemId, ItemStatus.Abnormal, "交换机端口 3 指示灯异常，偶发丢包（已登记问题）", false);
            svc.Execution.SetStatus(u1, sid, it("TMP-001").TaskItemId, ItemStatus.Completed, "补录：首轮调试时已确认版本 VisionSuite 2.1.0", true);
            svc.Execution.SetStatus(u1, sid, it("SC-008").TaskItemId, ItemStatus.Completed, "配方 P-01 / P-02 已核对", false);
            svc.Execution.SetStatus(u1, sid, it("SC-009").TaskItemId, ItemStatus.NotCompleted, "标定板未到货，待执行", false);
            svc.Execution.SetStatus(u1, sid, it("SC-010").TaskItemId, ItemStatus.Completed, "连续握手 20 次正常", false);
            svc.Execution.SetStatus(u1, sid, it("SC-011").TaskItemId, ItemStatus.Completed, "", false);
            svc.Execution.SetStatus(u1, sid, it("SC-012").TaskItemId, ItemStatus.NotApplicable, "暗箱防护由客户负责，本次不适用", false);

            svc.Execution.AddReview(u1, sid, it("SC-001").TaskItemId, ReviewResults.Pass, "现场复核：安装牢固，标记清晰", false);
            svc.Execution.AddReview(u1, sid, it("SC-002").TaskItemId, ReviewResults.Pass, "", false);
            svc.Execution.AddReview(u1, sid, it("SC-006").TaskItemId, ReviewResults.Fail, "复测未通过，已登记问题跟踪整改", false);

            // 条目修改（新版本 + 修改事件）
            var sc9 = it("SC-009");
            svc.Execution.UpdateItem(u1, sid, sc9.TaskItemId, new ItemEditFields
            {
                CheckCode = sc9.CheckCode,
                ItemName = sc9.ItemName,
                Category = sc9.Category,
                Post = sc9.Post,
                CheckStandard = sc9.CheckStandard + "（标定板到货后 24 小时内完成）",
                DefaultRemark = sc9.DefaultRemark,
                IsRequired = sc9.IsRequired,
                SortOrder = sc9.SortOrder
            }, "现场确认：标定板未到货，补充完成时限说明");

            // 撤销条目
            svc.Execution.VoidItem(u1, sid, it("SC-014").TaskItemId, "客户取消现场培训，转交客户自行安排");

            // 手动新增条目并完成
            var manual = svc.Execution.AddManualItem(u1, sid, taskId, "急停按钮回弹测试", "安全与验收", "OP40",
                "逐个按下急停按钮，确认设备立即停止且需手动复位后才能启动", true, "现场临时增加", "现场工程师要求补测");
            svc.Execution.SetStatus(u1, sid, manual.TaskItemId, ItemStatus.Completed, "两个急停按钮均正常", false);

            // 第二轮：新增导入（2 条新增 + 1 条重复 + 1 条内容变更）
            var rows2 = new List<string[]>
            {
                R("SC-015", "OP30", "软件配置", "数据库与报表导出验证", "调试记录可正常导出报表，图片保存路径可写", "否", ""),
                R("SC-016", "OP40", "安全与验收", "UPS 断电保护测试", "断开市电后工控机与相机至少维持 5 分钟供电", "是", "现场新增要求"),
                R("SC-001", "OP10", "硬件安装", "相机安装与固定检查", "相机支架牢固无松动，镜头清洁无遮挡", "是", "确认支架螺丝紧固并画力矩标记"),
                R("SC-004", "OP20", "电气连接", "传感器与 PLC I/O 接线检查", "接线与电气图一致，端子紧固，线号齐全（含备用芯线）", "是", "核对 I/O 点表"),
            };
            for (int i = 0; i < rows2.Count; i++) rows2[i][6] = (20 + i).ToString();
            string xlsx2 = Path.Combine(src, "T-2026-001_补充清单_第二轮.xlsx");
            TestExcelFactory.WriteStandardTemplate(xlsx2, "T-2026-001", "1号线视觉检测系统调试", "V1.1", rows2.ToArray(), "第二轮补充");
            var preview2 = svc.ExcelImport.ParseFile(xlsx2);
            svc.ExcelImport.Analyze(preview2, svc.Tasks.ListItems(taskId).Where(i => i.IsActive).ToList(), ImportModes.AppendImport);
            svc.Import.Commit(preview2, new ImportOptions { Mode = ImportModes.AppendImport, Note = "第二轮补充 2 项（现场新增要求）" }, u1, sid, taskId);
            svc.Execution.SetStatus(u1, sid, it("SC-015").TaskItemId, ItemStatus.Completed, "已导出测试报表", false);

            // ============ 软件更新履历 ============
            string pkg = Path.Combine(src, "VisionSuite_Setup_v2.1.0.zip");
            File.WriteAllText(pkg, "demo installer package for sha256 display (not a real installer)");
            var upd1 = svc.Updates.Add(u1, sid, taskId, new SoftwareUpdate
            {
                SoftwareName = "VisionSuite 视觉软件",
                OldVersion = "2.0.3",
                NewVersion = "2.1.0",
                UpdateContent = "新增多相机同步采集；修复配方切换卡顿",
                OldProductModel = "M100",
                NewProductModel = "M200",
                InstallPath = @"D:\VisionSuite\v2.1.0",
                BackupPath = @"D:\Backup\VisionSuite_2.0.3",
                Result = "成功",
                Remark = "升级后重启并回读配方参数"
            }, pkg);
            svc.Updates.Add(u1, sid, taskId, new SoftwareUpdate
            {
                SoftwareName = "PLC 通信驱动",
                OldVersion = "1.4.2",
                NewVersion = "1.4.2-hotfix1",
                UpdateContent = "修复握手信号偶发延迟",
                InstallPath = @"C:\Program Files\PLCComm\1.4.2-hotfix1",
                BackupPath = @"D:\Backup\PLCComm_1.4.2",
                Result = "成功",
                Remark = "现场安装后握手测试 20 次正常"
            }, null);

            // ============ 问题整改（一个已关闭闭环 + 一个处理中） ============
            var issue1 = svc.Issues.CreateIssue(u1, sid, taskId, it("SC-006").TaskItemId,
                "交换机端口 3 偶发丢包", "连续运行测试时发现 PLC 与视觉工控机通信偶发超时，交换机端口 3 指示灯闪烁异常，怀疑跳线接触不良。", "电气组-王工");
            svc.Issues.AddProcess(u1, sid, issue1.IssueId, "更换跳线并重新压制水晶头，观察 30 分钟未再丢包。");
            string png = Path.Combine(src, "交换机端口指示灯.png");
            File.WriteAllBytes(png, Png1x1);
            svc.Attachments.AddAttachment(u1, sid, taskId, png, null, null, issue1.IssueId, "交换机端口指示灯照片");
            svc.Issues.AddRetest(u1, sid, issue1.IssueId, "李娜", "通过", "通讯连续 30 分钟无超时，端口指示灯正常");
            svc.Issues.CloseIssue(u1, sid, issue1.IssueId, "复测通过，问题关闭");

            var issue2 = svc.Issues.CreateIssue(u1, sid, taskId, it("SC-004").TaskItemId,
                "端子排线号缺失待整改", "SC-004 检查发现端子排存在 3 根线缆无色号套管，需补打线号并由质量复核。", "电气组-王工");
            svc.Issues.AddProcess(u1, sid, issue2.IssueId, "已安排补打线号套管，预计明日 10:00 前完成。");

            // ============ 附件（任务级） ============
            string txt = Path.Combine(src, "调试现场记录.txt");
            File.WriteAllText(txt, "1号线视觉检测系统调试现场记录（示例）\r\n上午完成相机、光源安装与接线检查。\r\n交换机端口 3 丢包问题已更换跳线并复测通过。\r\n");
            svc.Attachments.AddAttachment(u1, sid, taskId, txt, null, null, null, "现场调试记录");
            string csv = Path.Combine(src, "IO点表.csv");
            File.WriteAllText(csv, "地址,信号名,方向,说明\r\nI0.0,DI_CameraReady,输入,视觉就绪\r\nQ0.0,DO_Trigger,输出,拍照触发\r\n");
            svc.Attachments.AddAttachment(u1, sid, taskId, csv, null, null, null, "PLC I/O 点表");
            string log = Path.Combine(src, "vision_runtime.log");
            File.WriteAllText(log, "2026-12-30 08:01:12 INFO app started\r\n2026-12-30 08:01:15 INFO camera 1 connected\r\n2026-12-30 09:12:44 WARN plc handshake timeout (retry ok)\r\n");
            svc.Attachments.AddAttachment(u1, sid, taskId, log, null, null, null, "视觉软件运行日志");

            // ============ 草稿（仅张伟本人可见） ============
            svc.Drafts.SaveDraft(u1.UserId, taskId, it("TMP-002").TaskItemId, DraftContexts.ItemStatus,
                "{\"status\":\"NotCompleted\",\"remark\":\"连续运行至第 18 分钟出现 1 次误触发，待确认是否为光源干扰\",\"isBackfill\":\"0\"}");

            // ============ 完整任务 PDF ============
            string pdfPath;
            svc.Reports.Export(taskId, u1, "FL-2026-001", sid, out pdfPath);

            // ============ 任务 2：第二个任务（李娜） ============
            var login2 = svc.Auth.Login("E1002", "123456");
            User u2 = login2.User;
            string sid2 = login2.SessionId;
            var rows3 = new List<string[]>
            {
                R("MP-001", "OP10", "硬件", "扫码枪安装与读取测试", "扫码枪固定牢靠，条码读取率 100%", "是", ""),
                R("MP-002", "OP10", "硬件", "工位机网络配置", "IP 与 MES 服务器同网段，可正常访问", "是", ""),
                R("MP-003", "OP20", "软件", "MES 接口登录测试", "使用工位账号可正常登录 MES 接口", "是", ""),
                R("MP-004", "OP20", "软件", "过站数据上传验证", "模拟产品过站，MES 可查询到上传记录", "是", ""),
                R("MP-005", "OP30", "验收", "异常重传机制验证", "断网恢复后未上传数据自动重传", "是", ""),
                R("MP-006", "OP30", "验收", "现场交接确认", "操作与维护说明交接完成", "否", ""),
            };
            for (int i = 0; i < rows3.Count; i++) rows3[i][6] = (i + 1).ToString();
            string xlsx3 = Path.Combine(src, "T-2026-002_MPMES追溯调试清单.xlsx");
            TestExcelFactory.WriteStandardTemplate(xlsx3, "T-2026-002", "2号线 MPMES 追溯功能调试", "V1.0", rows3.ToArray(), "MES 追溯功能调试", "1号线视觉检测项目");
            var preview3 = svc.ExcelImport.ParseFile(xlsx3);
            var res3 = svc.Import.Commit(preview3, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = preview3.TaskInfo }, u2, sid2, null);
            var items3 = svc.Tasks.ListItems(res3.TaskId);
            svc.Execution.SetStatus(u2, sid2, items3.First(i => i.CheckCode == "MP-001").TaskItemId, ItemStatus.Completed, "", false);
            svc.Execution.SetStatus(u2, sid2, items3.First(i => i.CheckCode == "MP-002").TaskItemId, ItemStatus.Completed, "", false);
            svc.Execution.SetStatus(u2, sid2, items3.First(i => i.CheckCode == "MP-003").TaskItemId, ItemStatus.Completed, "", false);
            svc.Execution.SetStatus(u2, sid2, items3.First(i => i.CheckCode == "MP-004").TaskItemId, ItemStatus.Abnormal, "过站记录偶发缺失，怀疑接口超时未重试", false);

            // 结束种子会话
            svc.Session.StartSession(u1, sid);
            svc.Session.Logout("seed_done");
            svc.Session.StartSession(u2, sid2);
            // §7.6 共享更新履历：李娜对张伟新增的软件更新记录做修订/补充（保留原操作人与变更历史）
            svc.Updates.Update(u2, sid2, upd1.UpdateId, new SoftwareUpdate
            {
                SoftwareName = upd1.SoftwareName,
                OldVersion = upd1.OldVersion,
                NewVersion = "2.1.0",
                UpdateContent = upd1.UpdateContent,
                OldProductModel = upd1.OldProductModel,
                NewProductModel = upd1.NewProductModel,
                InstallPath = upd1.InstallPath,
                BackupPath = upd1.BackupPath,
                Result = upd1.Result,
                Remark = "升级后重启并回读配方参数（质量复核确认）"
            }, "质量复核：补充复核结论", "补充：复核截图已随附件归档");
            svc.Session.Logout("seed_done");

            Console.WriteLine("SEED OK dataDir=" + full);
            Console.WriteLine("  users: 张伟 E1001 / 李娜 E1002 (123456)");
            Console.WriteLine("  tasks: T-2026-001 (1号线视觉检测系统调试) / T-2026-002 (2号线 MPMES 追溯功能调试)");
            Console.WriteLine("  report: " + pdfPath);
            return 0;
        }
    }
}
