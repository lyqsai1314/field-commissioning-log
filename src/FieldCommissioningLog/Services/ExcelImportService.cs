using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using ClosedXML.Excel;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// Excel 导入解析与预览（ClosedXML 解析为内存模型，不写库、不执行宏、不解析外部链接）。
    /// 支持两类文件：
    ///  A. 标准模板：包含「任务信息」「检查清单」两个工作表；
    ///  B. 参考清单（单表，例如 MPMES / MP视觉 调试确认清单）：表头含 检测大类/检查细分/默认检查此功能/默认必加项/说明 等列，
    ///     「检测大类」合并单元格向下顺延；任务编号/名称在预览窗口由用户补填。
    /// </summary>
    public sealed class ExcelImportService
    {
        public const string SourceStandard = "Standard";
        public const string SourceReference = "Reference";
        public const string SourceUnknown = "Unknown";
        public const string SourceChannelClosedXml = "ClosedXML";
        public const string SourceChannelExcelCom = "ExcelCOM";

        public ImportPreview ParseFile(string filePath)
        {
            if (!File.Exists(filePath)) throw new FileNotFoundException("Excel 文件不存在：" + filePath, filePath);

            var preview = new ImportPreview
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                FileSize = new FileInfo(filePath).Length,
                Sha256 = Sha256Helper.ComputeFile(filePath),
                TaskInfo = new TaskInfoDraft()
            };

            preview.SourceChannel = SourceChannelClosedXml;
            using (var wb = new ClosedXmlWorkbookGrid(filePath))
            {
                ParseBook(wb, preview);
            }
            return preview;
        }

        /// <summary>普通 XLSX 文件（ClosedXML 通道）解析并返回预览。</summary>
        public ImportPreview ParseFileWithExcelCom(string filePath)
        {
            if (!File.Exists(filePath))
                throw new ExcelComException(ExcelComErrorKind.FileNotFound, ExcelComErrors.Describe(ExcelComErrorKind.FileNotFound, filePath ?? string.Empty));
            var preview = CreatePreviewStub(filePath);
            preview.SourceChannel = SourceChannelExcelCom;
            using (var wb = new ExcelComWorkbookGrid(filePath))
            {
                ParseBook(wb, preview);
            }
            return preview;
        }

        private static ImportPreview CreatePreviewStub(string filePath)
        {
            return new ImportPreview
            {
                FilePath = filePath,
                FileName = Path.GetFileName(filePath),
                FileSize = new FileInfo(filePath).Length,
                Sha256 = Sha256Helper.ComputeFile(filePath),
                TaskInfo = new TaskInfoDraft(),
                SourceChannel = SourceChannelClosedXml
            };
        }

        /// <summary>两条通道（ClosedXML / Excel COM）共用的工作表识别、字段与行解析入口。</summary>
        private void ParseBook(IWorkbookGrid wb, ImportPreview preview)
        {
            foreach (var ws in wb.Sheets) preview.SheetNames.Add(ws.Name);

            var infoSheet = wb.Sheets.FirstOrDefault(w => w.Name == "任务信息");
            var listSheet = wb.Sheets.FirstOrDefault(w => w.Name == "检查清单");
            if (infoSheet != null && listSheet != null)
            {
                preview.SourceKind = SourceStandard;
                preview.TaskInfoFromFile = true;
                ReadTemplateVersion(wb, preview);
                ReadInfoSheet(infoSheet, preview);
                ReadListSheet(listSheet, preview);
            }
            else if (TryParseReferenceSheet(wb, preview))
            {
                preview.SourceKind = SourceReference;
                preview.TaskInfoFromFile = false;
            }
            else
            {
                preview.SourceKind = SourceUnknown;
                preview.Errors.Add(new ImportError
                {
                    Sheet = "工作簿",
                    Reason = "缺少必需工作表：任务信息、检查清单（也未识别到参考清单的 检查细分/检查项目 表头）。"
                });
            }

            if (preview.SourceKind != SourceUnknown) FinalizeRows(preview);
        }

        /// <summary>根据目标任务的当前有效条目做差异分析（新增/重复/内容变更/移除/文件内重复）。</summary>
        public void Analyze(ImportPreview preview, IList<TaskItem> activeItems, string mode)
        {
            if (preview == null) throw new ArgumentNullException(nameof(preview));
            var items = activeItems ?? new List<TaskItem>();

            preview.CountNew = preview.CountDuplicate = preview.CountChanged = preview.CountInFileDuplicate = preview.CountRemoved = 0;
            preview.ConflictSummaries.Clear();
            preview.Removed.Clear();
            foreach (var r in preview.Rows) { r.Classification = null; r.MatchedTaskItemId = null; r.DiffFields.Clear(); }

            var byCode = new Dictionary<string, TaskItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
            {
                if (!byCode.ContainsKey(it.CheckCode)) byCode[it.CheckCode] = it;
            }

            // 文件内重复检查编号：第一次出现正常分类，后续出现标记 InFileDuplicate 并列出冲突
            var firstSeen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            var dupeGroups = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in preview.Rows)
            {
                if (!firstSeen.ContainsKey(row.CheckCode))
                {
                    firstSeen[row.CheckCode] = row.ExcelRow;
                }
                else
                {
                    row.Classification = "InFileDuplicate";
                    List<int> group;
                    if (!dupeGroups.TryGetValue(row.CheckCode, out group))
                    {
                        group = new List<int> { firstSeen[row.CheckCode] };
                        dupeGroups[row.CheckCode] = group;
                    }
                    group.Add(row.ExcelRow);
                }
            }
            foreach (var g in dupeGroups)
            {
                preview.ConflictSummaries.Add("文件内重复编号 " + g.Key + "（Excel 行 " + string.Join("、", g.Value) + "）");
            }

            foreach (var row in preview.Rows)
            {
                if (row.Classification == "InFileDuplicate") continue;
                TaskItem match;
                if (byCode.TryGetValue(row.CheckCode, out match))
                {
                    var diffs = DiffFields(row, match);
                    if (diffs.Count == 0)
                    {
                        row.Classification = "Duplicate";
                    }
                    else
                    {
                        row.Classification = "Changed";
                        row.DiffFields = diffs;
                        row.MatchedTaskItemId = match.TaskItemId;
                        preview.ConflictSummaries.Add("内容变更 " + row.CheckCode + "：字段 " + string.Join("、", diffs));
                    }
                }
                else
                {
                    row.Classification = "New";
                }
            }

            if (mode == ImportModes.ReplaceList)
            {
                var fileCodes = new HashSet<string>(preview.Rows.Select(r => r.CheckCode), StringComparer.OrdinalIgnoreCase);
                foreach (var it in items)
                {
                    if (it.Source == ItemSources.Excel && !fileCodes.Contains(it.CheckCode))
                    {
                        preview.Removed.Add(new RemovedItemInfo
                        {
                            TaskItemId = it.TaskItemId,
                            CheckCode = it.CheckCode,
                            ItemName = it.ItemName,
                            CurrentStatus = it.CurrentStatus
                        });
                        preview.ConflictSummaries.Add("替换清单将撤销（历史保留）：" + it.CheckCode + " " + it.ItemName);
                    }
                }
                preview.CountRemoved = preview.Removed.Count;
            }

            preview.CountNew = preview.Rows.Count(r => r.Classification == "New");
            preview.CountDuplicate = preview.Rows.Count(r => r.Classification == "Duplicate");
            preview.CountChanged = preview.Rows.Count(r => r.Classification == "Changed");
            preview.CountInFileDuplicate = preview.Rows.Count(r => r.Classification == "InFileDuplicate");
        }

        private static List<string> DiffFields(ImportPreviewRow row, TaskItem item)
        {
            var diffs = new List<string>();
            if (!string.Equals(row.ItemName ?? "", item.ItemName ?? "", StringComparison.Ordinal)) diffs.Add("检查项目");
            if (!string.Equals(row.Category ?? "", item.Category ?? "", StringComparison.Ordinal)) diffs.Add("分类");
            if (!string.Equals(row.Post ?? "", item.Post ?? "", StringComparison.Ordinal)) diffs.Add("岗位");
            if (!string.Equals(row.CheckStandard ?? "", item.CheckStandard ?? "", StringComparison.Ordinal)) diffs.Add("检查标准");
            if (row.IsRequired != item.IsRequired) diffs.Add("是否必做");
            if (row.DefaultCheck != item.DefaultCheck) diffs.Add("默认检查");
            if (row.DefaultRequired != item.DefaultRequired) diffs.Add("默认必加");
            if (!string.Equals(row.DefaultRemark ?? "", item.DefaultRemark ?? "", StringComparison.Ordinal)) diffs.Add("默认备注");
            return diffs;
        }

        private static void FinalizeRows(ImportPreview preview)
        {
            var used = new HashSet<string>(preview.Rows.Where(r => !r.IsTempCode).Select(r => r.CheckCode), StringComparer.OrdinalIgnoreCase);
            int seq = 1;
            string prefix = preview.SourceKind == SourceReference ? "AUTO-" : "TMP-";
            foreach (var row in preview.Rows.Where(r => r.IsTempCode))
            {
                string code;
                do
                {
                    code = prefix + seq.ToString("000");
                    seq++;
                } while (used.Contains(code));
                row.CheckCode = code;
                used.Add(code);
            }
            preview.ValidRows = preview.Rows.Count;
            preview.TotalRows = preview.Rows.Count + preview.ErrorRows;
            preview.CountTempCodes = preview.Rows.Count(r => r.IsTempCode);
            preview.CountNew = preview.Rows.Count(r => r.Classification == null || r.Classification == "New");
        }

        private static void ReadTemplateVersion(IWorkbookGrid wb, ImportPreview preview)
        {
            var note = wb.Sheets.FirstOrDefault(w => w.Name.Trim() == "说明");
            if (note == null) return;
            int lastRow = note.LastRow;
            for (int r = 1; r <= lastRow; r++)
            {
                string k = note.Cell(r, 1);
                string v = note.Cell(r, 2);
                if (k.IndexOf("TemplateVersion", StringComparison.OrdinalIgnoreCase) >= 0) preview.TemplateVersion = v;
            }
        }

        private static void ReadInfoSheet(ISheetGrid ws, ImportPreview preview)
        {
            var known = new HashSet<string>(new[]
            {
                "任务编号", "任务名称", "项目", "项目名称", "设备/产线", "设备", "机台", "产品型号", "原产品型号", "新产品型号", "任务类型", "清单版本", "部门", "备注"
            });
            var values = new Dictionary<string, string>();
            var rows = new Dictionary<string, int>();
            int lastRow = ws.LastRow;
            for (int r = 1; r <= lastRow; r++)
            {
                string key = Normalize(ws.Cell(r, 1));
                string val = ws.Cell(r, 2);
                if (key.Length == 0) continue;
                if (key == "字段" && (val == "内容" || val.Length == 0)) continue;
                if (!known.Contains(key))
                {
                    preview.Warnings.Add("任务信息 第" + r + "行 未知字段已忽略：" + ws.Cell(r, 1));
                    continue;
                }
                if (values.ContainsKey(key)) continue;
                values[key] = val;
                rows[key] = r;
            }

            var t = preview.TaskInfo;
            t.TaskNo = Get(values, "任务编号");
            t.TaskName = Get(values, "任务名称");
            t.ProjectName = Get(values, "项目").Length > 0 ? Get(values, "项目") : Get(values, "项目名称");
            t.Equipment = Get(values, "机台").Length > 0 ? Get(values, "机台")
                : (Get(values, "设备").Length > 0 ? Get(values, "设备") : Get(values, "设备/产线"));
            string productModel = Get(values, "产品型号");
            if (productModel.Length == 0) productModel = Get(values, "新产品型号");
            if (productModel.Length == 0) productModel = Get(values, "原产品型号");
            t.OldProductModel = string.Empty;
            t.ProductModel = productModel;
            t.TaskType = Get(values, "任务类型");
            t.ListVersion = Get(values, "清单版本");
            t.Department = Get(values, "部门");
            t.Remark = Get(values, "备注");

            if (t.TaskNo.Length == 0)
            {
                int row; rows.TryGetValue("任务编号", out row);
                preview.Errors.Add(new ImportError { Sheet = "任务信息", Row = row, Column = "任务编号", Reason = "必填字段为空或缺失" });
            }
            if (t.TaskName.Length == 0)
            {
                int row; rows.TryGetValue("任务名称", out row);
                preview.Errors.Add(new ImportError { Sheet = "任务信息", Row = row, Column = "任务名称", Reason = "必填字段为空或缺失" });
            }
        }

        private static void ReadListSheet(ISheetGrid ws, ImportPreview preview)
        {
            int lastRow = ws.LastRow;
            int lastCol = ws.LastCol;
            if (lastRow == 0 || lastCol == 0)
            {
                preview.Errors.Add(new ImportError { Sheet = "检查清单", Row = 0, Column = "", Reason = "工作表为空" });
                return;
            }

            int headerRow = 0;
            for (int r = 1; r <= Math.Min(lastRow, 10) && headerRow == 0; r++)
            {
                for (int c = 1; c <= lastCol; c++)
                {
                    string n = Normalize(ws.Cell(r, c));
                    if (n == "检查项目" || n == "检查编号") { headerRow = r; break; }
                }
            }
            if (headerRow == 0)
            {
                preview.Errors.Add(new ImportError { Sheet = "检查清单", Row = 0, Column = "检查项目", Reason = "未找到表头行（需包含 检查项目 列）" });
                return;
            }

            var colMap = new Dictionary<string, int>();
            for (int c = 1; c <= lastCol; c++)
            {
                string n = Normalize(ws.Cell(headerRow, c));
                if (n.Length == 0) continue;
                switch (n)
                {
                    case "检查编号": colMap["code"] = c; break;
                    case "岗位": colMap["post"] = c; break;
                    case "分类": colMap["category"] = c; break;
                    case "检查项目": colMap["item"] = c; break;
                    case "检查标准": colMap["std"] = c; break;
                    case "是否必做": colMap["req"] = c; break;
                    case "排序": colMap["sort"] = c; break;
                    case "默认备注": colMap["remark"] = c; break;
                    default: preview.Warnings.Add("检查清单 未知列已忽略：" + ws.Cell(headerRow, c)); break;
                }
            }
            if (!colMap.ContainsKey("item"))
            {
                preview.Errors.Add(new ImportError { Sheet = "检查清单", Row = headerRow, Column = "检查项目", Reason = "缺少必需列：检查项目" });
                return;
            }

            int seq = 0;
            for (int r = headerRow + 1; r <= lastRow; r++)
            {
                bool anyValue = false;
                for (int c = 1; c <= lastCol; c++)
                {
                    if (ws.Cell(r, c).Length > 0) { anyValue = true; break; }
                }
                if (!anyValue)
                {
                    preview.SkippedEmptyRows++;
                    continue;
                }
                seq++;
                string name = GetCol(ws, r, colMap, "item");
                if (name.Length == 0)
                {
                    preview.ErrorRows++;
                    preview.Errors.Add(new ImportError { Sheet = "检查清单", Row = r, Column = "检查项目", Reason = "检查项目为空" });
                    continue;
                }

                var row = new ImportPreviewRow
                {
                    ExcelRow = r,
                    ItemName = name,
                    CheckCode = GetCol(ws, r, colMap, "code"),
                    Post = GetCol(ws, r, colMap, "post"),
                    Category = GetCol(ws, r, colMap, "category"),
                    CheckStandard = GetCol(ws, r, colMap, "std"),
                    DefaultRemark = GetCol(ws, r, colMap, "remark")
                };
                if (row.CheckCode.Length == 0) row.IsTempCode = true;

                string reqText = GetCol(ws, r, colMap, "req");
                if (reqText.Length == 0) row.IsRequired = true;
                else
                {
                    bool parsed;
                    if (TryParseBool(reqText, out parsed))
                    {
                        row.IsRequired = parsed;
                        row.DefaultRequired = parsed; // 标准模板“是否必做”同时作为默认必加项
                    }
                    else
                    {
                        row.IsRequired = true;
                        preview.Warnings.Add("检查清单 第" + r + "行 是否必做 值无法识别（" + reqText + "），按“是”处理。");
                    }
                }

                string sortText = GetCol(ws, r, colMap, "sort");
                int sort;
                if (sortText.Length == 0) row.SortOrder = seq;
                else if (int.TryParse(sortText, out sort)) row.SortOrder = sort;
                else
                {
                    row.SortOrder = seq;
                    preview.Warnings.Add("检查清单 第" + r + "行 排序 非数字（" + sortText + "），按行序处理。");
                }

                preview.Rows.Add(row);
            }

            if (preview.Rows.Count == 0 && preview.ErrorRows == 0)
            {
                preview.Errors.Add(new ImportError { Sheet = "检查清单", Row = headerRow, Column = "", Reason = "未解析到任何有效检查项" });
            }
        }

        private static bool TryParseReferenceSheet(IWorkbookGrid wb, ImportPreview preview)
        {
            foreach (var ws in wb.Sheets)
            {
                int lastRow = ws.LastRow;
                int lastCol = ws.LastCol;
                if (lastRow == 0 || lastCol == 0) continue;

                int headerRow = 0;
                var colMap = new Dictionary<string, int>();
                for (int r = 1; r <= Math.Min(lastRow, 20) && headerRow == 0; r++)
                {
                    var map = new Dictionary<string, int>();
                    for (int c = 1; c <= lastCol; c++)
                    {
                        string n = Normalize(ws.Cell(r, c));
                        if (n.Length == 0) continue;
                        if (IsItemHeader(n)) map["item"] = c;
                        else if (IsCategoryHeader(n)) map["category"] = c;
                        else if (n == "检查编号") map["code"] = c;
                        else if (n == "岗位") map["post"] = c;
                        else if (n == "检查标准" || n == "检查要求") map["std"] = c;
                        else if (n == "默认必加项" || n == "必做") map["req_strong"] = c;
                        else if (n == "默认检查此功能") map["req_weak"] = c;
                        else if (n == "排序") map["sort"] = c;
                        else if (n == "说明" || n == "NG原因说明" || n == "默认备注") map["remark"] = c;
                    }
                    if (map.ContainsKey("item")) { headerRow = r; colMap = map; break; }
                }
                if (headerRow == 0) continue;

                preview.SourceKind = SourceReference;
                preview.TaskInfoFromFile = false;

                // 标题：表头之前的第一个非空单元格（如 “MES调试自查清单”）
                string title = string.Empty;
                for (int r = 1; r < headerRow && title.Length == 0; r++)
                {
                    for (int c = 1; c <= lastCol; c++)
                    {
                        string s = ws.Cell(r, c);
                        if (s.Length > 0) { title = s; break; }
                    }
                }
                preview.TaskInfo = new TaskInfoDraft { TaskName = title };

                string currentCategory = string.Empty;
                int seq = 0;
                for (int r = headerRow + 1; r <= lastRow; r++)
                {
                    bool anyValue = false;
                    for (int c = 1; c <= lastCol; c++)
                    {
                        if (ws.Cell(r, c).Length > 0) { anyValue = true; break; }
                    }
                    if (!anyValue) { preview.SkippedEmptyRows++; continue; }

                    string category = GetCol(ws, r, colMap, "category");
                    if (category.Length > 0) currentCategory = category;

                    string name = GetCol(ws, r, colMap, "item");
                    if (name.Length == 0)
                    {
                        // 分类横幅行（如 “2D面阵视觉调试自查清单”），已用于更新 currentCategory
                        continue;
                    }
                    seq++;

                    var row = new ImportPreviewRow
                    {
                        ExcelRow = r,
                        ItemName = name,
                        Category = currentCategory,
                        CheckCode = GetCol(ws, r, colMap, "code"),
                        Post = GetCol(ws, r, colMap, "post"),
                        CheckStandard = GetCol(ws, r, colMap, "std"),
                        DefaultRemark = GetCol(ws, r, colMap, "remark")
                    };
                    if (row.CheckCode.Length == 0) row.IsTempCode = true;

                    // 标准清单语义：默认检查此功能 / 默认必加项 两列各自独立保存，空白保持“未指定”（null），不推断
                    string checkText = colMap.ContainsKey("req_weak") ? GetCol(ws, r, colMap, "req_weak") : string.Empty;
                    string mustText = colMap.ContainsKey("req_strong") ? GetCol(ws, r, colMap, "req_strong") : string.Empty;
                    row.DefaultCheck = ParseNullableBool(checkText, preview, r, "默认检查此功能");
                    row.DefaultRequired = ParseNullableBool(mustText, preview, r, "默认必加项");
                    // 兼容旧字段：默认必加项优先，其次默认检查此功能；两列皆空不再推断为必做
                    row.IsRequired = row.DefaultRequired ?? row.DefaultCheck ?? false;
                    if (row.DefaultCheck == false && row.DefaultRequired == true)
                    {
                        preview.Warnings.Add("检查清单 第" + r + "行 默认检查此功能=否 但 默认必加项=是，存在语义冲突，请确认后导入（不会自动纠正）。");
                    }

                    string sortText = GetCol(ws, r, colMap, "sort");
                    int sort;
                    row.SortOrder = int.TryParse(sortText, out sort) ? sort : seq;

                    preview.Rows.Add(row);
                }

                if (preview.Rows.Count == 0)
                {
                    preview.Errors.Add(new ImportError { Sheet = ws.Name, Row = headerRow, Column = "", Reason = "未解析到任何有效检查项" });
                }
                return true;
            }
            return false;
        }

        private static bool IsItemHeader(string n)
        {
            return n == "检查细分" || n == "检查项目" || n == "检查内容" || n == "检查项";
        }

        private static bool IsCategoryHeader(string n)
        {
            return n == "检测大类" || n == "检查大类" || n == "分类" || n == "大类";
        }

        /// <summary>把“是/否/是(必做)”等解析为可空布尔；空白返回 null（未指定），无法识别时告警并按未指定处理。</summary>
        private static bool? ParseNullableBool(string text, ImportPreview preview, int row, string columnName)
        {
            string t = (text ?? string.Empty).Trim();
            if (t.Length == 0) return null;
            bool parsed;
            if (TryParseBool(t, out parsed)) return parsed;
            preview.Warnings.Add("检查清单 第" + row + "行 " + columnName + " 值无法识别（" + t + "），按“未指定”处理。");
            return null;
        }

        private static bool TryParseBool(string text, out bool value)
        {
            string s = Normalize(text).ToLowerInvariant();
            if (s == "是" || s == "y" || s == "yes" || s == "true" || s == "1" || s == "必做") { value = true; return true; }
            if (s == "否" || s == "n" || s == "no" || s == "false" || s == "0") { value = false; return true; }
            value = true;
            return false;
        }

        private static string GetCell(ISheetGrid ws, int row, int col)
        {
            return ws == null ? string.Empty : (ws.Cell(row, col) ?? string.Empty);
        }

        private static string GetCol(ISheetGrid ws, int row, Dictionary<string, int> map, string key)
        {
            int col;
            if (!map.TryGetValue(key, out col)) return string.Empty;
            return ws.Cell(row, col);
        }

        private static string Get(Dictionary<string, string> map, string key)
        {
            string v;
            return map.TryGetValue(key, out v) ? (v ?? string.Empty) : string.Empty;
        }

        private static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            foreach (char ch in s)
            {
                if (!char.IsWhiteSpace(ch)) sb.Append(ch);
            }
            return sb.ToString();
        }
    }
}
