using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace FieldCommissioningLog.Tests
{
    public static class Program
    {
        public static int Main(string[] args)
        {
            try { Console.OutputEncoding = Encoding.UTF8; } catch { }

            if (args.Length >= 2 && args[0] == "--seed-ui")
            {
                return UiSeed.Run(args[1]);
            }

            if (args.Length >= 2 && args[0] == "--probe")
            {
                try
                {
                    var svc = new FieldCommissioningLog.Services.ExcelImportService();
                    var pp = svc.ParseFile(args[1]);
                    Console.WriteLine("PROBE OK kind=" + pp.SourceKind + " rows=" + pp.Rows.Count + " errors=" + pp.Errors.Count + (pp.Errors.Count > 0 ? " / " + pp.Errors[0].Describe() : ""));
                }
                catch (Exception ex)
                {
                    Console.WriteLine("PROBE ERROR: " + ex);
                }
                return 0;
            }

            if (args.Length >= 2 && args[0] == "--probe-com")
            {
                try
                {
                    var svc = new FieldCommissioningLog.Services.ExcelImportService();
                    var pp = svc.ParseFileWithExcelCom(args[1]);
                    Console.WriteLine("PROBE-COM OK channel=" + pp.SourceChannel + " kind=" + pp.SourceKind + " rows=" + pp.Rows.Count +
                                      " errors=" + pp.Errors.Count + (pp.Rows.Count > 0 ? " / first=" + pp.Rows[0].CheckCode + " " + pp.Rows[0].ItemName : ""));
                }
                catch (FieldCommissioningLog.Services.ExcelComException ex)
                {
                    Console.WriteLine("PROBE-COM ERROR kind=" + ex.Kind + " : " + ex.Message);
                }
                catch (Exception ex)
                {
                    Console.WriteLine("PROBE-COM ERROR: " + ex);
                }
                return 0;
            }

            var tests = BuildTests();

            if (args.Length >= 2 && args[0] == "--one")
            {
                return RunOne(tests, args[1]);
            }

            if (args.Length >= 1)
            {
                // 兼容：直接按子串过滤在本进程内运行
                return RunInProcess(tests, args[0]);
            }

            // 默认：每个用例在独立子进程中运行（隔离每个用例的数据库/文件资源），主进程汇总结果
            int pass = 0, fail = 0;
            string exe = Process.GetCurrentProcess().MainModule.FileName;
            foreach (var t in tests)
            {
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = "--one \"" + t.Key + "\"",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                };
                var buffer = new StringBuilder();
                using (var p = new Process())
                {
                    p.StartInfo = psi;
                    p.OutputDataReceived += (s, e) => { if (e.Data != null) buffer.AppendLine(e.Data); };
                    p.ErrorDataReceived += (s, e) => { if (e.Data != null) buffer.AppendLine(e.Data); };
                    p.Start();
                    p.BeginOutputReadLine();
                    p.BeginErrorReadLine();
                    p.WaitForExit();
                    Console.Write(buffer.ToString());
                    if (p.ExitCode == 0) pass++; else fail++;
                }
            }
            Console.WriteLine("TOTAL: PASS=" + pass + " FAIL=" + fail);
            return fail == 0 ? 0 : 1;
        }

        private static List<KeyValuePair<string, Action>> BuildTests()
        {
            var tests = new List<KeyValuePair<string, Action>>();
            CoreTests.Register(tests);
            ExcelTests.Register(tests);
            ExecutionTests.Register(tests);
            ExportReportTests.Register(tests);
            BackupTests.Register(tests);
            ArchiveTests.Register(tests);
            ArchiveStatsTests.Register(tests);
            ProjectPersonAnalysisTests.Register(tests);
            MachineHealthReportTests.Register(tests);
            OriginTests.Register(tests);
            SummaryTests.Register(tests);
            FullBackupTests.Register(tests);
            return tests;
        }

        private static int RunOne(List<KeyValuePair<string, Action>> tests, string name)
        {
            var t = tests.FirstOrDefault(x => x.Key == name);
            if (t.Key == null)
            {
                Console.WriteLine("NOT FOUND: " + name);
                return 2;
            }
            try
            {
                t.Value();
                Console.WriteLine("[PASS] " + t.Key);
                return 0;
            }
            catch (Exception ex)
            {
                Console.WriteLine("[FAIL] " + t.Key + " -> " + ex.GetType().Name + ": " + ex.Message);
                Console.WriteLine(ex.StackTrace);
                return 1;
            }
        }

        private static int RunInProcess(List<KeyValuePair<string, Action>> tests, string filter)
        {
            int pass = 0, fail = 0;
            foreach (var t in tests)
            {
                if (t.Key.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                try
                {
                    t.Value();
                    pass++;
                    Console.WriteLine("[PASS] " + t.Key);
                }
                catch (Exception ex)
                {
                    fail++;
                    Console.WriteLine("[FAIL] " + t.Key + " -> " + ex.GetType().Name + ": " + ex.Message);
                    Console.WriteLine(ex.StackTrace);
                }
            }
            Console.WriteLine("TOTAL: PASS=" + pass + " FAIL=" + fail);
            return fail == 0 ? 0 : 1;
        }
    }

    public static class AssertEx
    {
        public static void True(bool condition, string message = "期望为 true")
        {
            if (!condition) throw new Exception(message);
        }

        public static void False(bool condition, string message = "期望为 false")
        {
            if (condition) throw new Exception(message);
        }

        public static void Equal<T>(T expected, T actual, string message = null)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new Exception((message ?? "值不相等") + "：expected=" + expected + ", actual=" + actual);
        }

        public static void NotEqual<T>(T a, T b, string message = null)
        {
            if (EqualityComparer<T>.Default.Equals(a, b))
                throw new Exception((message ?? "期望不相等") + "：value=" + a);
        }

        public static void Contains(string substring, string text, string message = null)
        {
            if (text == null || text.IndexOf(substring, StringComparison.Ordinal) < 0)
                throw new Exception((message ?? "缺少子串") + "：期望包含 “" + substring + "”，实际文本：" + (text ?? "<null>"));
        }

        public static TException Throws<TException>(Action action, string message = null) where TException : Exception
        {
            try
            {
                action();
            }
            catch (TException ex)
            {
                return ex;
            }
            catch (Exception ex)
            {
                throw new Exception((message ?? "") + " 期望异常 " + typeof(TException).Name + "，实际 " + ex.GetType().Name + ": " + ex.Message);
            }
            throw new Exception((message ?? "") + " 期望异常 " + typeof(TException).Name + "，但未抛出");
        }
    }
}
