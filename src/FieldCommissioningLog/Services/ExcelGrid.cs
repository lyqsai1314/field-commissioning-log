using System;
using System.Collections.Generic;
using System.IO;
using ClosedXML.Excel;

namespace FieldCommissioningLog.Services
{
    /// <summary>只读工作表网格抽象：ClosedXML 与 Excel COM 两条通道统一输出同一套网格，复用同一套解析/校验/差异服务。</summary>
    public interface ISheetGrid
    {
        string Name { get; }
        int LastRow { get; }
        int LastCol { get; }
        /// <summary>返回单元格显示文本（去除首尾空白）；读取失败返回空字符串。</summary>
        string Cell(int row, int col);
    }

    public interface IWorkbookGrid : IDisposable
    {
        List<ISheetGrid> Sheets { get; }
    }

    /// <summary>普通 XLSX 通道：ClosedXML 读取（不执行宏、不解析外部链接）。</summary>
    public sealed class ClosedXmlWorkbookGrid : IWorkbookGrid
    {
        private sealed class SheetGrid : ISheetGrid
        {
            private readonly IXLWorksheet _ws;
            public SheetGrid(IXLWorksheet ws) { _ws = ws; }
            public string Name { get { return (_ws.Name ?? string.Empty).Trim(); } }
            public int LastRow
            {
                get
                {
                    var r = _ws.LastRowUsed();
                    return r == null ? 0 : r.RowNumber();
                }
            }
            public int LastCol
            {
                get
                {
                    var c = _ws.LastColumnUsed();
                    return c == null ? 0 : c.ColumnNumber();
                }
            }
            public string Cell(int row, int col)
            {
                try
                {
                    var cell = _ws.Cell(row, col);
                    if (cell.IsEmpty()) return string.Empty;
                    string s = cell.GetString();
                    return s == null ? string.Empty : s.Trim();
                }
                catch
                {
                    return string.Empty;
                }
            }
        }

        private readonly XLWorkbook _wb;
        private readonly List<ISheetGrid> _sheets = new List<ISheetGrid>();

        public ClosedXmlWorkbookGrid(string filePath)
        {
            using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                _wb = new XLWorkbook(fs);
            }
            foreach (var ws in _wb.Worksheets) _sheets.Add(new SheetGrid(ws));
        }

        public List<ISheetGrid> Sheets { get { return _sheets; } }

        public void Dispose()
        {
            try { _wb.Dispose(); } catch { }
        }
    }
}
