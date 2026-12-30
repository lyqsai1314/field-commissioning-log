using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;

namespace FieldCommissioningLog.Services
{
    public enum ExcelComErrorKind
    {
        ExcelNotInstalled,
        StartFailed,
        FileNotFound,
        FileCorrupted,
        DecryptPermissionDenied,
        PolicyOrPluginDenied,
        OpenFailed,
        ReadFailed
    }

    /// <summary>Excel COM 通道的可识别错误（区分 Excel 未安装 / COM 启动失败 / 文件损坏 / 无解密权限 / 公司插件拒绝）。</summary>
    public sealed class ExcelComException : Exception
    {
        public ExcelComErrorKind Kind { get; private set; }

        public ExcelComException(ExcelComErrorKind kind, string message, Exception inner = null)
            : base(message, inner)
        {
            Kind = kind;
        }
    }

    public static class ExcelComErrors
    {
        public static string Describe(ExcelComErrorKind kind, string detail)
        {
            switch (kind)
            {
                case ExcelComErrorKind.ExcelNotInstalled:
                    return "未检测到 Microsoft Excel（桌面版 Office）：公司加密工作簿必须由当前 Windows 用户已获授权的 Excel 正常打开解密后读取。请安装已授权的 Excel 后重试，或将文件另存为普通 XLSX 后使用普通导入通道。";
                case ExcelComErrorKind.StartFailed:
                    return "无法启动 Excel COM 进程（可能被安全策略或权限阻止、Excel 正忙或安装损坏）：" + detail;
                case ExcelComErrorKind.FileNotFound:
                    return "Excel 文件不存在：" + detail;
                case ExcelComErrorKind.FileCorrupted:
                    return "Excel 无法打开该文件：文件可能已损坏、扩展名与内容不符或不是有效工作簿。" + detail;
                case ExcelComErrorKind.DecryptPermissionDenied:
                    return "当前 Windows 用户没有该工作簿的解密/访问权限（文件可能受密码、信息权限管理或公司加密系统保护；本软件不绕过任何权限）：" + detail;
                case ExcelComErrorKind.PolicyOrPluginDenied:
                    return "公司文档安全策略 / Office 授权插件拒绝了本次访问（本软件不绕过任何 DRM/权限）：" + detail;
                default:
                    return "Excel COM 只读打开失败：" + detail;
            }
        }

