using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FieldCommissioningLog.Models;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace FieldCommissioningLog.Services.Reporting
{
    /// <summary>
    /// 完整任务 PDF 报告渲染器（PDFsharp 6.2.4，MIT）：
    /// - 中文（运行时从 C:\Windows\Fonts 读取微软雅黑，TTC 内存抽取，不随包分发字体）；
    /// - 每页斜向浅色水印：姓名、工号、日期、任务编号；
    /// - 页眉：报告名 + 任务编号；页脚：导出人 + 导出时间 + 第 X 页 / 共 Y 页（两遍渲染求总页数）；
    /// - 自研表格/段落分页布局，表头跨页重复，图片附件等比缩放嵌入。
    /// </summary>
    public static class PdfReportRenderer
    {
        public static void Render(ReportData data, string outputPath)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var resolver = SystemFontResolver.Current; // 确保已安装字体解析器

            // 第一遍：求总页数（页脚占位不参与分页）
            var first = BuildDocument(data, 0);
            int totalPages = first.PageCount;
            first.Close();

            // 第二遍：写入正确的“第 X 页 / 共 Y 页”
            var doc = BuildDocument(data, totalPages);
            doc.Save(outputPath);
            doc.Close();
        }

        private static PdfDocument BuildDocument(ReportData data, int totalPages)
        {
            var doc = new PdfDocument();
            doc.Info.Title = "现场调试台账报告 - " + data.TaskNo;
            doc.Info.Author = data.ExporterName + " (" + data.ExporterEmployeeNo + ")";
            doc.Info.Subject = data.TaskName;
            doc.Info.Creator = "FieldLog V1.0";

            var w = new Writer(doc, data, totalPages);
            w.Begin();

            w.Title("现场调试履历报告");
            w.SubTitle("任务编号 " + data.TaskNo + " · 报告生成于 " + data.ExportTimeText);
            w.Space(4);

            // ============ 信息分级：现场使用内容前置（一~七），审计与技术信息后置（八~十三） ============
            var s = data.Stats;

            // 一、现场执行情况：任务信息 + 执行结果 + 其他记录（使用者打开报告第一眼看到的内容）
            w.Section("一、现场执行情况");
            // 首页只保留现场最关心的任务字段（空值不显示）；其余任务字段移到末尾技术信息页
            string[] headlineKeys = { "任务编号", "任务名称", "项目", "设备 / 机台", "产品型号" };
            w.KeyValueTable(data.TaskFields
                .Where(kv => headlineKeys.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .ToList());
            double activeItems = s.ActiveItems;
            double ratePct = activeItems > 0 ? s.ActiveCompleted * 100.0 / activeItems : 0;
            w.Paragraph("执行结果：完成 " + s.ActiveCompleted + " / " + s.ActiveItems + " 项"
                        + (activeItems > 0 ? "，完成率 " + ratePct.ToString("0.#") + "%；" : "；")
                        + "未完成 " + s.ActiveNotCompleted + " · 异常 " + s.ActiveAbnormal + " · 不适用 " + s.ActiveNotApplicable +
                        " · 未记录 " + s.ActiveNotRecorded
                        + (activeItems > 0 ? "（完成率按已完成 ÷ 有效检查项计算，不适用与未记录不计入完成项）" : string.Empty) + "。", w.FontBody);
            w.Paragraph("其他记录：软件更新 " + s.UpdateCount + " 条 · 问题整改 " + s.IssueCount + " 条（未关闭 " + s.OpenIssueCount +
                        "）· 附件 " + s.AttachmentCount + " 个" +
                        (s.AttachmentMissingCount > 0 ? "（文件缺失 " + s.AttachmentMissingCount + "）" : string.Empty) + "。", w.FontBody);

            // 二、检查条目与当前状态
            w.Section("二、检查条目与当前状态（含已撤销条目）");
            w.Paragraph("共列出 " + s.TotalItems + " 条：有效 " + s.ActiveItems + " 条（完成 " + s.ActiveCompleted + " / 未完成 " + s.ActiveNotCompleted +
                        " / 异常 " + s.ActiveAbnormal + " / 不适用 " + s.ActiveNotApplicable + " / 未记录 " + s.ActiveNotRecorded + "），已撤销 " + s.InactiveItems + " 条。", w.FontBody);
            if (data.Items.Count == 0)
            {
                w.Paragraph("无检查条目。");
            }
            else
            {
                var rows = new List<string[]>();
                foreach (var it in data.Items)
                {
                    rows.Add(new[] { it.CheckCode, it.Category, it.Name, it.StatusText, it.ReviewText, it.SourceText, it.ActiveText, it.Remark });
                }
                w.Table(new[] { "检查编号", "分类", "检查项目", "状态", "复核", "来源", "有效性", "备注" },
                    new[] { 46.0, 50.0, 122.0, 34.0, 34.0, 50.0, 42.0, 145.28 }, rows, 7.5);
            }

            // 三、问题整改
            w.Section("三、问题整改（发现 → 处理 → 附件 → 复测 → 关闭）");
            if (data.Issues.Count == 0)
            {
                w.Paragraph("无问题整改记录。");
            }
            else
            {
                int idx = 1;
                foreach (var iss in data.Issues)
                {
                    w.SubHeading("【问题 " + idx + "】" + iss.Title + (iss.IsClosed ? "（已关闭）" : "（处理中）"));
                    w.Paragraph("基本信息: " + iss.MetaText);
                    if (!string.IsNullOrWhiteSpace(iss.Description)) w.Paragraph("问题描述: " + iss.Description);
                    if (!string.IsNullOrWhiteSpace(iss.ProcessText)) w.Paragraph("处理过程: " + iss.ProcessText);
                    w.Paragraph("复测: " + iss.RetestText);
                    if (!string.IsNullOrWhiteSpace(iss.CloseText)) w.Paragraph(iss.CloseText);
                    if (iss.Logs.Count > 0)
                    {
                        var rows = new List<string[]>();
                        foreach (var l in iss.Logs)
                        {
                            rows.Add(new[] { l.TimeText, l.ActionText, l.Detail, l.OperatorText, l.FlagsText });
                        }
                        w.Table(new[] { "时间", "动作", "内容", "操作人", "标记" },
                            new[] { 74.0, 36.0, 270.0, 80.0, 63.28 }, rows, 7.2);
                    }
                    idx++;
                }
            }

            // 四、软件更新履历
            w.Section("四、软件更新履历");
            if (data.Updates.Count == 0)
            {
                w.Paragraph("无软件更新记录。");
            }
            else
            {
                var rows = new List<string[]>();
                foreach (var u in data.Updates)
                {
                    string result = u.ResultText + (string.IsNullOrEmpty(u.Remark) ? "" : "\n备注: " + u.Remark);
                    rows.Add(new[] { u.TimeText, u.SoftwareName, u.OperationText, u.VersionText, u.ModelText, u.PathsText, u.OperatorText, result, u.FileText });
                }
                w.Table(new[] { "时间", "软件", "操作", "版本", "产品型号", "安装/备份路径", "操作人", "结果", "文件" },
                    new[] { 48.0, 44.0, 36.0, 48.0, 46.0, 78.0, 48.0, 36.0, 139.28 }, rows, 6.8);
            }

            // 五、复核记录
            w.Section("五、复核记录（执行完成与验收复核分离）");
            if (data.Reviews.Count == 0)
            {
                w.Paragraph("无复核记录。");
            }
            else
            {
                var rows = new List<string[]>();
                foreach (var rv in data.Reviews)
                {
                    rows.Add(new[] { rv.TimeText, (rv.Code + " " + rv.Name).Trim(), rv.ResultText, rv.Remark, rv.ReviewerText, rv.FlagsText });
                }
                w.Table(new[] { "时间", "条目", "结果", "复核说明", "复核人", "标记" },
                    new[] { 62.0, 100.0, 34.0, 170.0, 86.0, 71.28 }, rows, 7.4);
            }

            // 六、附件索引
            w.Section("六、附件索引");
            if (data.Attachments.Count == 0)
            {
                w.Paragraph("无附件记录。");
            }
            else
            {
                var rows = new List<string[]>();
                foreach (var a in data.Attachments)
                {
                    rows.Add(new[] { a.FileName, a.LinkText, a.SizeText, a.AddedByText, a.TimeText, a.PathText });
                }
                w.Table(new[] { "文件名", "关联对象", "大小", "添加人", "时间", "相对路径 / 状态" },
                    new[] { 74.0, 62.0, 36.0, 40.0, 58.0, 253.28 }, rows, 7.0);
            }

            // 七、图片附件摘录
            w.Section("七、图片附件摘录");
            int embedded = 0;
            foreach (var a in data.Attachments)
            {
                if (!a.IsImage) continue;
                if (!a.Exists)
                {
                    w.Paragraph("图片缺失（仅索引）: " + a.FileName);
                    continue;
                }
                if (a.SizeBytes > 4 * 1024 * 1024)
                {
                    w.Paragraph("图片较大仅列入索引: " + a.FileName + "（" + a.SizeText + "）");
                    continue;
                }
                if (w.TryDrawImage(a.FullPath, 230, 230, "附件：" + a.FileName + " · " + a.LinkText + " · " + a.TimeText))
                {
                    embedded++;
                }
                else
                {
                    w.Paragraph("图片无法嵌入（格式不受支持或文件损坏）: " + a.FileName);
                }
            }
            if (embedded == 0) w.Paragraph("无可嵌入的图片附件。");

            // ============ 以下为审计与技术信息 ============

            // 八、条目完整变更历史（审计）
            w.Section("八、条目完整变更历史（导入、状态、修改、撤销、补做、复核前记录）");
            if (data.Events.Count == 0)
            {
                w.Paragraph("无条目事件记录。");
            }
            else
            {
                var rows = new List<string[]>();
                foreach (var ev in data.Events)
                {
                    rows.Add(new[] { ev.TimeText, (ev.Code + " " + ev.Name).Trim(), ev.EventText, ev.StatusChangeText, ev.ChangeText, ev.Remark, ev.OperatorText, ev.FlagsText });
                }
                w.Table(new[] { "时间", "条目", "事件", "状态变化", "变更内容（旧值 → 新值）", "备注/说明", "操作人", "标记" },
                    new[] { 60.0, 64.0, 38.0, 48.0, 92.0, 74.0, 62.0, 85.28 }, rows, 7.1);
            }

            // 九、导入原始内容与个人变更/补充记录（审计）
            w.Section("九、导入原始内容与个人变更/补充记录（来源基线只读；个人修订以追加记录表达，不覆盖原文）");
            var originRows = new List<string[]>();
            foreach (var it in data.Items)
            {
                if (string.IsNullOrEmpty(it.OriginText) && string.IsNullOrEmpty(it.ChangesText)) continue;
                originRows.Add(new[] { it.CheckCode, it.OriginText ?? string.Empty,
                    string.IsNullOrEmpty(it.ChangesText) ? "无个人变更/补充记录" : it.ChangesText });
            }
            if (originRows.Count == 0)
            {
                w.Paragraph("无来源基线与个人变更记录。");
            }
            else
            {
                w.Table(new[] { "检查编号", "来源基线（导入原文 / 个人新增初始值）", "个人变更/补充记录（时间 · 账号 · 前后版本 · 原因）" },
                    new[] { 44.0, 190.0, 293.28 }, originRows, 7.2);
            }

            // 十、清单来源与导入批次
            w.Section("十、清单来源与导入批次");
            if (data.Batches.Count == 0)
            {
                w.Paragraph("无导入批次记录。");
            }
            else
            {
                var rows = new List<string[]>();
                foreach (var b in data.Batches)
                {
                    rows.Add(new[] { b.TimeText, b.ModeText, b.FileName, b.SizeText, b.OperatorText, b.Summary + (string.IsNullOrEmpty(b.Note) ? "" : "\n备注: " + b.Note) });
                }
                w.Table(new[] { "时间", "模式", "文件名", "大小", "操作人", "摘要" },
                    new[] { 64.0, 40.0, 82.0, 40.0, 52.0, 245.28 }, rows, 7.2);
            }

            // 十一、参与人员与会话
            w.Section("十一、参与人员与会话");
            if (data.Participants.Count == 0)
            {
                w.Paragraph("无参与人员记录。");
            }
            else
            {
                var rows = new List<string[]>();
                foreach (var p in data.Participants)
                {
                    rows.Add(new[] { p.Name, p.EmployeeNo, p.DeptPost, p.ActionCount.ToString(), p.FirstActionText, p.LastActionText });
                }
                w.Table(new[] { "姓名", "工号", "部门/岗位", "操作记录数", "首次操作", "最近操作" },
                    new[] { 48.0, 48.0, 122.0, 52.0, 126.64, 126.64 }, rows, 7.8);
            }

            w.SubHeading("会话记录（登录 / 锁定 / 解锁 / 登出）");
            if (data.Sessions.Count == 0)
            {
                w.Paragraph("无会话记录。");
            }
            else
            {
                var rows = new List<string[]>();
                foreach (var se in data.Sessions)
                {
                    rows.Add(new[] { se.UserName, se.EmployeeNo, se.LoginText, se.LockText, se.UnlockText, se.LogoutText, se.ReasonText });
                }
                w.Table(new[] { "姓名", "工号", "登录", "锁定", "解锁", "登出", "结束原因" },
                    new[] { 44.0, 44.0, 86.0, 86.0, 86.0, 86.0, 91.28 }, rows, 7.2);
            }

            // 十二、时间异常与补录标记汇总
            w.Section("十二、时间异常与补录标记汇总");
            w.SubHeading("时间异常标记（" + data.Stats.AnomalyCount + "）");
            foreach (var line in data.AnomalyLines) w.Paragraph("· " + line, w.FontSmall);
            w.SubHeading("补录标记（" + data.Stats.BackfillCount + "）");
            foreach (var line in data.BackfillLines) w.Paragraph("· " + line, w.FontSmall);

            // 十三、报告与归档信息（技术信息与完整统计，集中放在报告末尾）
            w.Section("十三、报告与归档信息（技术信息与完整统计）");
            w.KeyValueTable(data.ReportFields);
            // 首页未展示的补充任务字段（类型/版本/部门/备注/创建人/创建时间）集中在末尾，保证信息不丢失
            string[] supplementKeys = { "任务编号", "任务名称", "项目", "设备 / 机台", "产品型号", "任务 ID（系统）" };
            var supplementFields = data.TaskFields
                .Where(kv => !supplementKeys.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .ToList();
            if (supplementFields.Count > 0)
            {
                w.SubHeading("任务补充信息");
                w.KeyValueTable(supplementFields);
            }
            w.SubHeading("条目统计摘要（与明细同一统计口径）");
            w.KeyValueTable(new List<KeyValuePair<string, string>>
            {
                Kv("有效条目", s.ActiveItems + " 条（完成 " + s.ActiveCompleted + " / 未完成 " + s.ActiveNotCompleted + " / 异常 " + s.ActiveAbnormal + " / 不适用 " + s.ActiveNotApplicable + " / 未记录 " + s.ActiveNotRecorded + "）"),
                Kv("全部条目", s.TotalItems + " 条（有效 " + s.ActiveItems + " / 已撤销 " + s.InactiveItems + "）"),
                Kv("条目事件", s.EventCount + " 条（补录 " + s.BackfillCount + " / 时间异常 " + s.AnomalyCount + "）"),
                Kv("复核记录", s.ReviewCount + " 条（通过 " + s.ReviewPass + " / 不通过 " + s.ReviewFail + "）"),
                Kv("软件更新 / 问题整改", s.UpdateCount + " 条 / " + s.IssueCount + " 条（未关闭 " + s.OpenIssueCount + "）"),
                Kv("附件", s.AttachmentCount + " 个（文件缺失 " + s.AttachmentMissingCount + "）")
            });
            w.Paragraph("统计口径：完成 / 未完成 / 异常 / 不适用与备注按账号独立记录，本报告执行结果为导出人本人（" + data.ExporterName +
                        "）的记录；清单与标准为任务共享内容；已撤销条目单独列出、不计入有效统计；完成率按已完成 ÷ 有效检查项计算。", w.FontSmall);

            // 十四、导出与校验
            w.Section("十四、导出与校验");
            w.Paragraph("本报告由“现场调试台账 V1.0”在本地离线生成，导出时已完成文件完整性校验，供打印与归档使用。", w.FontSmall);
            w.Paragraph("导出人：" + data.ExporterName + "（" + data.ExporterEmployeeNo + "）　导出时间：" + data.ExportTimeText + "　归档编号：" +
                        (data.ArchiveNo.Length > 0 ? data.ArchiveNo : "（未填写）") + "　总页数：" + (totalPages > 0 ? totalPages.ToString() : "—") + " 页", w.FontSmall);
            string sysTaskId = string.Empty;
            foreach (var kv in data.TaskFields)
            {
                if (kv.Key == "任务 ID（系统）") { sysTaskId = kv.Value ?? string.Empty; break; }
            }
            if (sysTaskId.Length > 0) w.Paragraph("任务 ID（系统）：" + sysTaskId, w.FontSmall);

            // ---------- 现场确认签名（最后一节，位于报告末页） ----------
            w.Section("十五、现场确认签名");
            w.Paragraph("报告版本：R" + data.ReportVersion, w.FontSmall);
            if (data.IsSigned && data.SignaturePng != null && data.SignaturePng.Length > 0)
            {
                if (!w.TryDrawImageBytes(data.SignaturePng, 210, 92, "现场手写签名（签署人：" + data.SignerName + "）"))
                {
                    w.Paragraph("签名图像无法嵌入（图像数据异常）。", w.FontSmall);
                }
                w.KeyValueTable(new List<KeyValuePair<string, string>>
                {
                    Kv("签名状态", "已签署（现场手写确认）"),
                    Kv("签署人", (data.SignerName ?? string.Empty) + "（" + (data.SignerEmployeeNo ?? string.Empty) + "）"),
                    Kv("签署时间", data.SignedTimeText ?? string.Empty),
                    Kv("签名记录 ID", data.SignatureId ?? string.Empty),
                    Kv("报告版本", "R" + data.ReportVersion)
                });
            }
            else
            {
                w.Paragraph("未签署：本报告不含现场手写签名。", w.FontBody);
            }
            w.Paragraph("说明：手写签名属于软件内部现场确认记录，不等同于 CA 认证或法定电子签名，也不替代 .fclogx 归档的数字签名验证。", w.FontSmall);
            w.Paragraph("报告结束。", w.FontSmall);

            w.Finish();
            return doc;
        }

        private static KeyValuePair<string, string> Kv(string k, string v)
        {
            return new KeyValuePair<string, string>(k, v);
        }

        private sealed class Writer
        {
            private const double PageW = 595.28;
            private const double PageH = 841.89;
            private const double ML = 36.0;
            private const double MR = 36.0;
            private const double MT = 62.0;
            private const double MB = 50.0;
            private const string Family = SystemFontResolver.FamilyName;

            private readonly PdfDocument _doc;
            private readonly ReportData _data;
            private readonly int _totalPages;
            private readonly List<XGraphics> _graphics = new List<XGraphics>();
            private PdfPage _page;
            private XGraphics _gfx;
            private double _y;
            private int _pageCount;

            private readonly XFont _fTitle;
            private readonly XFont _fSub;
            private readonly XFont _fSection;
            private readonly XFont _fSubHeading;
            private readonly XFont _fSmall;
            private readonly XFont _fHeader;
            private readonly XFont _fWatermark;
            private readonly XFont _fTableBody;
            private readonly XFont _fTableHead;

            private readonly XBrush _textBrush = new XSolidBrush(XColor.FromArgb(255, 30, 42, 54));
            private readonly XBrush _mutedBrush = new XSolidBrush(XColor.FromArgb(255, 90, 104, 117));
            private readonly XPen _linePen = new XPen(XColor.FromArgb(255, 190, 200, 212), 0.5);
            private readonly XPen _borderPen = new XPen(XColor.FromArgb(255, 160, 172, 186), 0.5);
            private readonly XBrush _headerBg = new XSolidBrush(XColor.FromArgb(255, 233, 239, 246));
            private readonly XBrush _waterBrush = new XSolidBrush(XColor.FromArgb(255, 202, 212, 223));
            private readonly XBrush _sectionBar = new XSolidBrush(XColor.FromArgb(255, 27, 94, 159));
            private readonly Dictionary<XFont, Dictionary<char, double>> _charWidths = new Dictionary<XFont, Dictionary<char, double>>();
            private readonly List<Stream> _keepStreams = new List<Stream>();

            public XFont FontBody { get { return _fTableBody; } }
            public XFont FontSmall { get { return _fSmall; } }

            public Writer(PdfDocument doc, ReportData data, int totalPages)
            {
                _doc = doc;
                _data = data;
                _totalPages = totalPages;
                _fTitle = new XFont(Family, 20, XFontStyleEx.Bold);
                _fSub = new XFont(Family, 9.5, XFontStyleEx.Regular);
                _fSection = new XFont(Family, 12.5, XFontStyleEx.Bold);
                _fSubHeading = new XFont(Family, 9.6, XFontStyleEx.Bold);
                _fSmall = new XFont(Family, 8.0, XFontStyleEx.Regular);
                _fHeader = new XFont(Family, 8.0, XFontStyleEx.Regular);
                _fWatermark = new XFont(Family, 23, XFontStyleEx.Regular);
                _fTableBody = new XFont(Family, 9.5, XFontStyleEx.Regular);
                _fTableHead = new XFont(Family, 8.0, XFontStyleEx.Bold);
            }

            private double ContentWidth { get { return PageW - ML - MR; } }
            private double Bottom { get { return PageH - MB; } }
            public int PageCount { get { return _pageCount; } }

            public void Begin()
            {
                NewPage();
            }

            public void Finish()
            {
                foreach (var g in _graphics)
                {
                    try { g.Dispose(); } catch { }
                }
                _graphics.Clear();
            }

            private void NewPage()
            {
                _page = _doc.AddPage();
                _page.Size = PageSize.A4;
                _gfx = XGraphics.FromPdfPage(_page);
                _graphics.Add(_gfx);
                _pageCount++;
                _y = MT;
                DrawDecorations();
            }

            private void DrawDecorations()
            {
                // 斜向浅色水印：姓名 工号 日期 任务编号
                var state = _gfx.Save();
                _gfx.TranslateTransform(PageW / 2, PageH / 2);
                _gfx.RotateTransform(-30);
                _gfx.DrawString(_data.WatermarkText ?? string.Empty, _fWatermark, _waterBrush, 0, 0, XStringFormats.Center);
                _gfx.Restore(state);

                // 页眉
                _gfx.DrawString("现场调试台账报告", _fHeader, _mutedBrush, new XRect(ML, 24, 200, 12), XStringFormats.TopLeft);
                _gfx.DrawString(_data.HeaderRightText ?? string.Empty, _fHeader, _mutedBrush, new XRect(PageW - MR - 260, 24, 260, 12), XStringFormats.TopRight);
                _gfx.DrawLine(_linePen, ML, 42, PageW - MR, 42);

                // 页脚
                _gfx.DrawLine(_linePen, ML, PageH - 38, PageW - MR, PageH - 38);
                _gfx.DrawString(_data.FooterLeftText ?? string.Empty, _fHeader, _mutedBrush, new XRect(ML, PageH - 32, ContentWidth - 110, 12), XStringFormats.TopLeft);
                string pageText = "第 " + _pageCount + " 页 / 共 " + (_totalPages > 0 ? _totalPages.ToString() : "…") + " 页";
                _gfx.DrawString(pageText, _fHeader, _mutedBrush, new XRect(PageW - MR - 120, PageH - 32, 120, 12), XStringFormats.TopRight);
            }

            public void Space(double h) { _y += h; }

            public void EnsureSpace(double h)
            {
                if (_y + h > Bottom) NewPage();
            }

            public void Title(string text)
            {
                EnsureSpace(30);
                _gfx.DrawString(text, _fTitle, _textBrush, new XRect(ML, _y, ContentWidth, 28), XStringFormats.TopLeft);
                _y += 28;
            }

            public void SubTitle(string text)
            {
                EnsureSpace(16);
                _gfx.DrawString(text, _fSub, _mutedBrush, new XRect(ML, _y, ContentWidth, 14), XStringFormats.TopLeft);
                _y += 16;
            }

            public void Section(string title)
            {
                EnsureSpace(30);
                _y += 6;
                _gfx.DrawRectangle(_sectionBar, ML, _y + 2, 3.5, 13);
                _gfx.DrawString(title, _fSection, _textBrush, new XRect(ML + 8, _y, ContentWidth - 8, 18), XStringFormats.TopLeft);
                _y += 19;
                _gfx.DrawLine(_linePen, ML, _y, ML + ContentWidth, _y);
                _y += 4;
            }

            public void SubHeading(string text)
            {
                EnsureSpace(20);
                _y += 2;
                _gfx.DrawString(text, _fSubHeading, _textBrush, new XRect(ML, _y, ContentWidth, 15), XStringFormats.TopLeft);
                _y += 16;
            }

            public void Paragraph(string text, XFont font = null, double indent = 0)
            {
                font = font ?? _fTableBody;
                double lineH = font.Size * 1.55;
                var lines = Wrap(text ?? string.Empty, font, ContentWidth - indent);
                foreach (var line in lines)
                {
                    EnsureSpace(lineH);
                    if (line.Length > 0)
                    {
                        _gfx.DrawString(line, font, _textBrush, new XRect(ML + indent, _y, ContentWidth - indent, lineH), XStringFormats.TopLeft);
                    }
                    _y += lineH;
                }
                _y += 1.5;
            }

            public void KeyValueTable(IList<KeyValuePair<string, string>> items)
            {
                var rows = new List<string[]>();
                foreach (var kv in items) rows.Add(new[] { kv.Key, kv.Value ?? string.Empty });
                Table(null, new[] { 92.0, ContentWidth - 92.0 }, rows, 8.2);
            }

            public void Table(string[] headers, double[] widths, IList<string[]> rows, double fontSize)
            {
                var bodyFont = new XFont(Family, fontSize, XFontStyleEx.Regular);
                var headFont = new XFont(Family, fontSize, XFontStyleEx.Bold);
                const double padX = 2.5;
                const double padY = 2.0;
                double lineH = fontSize * 1.5;

                if (headers != null)
                {
                    double hh = RowHeight(headers, widths, headFont, padX, lineH);
                    if (_y + hh > Bottom) NewPage();
                    RenderRow(headers, widths, headFont, true, hh, padX, padY, lineH);
                    _y += hh;
                }

                foreach (var row in rows)
                {
                    double h = RowHeight(row, widths, bodyFont, padX, lineH);
                    if (_y + h > Bottom)
                    {
                        NewPage();
                        if (headers != null)
                        {
                            double hh = RowHeight(headers, widths, headFont, padX, lineH);
                            RenderRow(headers, widths, headFont, true, hh, padX, padY, lineH);
                            _y += hh;
                        }
                    }
                    RenderRow(row, widths, bodyFont, false, h, padX, padY, lineH);
                    _y += h;
                }
                _y += 6;
            }

            private double RowHeight(string[] cells, double[] widths, XFont font, double padX, double lineH)
            {
                int maxLines = 1;
                for (int i = 0; i < widths.Length; i++)
                {
                    string cell = i < cells.Length ? (cells[i] ?? string.Empty) : string.Empty;
                    var lines = Wrap(cell, font, widths[i] - 2 * padX);
                    if (lines.Count > maxLines) maxLines = lines.Count;
                }
                return maxLines * lineH + 4.0;
            }

            private void RenderRow(string[] cells, double[] widths, XFont font, bool isHeader, double height, double padX, double padY, double lineH)
            {
                if (isHeader) _gfx.DrawRectangle(_headerBg, ML, _y, ContentWidth, height);
                double x = ML;
                for (int i = 0; i < widths.Length; i++)
                {
                    _gfx.DrawRectangle(_borderPen, x, _y, widths[i], height);
                    string cell = i < cells.Length ? (cells[i] ?? string.Empty) : string.Empty;
                    var lines = Wrap(cell, font, widths[i] - 2 * padX);
                    for (int l = 0; l < lines.Count; l++)
                    {
                        if (lines[l].Length == 0) continue;
                        _gfx.DrawString(lines[l], font, _textBrush,
                            new XRect(x + padX, _y + padY + l * lineH, widths[i] - 2 * padX, lineH), XStringFormats.TopLeft);
                    }
                    x += widths[i];
                }
            }

            public bool TryDrawImage(string fullPath, double maxW, double maxH, string caption)
            {
                if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath)) return false;
                try
                {
                    using (var img = XImage.FromFile(fullPath))
                    {
                        double iw = img.PixelWidth;
                        double ih = img.PixelHeight;
                        if (iw <= 0 || ih <= 0) return false;
                        double scale = Math.Min(maxW / iw, maxH / ih);
                        if (scale > 1.0) scale = 1.0;
                        double dw = iw * scale;
                        double dh = ih * scale;
                        EnsureSpace(dh + 24);
                        _gfx.DrawImage(img, ML, _y, dw, dh);
                        _gfx.DrawRectangle(_borderPen, ML, _y, dw, dh);
                        _y += dh + 2;
                        Paragraph(caption, _fSmall);
                        _y += 4;
                        return true;
                    }
                }
                catch
                {
                    return false;
                }
            }

            /// <summary>把内存中的 PNG（例如手写签名位图）画到当前页；流保持在文档保存前有效。</summary>
            public bool TryDrawImageBytes(byte[] bytes, double maxW, double maxH, string caption)
            {
                if (bytes == null || bytes.Length == 0) return false;
                try
                {
                    var ms = new MemoryStream(bytes);
                    _keepStreams.Add(ms);
                    using (var img = XImage.FromStream(ms))
                    {
                        double iw = img.PixelWidth;
                        double ih = img.PixelHeight;
                        if (iw <= 0 || ih <= 0) return false;
                        double scale = Math.Min(maxW / iw, maxH / ih);
                        if (scale > 1.0) scale = 1.0;
                        double dw = iw * scale;
                        double dh = ih * scale;
                        EnsureSpace(dh + 26);
                        _gfx.DrawImage(img, ML, _y, dw, dh);
                        _gfx.DrawRectangle(_borderPen, ML, _y, dw, dh);
                        _y += dh + 2;
                        if (!string.IsNullOrEmpty(caption)) Paragraph(caption, _fSmall);
                        _y += 4;
                        return true;
                    }
                }
                catch
                {
                    return false;
                }
            }

            private List<string> Wrap(string text, XFont font, double maxWidth)
            {
                var result = new List<string>();
                if (maxWidth < 8) maxWidth = 8;
                if (string.IsNullOrEmpty(text))
                {
                    result.Add(string.Empty);
                    return result;
                }
                string normalized = text.Replace("\r\n", "\n").Replace('\r', '\n').Replace('\t', ' ');
                foreach (var para in normalized.Split('\n'))
                {
                    if (para.Length == 0)
                    {
                        result.Add(string.Empty);
                        continue;
                    }
                    var sb = new StringBuilder();
                    double w = 0;
                    foreach (char ch in para)
                    {
                        double cw = CharWidth(font, ch);
                        if (w + cw > maxWidth && sb.Length > 0)
                        {
                            result.Add(sb.ToString());
                            sb.Length = 0;
                            w = 0;
                        }
                        sb.Append(ch);
                        w += cw;
                    }
                    if (sb.Length > 0) result.Add(sb.ToString());
                }
                if (result.Count == 0) result.Add(string.Empty);
                return result;
            }

            private double CharWidth(XFont font, char ch)
            {
                Dictionary<char, double> map;
                if (!_charWidths.TryGetValue(font, out map))
                {
                    map = new Dictionary<char, double>();
                    _charWidths[font] = map;
                }
                double w;
                if (!map.TryGetValue(ch, out w))
                {
                    try { w = _gfx.MeasureString(ch.ToString(), font).Width; }
                    catch { w = font.Size; }
                    map[ch] = w;
                }
                return w;
            }
        }
    }
}
