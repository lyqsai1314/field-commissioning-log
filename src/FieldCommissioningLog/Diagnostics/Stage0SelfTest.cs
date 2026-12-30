using System;
using System.Data.SQLite;
using System.IO;
using System.Text;
using ClosedXML.Excel;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Services.Reporting;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace FieldCommissioningLog.Diagnostics
{
    /// <summary>
    /// Stage 0 自检：SQLite 外键 / WAL / 事务 / 备份；ClosedXML 读写；PDFsharp 中文 / 水印 / 页码 / SHA-256。
    /// 通过命令行 `FieldCommissioningLog.exe --self-test &lt;输出文件&gt;` 运行（用于验证单 EXE 便携包）。
    /// </summary>
    public static class Stage0SelfTest
    {
        public static int Run(string outFile)
        {
            var sb = new StringBuilder();
            bool ok = true;
            string root = Path.Combine(Path.GetTempPath(), "FieldLog_Stage0_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                ok &= SafeRun("SQLite 外键/WAL/事务/备份", sb, () => TestSqlite(root));
                ok &= SafeRun("ClosedXML 读写中文 XLSX", sb, () => TestClosedXml(root));
                ok &= SafeRun("PDFsharp 中文/水印/页码/SHA-256", sb, () => TestPdf(root, sb));
            }
            catch (Exception ex)
            {
                ok = false;
                sb.AppendLine("FATAL: " + ex);
            }
            sb.AppendLine("STAGE0 RESULT: " + (ok ? "PASS" : "FAIL"));
            sb.AppendLine("WORKDIR: " + root);
            File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
            return ok ? 0 : 1;
        }

        private static bool SafeRun(string name, StringBuilder sb, Action action)
        {
            try
            {
                action();
                sb.AppendLine("[PASS] " + name);
                return true;
            }
            catch (Exception ex)
            {
                sb.AppendLine("[FAIL] " + name + " -> " + ex.GetType().Name + ": " + ex.Message);
                sb.AppendLine(ex.StackTrace);
                return false;
            }
        }

        private static void TestSqlite(string root)
        {
            string db = Path.Combine(root, "stage0.db");
            string bak = Path.Combine(root, "stage0.bak.db");
            using (var c = new SQLiteConnection("Data Source=" + db + ";Version=3;"))
            {
                c.Open();
                Exec(c, "PRAGMA foreign_keys = ON;");
                long fk = Convert.ToInt64(Scalar(c, "PRAGMA foreign_keys;"));
                if (fk != 1) throw new Exception("PRAGMA foreign_keys 未生效");

                Exec(c, "CREATE TABLE parent(id TEXT PRIMARY KEY);");
                Exec(c, "CREATE TABLE child(id TEXT PRIMARY KEY, pid TEXT NOT NULL REFERENCES parent(id));");
                Exec(c, "INSERT INTO parent(id) VALUES('p1');");

                bool fkEnforced = false;
                try { Exec(c, "INSERT INTO child(id, pid) VALUES('c-bad','missing');"); }
                catch (SQLiteException) { fkEnforced = true; }
                if (!fkEnforced) throw new Exception("外键约束未拦截非法引用");

                string mode = Convert.ToString(Scalar(c, "PRAGMA journal_mode=WAL;"));
                if (!string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase))
                    throw new Exception("WAL 未启用: " + mode);

                using (var tx = c.BeginTransaction())
                {
                    Exec(c, tx, "INSERT INTO child(id, pid) VALUES('c1','p1');");
                    Exec(c, tx, "INSERT INTO parent(id) VALUES('p2');");
                    tx.Rollback();
                }
                long childCount = Convert.ToInt64(Scalar(c, "SELECT COUNT(*) FROM child;"));
                if (childCount != 0) throw new Exception("事务回滚失败，child 行数=" + childCount);

                using (var dest = new SQLiteConnection("Data Source=" + bak + ";Version=3;"))
                {
                    dest.Open();
                    c.BackupDatabase(dest, "main", "main", -1, null, 0);
                }
            }
            long bakParent;
            using (var b = new SQLiteConnection("Data Source=" + bak + ";Version=3;"))
            {
                b.Open();
                bakParent = Convert.ToInt64(Scalar(b, "SELECT COUNT(*) FROM parent;"));
            }
            if (bakParent != 1) throw new Exception("备份文件校验失败");
        }

        private static void TestClosedXml(string root)
        {
            string path = Path.Combine(root, "stage0.xlsx");
            using (var wb = new XLWorkbook())
            {
                var ws = wb.AddWorksheet("任务信息");
                ws.Cell(1, 1).Value = "字段";
                ws.Cell(1, 2).Value = "内容";
                ws.Cell(2, 1).Value = "任务编号";
                ws.Cell(2, 2).Value = "SC-2026-001";
                var ws2 = wb.AddWorksheet("检查清单");
                ws2.Cell(1, 1).Value = "检查编号";
                ws2.Cell(1, 2).Value = "检查项目";
                ws2.Cell(2, 1).Value = "SW-001";
                ws2.Cell(2, 2).Value = "确认 PLC 通讯正常";
                wb.SaveAs(path);
            }
            using (var wb = new XLWorkbook(path))
            {
                var v = wb.Worksheet("检查清单").Cell(2, 2).GetString();
                if (v != "确认 PLC 通讯正常") throw new Exception("中文读回不一致: " + v);
            }
        }

        private static void TestPdf(string root, StringBuilder sb)
        {
            var resolver = SystemFontResolver.Current;
            sb.AppendLine("    字体来源: " + resolver.RegularSource + " / " + resolver.BoldSource);
            string path = Path.Combine(root, "stage0.pdf");
            const int total = 2;
            var doc = new PdfDocument();
            doc.Info.Title = "Stage0 中文验证";
            for (int i = 1; i <= total; i++)
            {
                var page = doc.AddPage();
                page.Size = PdfSharp.PageSize.A4;
                using (var gfx = XGraphics.FromPdfPage(page))
                {
                    var fontTitle = new XFont(SystemFontResolver.FamilyName, 18, XFontStyleEx.Bold);
                    var fontBody = new XFont(SystemFontResolver.FamilyName, 10.5, XFontStyleEx.Regular);
                    var fontWater = new XFont(SystemFontResolver.FamilyName, 30, XFontStyleEx.Regular);

                    // 斜向浅色水印
                    var state = gfx.Save();
                    gfx.TranslateTransform(page.Width.Point / 2, page.Height.Point / 2);
                    gfx.RotateTransform(-32);
                    var waterBrush = new XSolidBrush(XColor.FromArgb(255, 202, 210, 220));
                    gfx.DrawString("张三 10086 2026-12-30 SC-2026-001", fontWater, waterBrush, 0, 0, XStringFormats.Center);
                    gfx.Restore(state);

                    gfx.DrawString("现场调试履历报告（第 " + i + " 页）", fontTitle, XBrushes.Black, 40, 60);
                    gfx.DrawRectangle(XPens.Gray, 40, 80, page.Width.Point - 80, 24);
                    gfx.DrawString("检查项目：确认 PLC 通讯正常，无乱码。", fontBody, XBrushes.Black, 44, 97);

                    gfx.DrawString("第 " + i + " 页 / 共 " + total + " 页", fontBody, XBrushes.Gray,
                        new XRect(0, page.Height.Point - 40, page.Width.Point - 40, 20), XStringFormats.TopRight);
                }
            }
            doc.Save(path);
            doc.Close();

            using (var read = PdfReader.Open(path, PdfDocumentOpenMode.Import))
            {
                if (read.PageCount != total) throw new Exception("PDF 页数异常: " + read.PageCount);
            }
            string sha = Sha256Helper.ComputeFile(path);
            if (sha.Length != 64) throw new Exception("SHA-256 长度异常");
            sb.AppendLine("    PDF=" + path + " SIZE=" + new FileInfo(path).Length + " SHA256=" + sha);
        }

        private static void Exec(SQLiteConnection c, string sql)
        {
            using (var cmd = c.CreateCommand()) { cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        }
        private static void Exec(SQLiteConnection c, SQLiteTransaction tx, string sql)
        {
            using (var cmd = c.CreateCommand()) { cmd.Transaction = tx; cmd.CommandText = sql; cmd.ExecuteNonQuery(); }
        }
        private static object Scalar(SQLiteConnection c, string sql)
        {
            using (var cmd = c.CreateCommand()) { cmd.CommandText = sql; return cmd.ExecuteScalar(); }
        }
    }
}