        private static bool HasAny(string text, params string[] keys)
        {
            foreach (var k in keys)
            {
                if (text.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        /// <summary>按异常 HResult 与消息把 Excel COM 失败归类为可识别的错误类型。</summary>
        public static ExcelComErrorKind Classify(Exception ex)
        {
            if (ex == null) return ExcelComErrorKind.OpenFailed;
            if (ex is ExcelComException) return ((ExcelComException)ex).Kind;
            if (ex is FileNotFoundException) return ExcelComErrorKind.FileNotFound;
            string msg = (ex.Message ?? string.Empty).ToLowerInvariant();
            int hr = ex.HResult;
            if (hr == unchecked((int)0x800401F3) || hr == unchecked((int)0x80040154) || hr == unchecked((int)0x80070002))
                return ExcelComErrorKind.ExcelNotInstalled;
            if (hr == unchecked((int)0x80080005))
                return ExcelComErrorKind.StartFailed;

            // 先判断公司安全策略 / 插件拒绝（消息往往同时含“加密”“受保护”等词）
            if (HasAny(msg, "插件", "加载项", "外挂", "add-in", "addin", "文档安全", "安全策略", "策略拒绝", "drm", "dlp", "商业秘密", "受控", "policy", "blocked by"))
                return ExcelComErrorKind.PolicyOrPluginDenied;
            // 再判断密码 / 解密权限
            if (HasAny(msg, "密码", "password", "加密", "encrypt", "保护", "protect", "权限", "permission", "拒绝访问", "access is denied", "access denied", "irm", "信息权利", "e_accessdenied", "unauthor"))
                return ExcelComErrorKind.DecryptPermissionDenied;
            // 文件损坏 / 格式不符 / 无法访问
            if (HasAny(msg, "不能访问", "无法访问", "cannot access", "损坏", "corrupt", "different format", "格式", "扩展名", "extension", "不是有效", "invalid file", "read-only", "只读") ||
                hr == unchecked((int)0x800A03EC) || hr == unchecked((int)0x800A03ED) || hr == unchecked((int)0x800A03EE))
                return ExcelComErrorKind.FileCorrupted;
            return ExcelComErrorKind.OpenFailed;
        }
    }

    /// <summary>
    /// 公司加密 Excel 通道：通过当前 Windows 用户已授权的 Microsoft Excel（COM 自动化，late-binding，不引入 Interop 程序集）
    /// 以只读方式打开工作簿（由 Office/公司授权插件正常解密），把单元格值读入内存网格后立即关闭，不落盘明文临时文件；
    /// 禁用宏与事件、不更新外部链接、不修改原文件；只退出本程序自己创建的 Excel 实例。
    /// </summary>
    public sealed class ExcelComWorkbookGrid : IWorkbookGrid
    {
        /// <summary>测试钩子：解析 Excel.Application 的 COM 类型；返回 null 表示 Excel 未安装。</summary>
        public static Func<Type> TypeResolver = delegate { return Type.GetTypeFromProgID("Excel.Application"); };
        /// <summary>测试钩子：创建 Excel COM 实例。</summary>
        public static Func<Type, object> InstanceFactory = delegate(Type t) { return Activator.CreateInstance(t); };

        private sealed class ComSheetGrid : ISheetGrid
        {
            private readonly string _name;
            private readonly object[,] _values;
            private readonly int _firstRow;
            private readonly int _firstCol;
            private readonly int _rowCount;
            private readonly int _colCount;

            public ComSheetGrid(string name, object[,] values, int firstRow, int firstCol)
            {
                _name = (name ?? string.Empty).Trim();
                _values = values ?? new object[0, 0];
                _firstRow = firstRow;
                _firstCol = firstCol;
                _rowCount = _values.GetLength(0);
                _colCount = _values.GetLength(1);
            }

            public string Name { get { return _name; } }

            public int LastRow { get { return _rowCount == 0 ? 0 : _firstRow + _rowCount - 1; } }

            public int LastCol { get { return _colCount == 0 ? 0 : _firstCol + _colCount - 1; } }

            public string Cell(int row, int col)
            {
                int ri = row - _firstRow;
                int ci = col - _firstCol;
                if (ri < 0 || ci < 0 || ri >= _rowCount || ci >= _colCount) return string.Empty;
                return FormatValue(_values[ri, ci]);
            }
        }

        private static string FormatValue(object v)
        {
            if (v == null || v is DBNull) return string.Empty;
            if (v is string) return ((string)v).Trim();
            if (v is double)
            {
                double d = (double)v;
                if (Math.Abs(d - Math.Round(d)) < 1e-9 && Math.Abs(d) < 1e15)
                    return ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture);
                return d.ToString("0.###############", CultureInfo.InvariantCulture);
            }
            if (v is int || v is long || v is decimal) return Convert.ToString(v, CultureInfo.InvariantCulture).Trim();
            if (v is bool) return ((bool)v) ? "TRUE" : "FALSE";
            if (v is DateTime) return ((DateTime)v).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            return Convert.ToString(v, CultureInfo.InvariantCulture).Trim();
        }

        private readonly List<ISheetGrid> _sheets = new List<ISheetGrid>();

        public List<ISheetGrid> Sheets { get { return _sheets; } }

        public static bool IsExcelInstalled()
        {
            try
            {
                var t = TypeResolver();
                return t != null;
            }
            catch
            {
                return false;
            }
        }

        public ExcelComWorkbookGrid(string filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
                throw new ExcelComException(ExcelComErrorKind.FileNotFound, ExcelComErrors.Describe(ExcelComErrorKind.FileNotFound, filePath ?? string.Empty));
            // Excel 进程的工作目录与本程序不同：必须传绝对路径
            string fullPath = Path.GetFullPath(filePath);

            Type excelType = null;
            try { excelType = TypeResolver(); }
            catch { excelType = null; }
            if (excelType == null)
                throw new ExcelComException(ExcelComErrorKind.ExcelNotInstalled, ExcelComErrors.Describe(ExcelComErrorKind.ExcelNotInstalled, "ProgID Excel.Application 未注册"));

            object excelObj;
            try
            {
                excelObj = InstanceFactory(excelType);
            }
            catch (Exception ex)
            {
                var kind = ExcelComErrors.Classify(ex);
                if (kind == ExcelComErrorKind.ExcelNotInstalled || kind == ExcelComErrorKind.StartFailed)
                    throw new ExcelComException(kind, ExcelComErrors.Describe(kind, ex.Message), ex);
                throw new ExcelComException(ExcelComErrorKind.StartFailed, ExcelComErrors.Describe(ExcelComErrorKind.StartFailed, ex.Message), ex);
            }
            if (excelObj == null)
                throw new ExcelComException(ExcelComErrorKind.StartFailed, ExcelComErrors.Describe(ExcelComErrorKind.StartFailed, "创建 Excel COM 实例返回空"));

            dynamic excel = excelObj;
            object wbObj = null;
            try
            {
                try { excel.Visible = false; } catch { }
                try { excel.DisplayAlerts = false; } catch { }
                try { excel.ScreenUpdating = false; } catch { }
                try { excel.EnableEvents = false; } catch { }
                try { excel.AskToUpdateLinks = false; } catch { }
                try { excel.UserControl = false; } catch { }
                // msoAutomationSecurityForceDisable = 3：禁用宏（不执行任何 VBA/宏）
                try { excel.AutomationSecurity = 3; } catch { }

                try
                {
                    // Workbooks.Open(Filename, UpdateLinks=0 不刷新外部链接, ReadOnly=true 只读)；其余参数保持默认
                    wbObj = excel.Workbooks.Open(fullPath, 0, true);
                }
                catch (Exception ex)
                {
                    var kind = ExcelComErrors.Classify(ex);
                    throw new ExcelComException(kind, ExcelComErrors.Describe(kind, ex.Message), ex);
                }
                if (wbObj == null)
                    throw new ExcelComException(ExcelComErrorKind.OpenFailed, ExcelComErrors.Describe(ExcelComErrorKind.OpenFailed, "Workbooks.Open 返回空"));

                dynamic wb = wbObj;
                try
                {
                    int count = Convert.ToInt32(wb.Worksheets.Count);
                    for (int i = 1; i <= count; i++)
                    {
                        object wsObj = wb.Worksheets[i];
                        try
                        {
                            dynamic ws = wsObj;
                            string name = Convert.ToString(ws.Name) ?? string.Empty;
                            object usedObj = ws.UsedRange;
                            if (usedObj == null)
                            {
                                _sheets.Add(new ComSheetGrid(name, new object[0, 0], 1, 1));
                                continue;
                            }
                            dynamic ur = usedObj;
                            int firstRow = Convert.ToInt32(ur.Row);
                            int firstCol = Convert.ToInt32(ur.Column);
                            int rows = Convert.ToInt32(ur.Rows.Count);
                            int cols = Convert.ToInt32(ur.Columns.Count);
                            if (rows <= 0 || cols <= 0 || rows > 200000 || cols > 4096)
                            {
                                _sheets.Add(new ComSheetGrid(name, new object[0, 0], 1, 1));
                                continue;
                            }
                            object val = ur.Value2;
                            var arr = new object[rows, cols];
                            if (rows == 1 && cols == 1)
                            {
                                arr[0, 0] = val;
                            }
                            else
                            {
                                var a = val as Array;
                                if (a != null && a.Rank == 2)
                                {
                                    int lb0 = a.GetLowerBound(0), lb1 = a.GetLowerBound(1);
                                    for (int r = 0; r < rows; r++)
                                    {
                                        for (int c = 0; c < cols; c++)
                                        {
                                            arr[r, c] = a.GetValue(lb0 + r, lb1 + c);
                                        }
                                    }
                                }
                            }
                            _sheets.Add(new ComSheetGrid(name, arr, firstRow, firstCol));
                        }
                        finally
                        {
                            try { Marshal.ReleaseComObject(wsObj); } catch { }
                        }
                    }
                }
                catch (ExcelComException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new ExcelComException(ExcelComErrorKind.ReadFailed, ExcelComErrors.Describe(ExcelComErrorKind.ReadFailed, ex.Message), ex);
                }
            }
            finally
            {
                // 只关闭本程序创建的工作簿并退出本程序创建的 Excel 实例；不触碰用户已打开的其它 Excel 实例/工作簿
                if (wbObj != null)
                {
                    try { ((dynamic)wbObj).Close(false); } catch { }
                    try { Marshal.ReleaseComObject(wbObj); } catch { }
                }
                try { excel.Quit(); } catch { }
                try { Marshal.ReleaseComObject(excelObj); } catch { }
                excel = null;
                wbObj = null;
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }
        }

        public void Dispose()
        {
            // COM 实例已在构造结束时关闭并退出；网格数据均为内存值，无需释放
        }
    }
}
