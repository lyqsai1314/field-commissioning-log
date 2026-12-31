using System;
using System.Collections.Generic;
using System.IO;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    public sealed class FakeClock : IClock
    {
        public DateTime UtcNow { get; set; }

        public FakeClock(DateTime startUtc)
        {
            UtcNow = DateTime.SpecifyKind(startUtc, DateTimeKind.Utc);
        }

        public void Advance(TimeSpan span)
        {
            UtcNow = UtcNow.Add(span);
        }
    }

    public sealed class TestEnv : IDisposable
    {
        public string Root { get; private set; }
        public AppPaths Paths { get; private set; }
        public AppSettings Settings { get; private set; }
        public FakeClock Clock { get; private set; }
        public AppServices S { get; private set; }

        public TestEnv()
        {
            Root = CreateTestRoot();
            Paths = AppPaths.ForDataDir(Path.Combine(Root, "FieldLog_Data"));
            Settings = new AppSettings { IdleTimeoutMinutes = 5, MaxSessionMinutes = 60 };
            Clock = new FakeClock(new DateTime(2026, 12, 30, 2, 0, 0, DateTimeKind.Utc));
            S = AppServices.Create(Paths, Settings, Clock);
            S.InitializeDatabase();
        }

        private static string CreateTestRoot()
        {
            var bases = new List<string>();
            string envRoot = Environment.GetEnvironmentVariable("FIELDLOG_TEST_ROOT");
            if (!string.IsNullOrEmpty(envRoot)) bases.Add(envRoot);
            string repo = TestData.FindRepoRoot();
            if (repo != null) bases.Add(Path.Combine(repo, ".testtmp"));
            bases.Add(Path.Combine(Path.GetTempPath(), "FieldLog_Tests"));
            Exception last = null;
            foreach (var b in bases)
            {
                string root = Path.Combine(b, Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(root);
                    return root;
                }
                catch (Exception ex)
                {
                    last = ex;
                }
            }
            throw new Exception("无法创建测试临时目录", last);
        }

        public (User user, string sessionId) NewUserAndLogin(string name, string no, string dept = "工程部", string pos = "调试工程师", string pwd = "123456")
        {
            var reg = S.Auth.Register(name, no, dept, pos, pwd, pwd);
            AssertEx.True(reg.Success, "注册失败: " + reg.Error);
            var login = S.Auth.Login(no, pwd);
            AssertEx.True(login.Success, "登录失败: " + login.Error);
            return (login.User, login.SessionId);
        }

        public User CreateUser(string name, string no, string pwd = "123456")
        {
            var reg = S.Auth.Register(name, no, "工程部", "调试工程师", pwd, pwd);
            AssertEx.True(reg.Success, "注册失败: " + reg.Error);
            return reg.User;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, true); } catch { }
        }
    }

    public static class TestData
    {
        public static string RowSpec(string code, string name, string std = "", string req = "是", string remark = "", string cat = "", string post = "")
        {
            return string.Join("\u0001", new[] { code ?? "", post ?? "", cat ?? "", name ?? "", std ?? "", req ?? "", "0", remark ?? "" });
        }

        /// <summary>用标准模板快速创建一个任务。rows 通过 RowSpec 生成。</summary>
        public static string CreateTask(TestEnv env, User user, string sid, string taskNo, string taskName, string version, params string[] rowSpecs)
        {
            string xlsx = Path.Combine(env.Root, "tpl_" + Guid.NewGuid().ToString("N") + ".xlsx");
            var rows = new string[rowSpecs.Length][];
            for (int i = 0; i < rowSpecs.Length; i++)
            {
                var cells = rowSpecs[i].Split('\u0001');
                cells[6] = (i + 1).ToString();
                rows[i] = cells;
            }
            TestExcelFactory.WriteStandardTemplate(xlsx, taskNo, taskName, version, rows);
            var preview = env.S.ExcelImport.ParseFile(xlsx);
            AssertEx.False(preview.HasBlockingErrors, "测试模板解析错误: " + (preview.Errors.Count > 0 ? preview.Errors[0].Describe() : ""));
            var result = env.S.Import.Commit(preview, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = preview.TaskInfo }, user, sid, null);
            return result.TaskId;
        }

        public static string FindRepoRoot()
        {
            var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            for (int i = 0; i < 10 && dir != null; i++)
            {
                if (Directory.Exists(Path.Combine(dir.FullName, "docs")) && File.Exists(Path.Combine(dir.FullName, "README.md")))
                    return dir.FullName;
                dir = dir.Parent;
            }
            return null;
        }
    }

    /// <summary>测试用标准模板 XLSX 生成器（任务信息 + 检查清单）。</summary>
    public static class TestExcelFactory
    {
        public static string WriteStandardTemplate(string path, string taskNo, string taskName, string version, string[][] rows, string extraField = null, string projectName = null, string machineName = null)
        {
            using (var wb = new ClosedXML.Excel.XLWorkbook())
            {
                var info = wb.AddWorksheet("任务信息");
                info.Cell(1, 1).Value = "字段";
                info.Cell(1, 2).Value = "内容";
                int r = 2;
                if (!string.IsNullOrEmpty(projectName)) { info.Cell(r, 1).Value = "项目"; info.Cell(r, 2).Value = projectName; r++; }
                info.Cell(r, 1).Value = "任务编号"; info.Cell(r, 2).Value = taskNo; r++;
                info.Cell(r, 1).Value = "任务名称"; info.Cell(r, 2).Value = taskName; r++;
                string machine = machineName ?? "产线A-1号机"; // null 保持旧行为（默认机台）；空字符串表示不写机台字段
                if (machine.Length > 0) { info.Cell(r, 1).Value = "设备/产线"; info.Cell(r, 2).Value = machine; r++; }
                info.Cell(r, 1).Value = "原产品型号"; info.Cell(r, 2).Value = "M100"; r++;
                info.Cell(r, 1).Value = "新产品型号"; info.Cell(r, 2).Value = "M200"; r++;
                info.Cell(r, 1).Value = "任务类型"; info.Cell(r, 2).Value = "调试"; r++;
                info.Cell(r, 1).Value = "清单版本"; info.Cell(r, 2).Value = version; r++;
                info.Cell(r, 1).Value = "部门"; info.Cell(r, 2).Value = "制造工程部"; r++;
                info.Cell(r, 1).Value = "备注"; info.Cell(r, 2).Value = extraField ?? "测试任务"; r++;

                var list = wb.AddWorksheet("检查清单");
                string[] headers = { "检查编号", "岗位", "分类", "检查项目", "检查标准", "是否必做", "排序", "默认备注" };
                for (int i = 0; i < headers.Length; i++) list.Cell(1, i + 1).Value = headers[i];
                for (int i = 0; i < rows.Length; i++)
                {
                    var row = rows[i];
                    for (int c = 0; c < row.Length && c < headers.Length; c++)
                    {
                        list.Cell(i + 2, c + 1).Value = row[c] ?? string.Empty;
                    }
                }
                wb.SaveAs(path);
            }
            return path;
        }
    }
}
