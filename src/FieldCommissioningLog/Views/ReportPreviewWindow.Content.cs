using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Views
{
    public partial class ReportPreviewWindow
    {
        private void BuildPreviewPages(ReportData d)
        {
            var s = d.Stats;
            AddTitleBlock(d);

            // ============ 信息分级：现场使用内容前置（一~六），审计与技术信息后置（七~十一） ============

            // 一、现场执行情况
            AddSection("一、现场执行情况");
            // 首页只保留现场最关心的任务字段（空值不显示）；其余任务字段移到末尾技术信息页
            string[] headlineKeys = { "任务编号", "任务名称", "项目", "设备 / 机台", "产品型号" };
            AddKeyValues(d.TaskFields
                .Where(kv => headlineKeys.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .ToList());
            double activeItems = s.ActiveItems;
            double ratePct = activeItems > 0 ? s.ActiveCompleted * 100.0 / activeItems : 0;
            AddParagraph("执行结果：完成 " + s.ActiveCompleted + " / " + s.ActiveItems + " 项"
                         + (activeItems > 0 ? "，完成率 " + ratePct.ToString("0.#") + "%；" : "；")
                         + "未完成 " + s.ActiveNotCompleted + " · 异常 " + s.ActiveAbnormal + " · 不适用 " + s.ActiveNotApplicable +
                         " · 未记录 " + s.ActiveNotRecorded
                         + (activeItems > 0 ? "（完成率按已完成 ÷ 有效检查项计算，不适用与未记录不计入完成项）" : string.Empty) + "。", 11.5);
            AddParagraph("其他记录：软件更新 " + s.UpdateCount + " 条 · 问题整改 " + s.IssueCount + " 条（未关闭 " + s.OpenIssueCount +
                         "）· 附件 " + s.AttachmentCount + " 个" +
                         (s.AttachmentMissingCount > 0 ? "（文件缺失 " + s.AttachmentMissingCount + "）" : string.Empty) + "。", 11.5);

            // 二、检查条目与当前状态
            AddSection("二、检查条目与当前状态（含已撤销条目）");
            AddParagraph("共列出 " + s.TotalItems + " 条：有效 " + s.ActiveItems + " 条（完成 " + s.ActiveCompleted + " / 未完成 " + s.ActiveNotCompleted +
                         " / 异常 " + s.ActiveAbnormal + " / 不适用 " + s.ActiveNotApplicable + " / 未记录 " + s.ActiveNotRecorded + "），已撤销 " + s.InactiveItems + " 条。", 11.5);
            if (d.Items.Count == 0) AddParagraph("无检查条目。");
            else AddTable(new[] { "编号", "分类", "检查项目", "状态", "复核", "来源", "有效性", "备注" }, new[] { 0.8, 0.8, 1.9, 0.7, 0.6, 0.8, 0.6, 1.5 },
                d.Items.Select(it => new[] { it.CheckCode, it.Category, it.Name, it.StatusText, it.ReviewText, it.SourceText, it.ActiveText, it.Remark }));

            // 三、问题整改
            AddSection("三、问题整改（发现 → 处理 → 附件 → 复测 → 关闭）");
            if (d.Issues.Count == 0) AddParagraph("无问题整改记录。");
            else
            {
                int idx = 1;
                foreach (var iss in d.Issues)
                {
                    AddSubHeading("【问题 " + idx + "】" + iss.Title + (iss.IsClosed ? "（已关闭）" : "（处理中）"));
                    AddParagraph("基本信息: " + iss.MetaText, 11.5);
                    if (!string.IsNullOrWhiteSpace(iss.Description)) AddParagraph("问题描述: " + iss.Description, 11.5);
                    if (!string.IsNullOrWhiteSpace(iss.ProcessText)) AddParagraph("处理过程: " + iss.ProcessText, 11.5);
                    AddParagraph("复测: " + iss.RetestText, 11.5);
                    if (!string.IsNullOrWhiteSpace(iss.CloseText)) AddParagraph(iss.CloseText, 11.5);
                    if (iss.Logs.Count > 0)
                    {
                        AddTable(new[] { "时间", "动作", "内容", "操作人", "标记" }, new[] { 1.2, 0.6, 2.6, 1.0, 0.6 },
                            iss.Logs.Select(l => new[] { l.TimeText, l.ActionText, l.Detail, l.OperatorText, l.FlagsText }));
                    }
                    idx++;
                }
            }

            // 四、软件更新履历
            AddSection("四、软件更新履历");
            if (d.Updates.Count == 0) AddParagraph("无软件更新记录。");
            else AddTable(new[] { "时间", "软件", "操作", "版本", "型号", "操作人", "结果", "备注" }, new[] { 1.1, 1.1, 0.7, 0.9, 0.8, 0.9, 0.8, 1.1 },
                d.Updates.Select(u => new[] { u.TimeText, u.SoftwareName, u.OperationText, u.VersionText, u.ModelText, u.OperatorText, u.ResultText, u.Remark }));

            // 五、复核记录
            AddSection("五、复核记录（执行完成与验收复核分离）");
            if (d.Reviews.Count == 0) AddParagraph("无复核记录。");
            else AddTable(new[] { "时间", "条目", "结果", "复核说明", "复核人", "标记" }, new[] { 1.2, 1.5, 0.6, 2.2, 1.0, 0.6 },
                d.Reviews.Select(rv => new[] { rv.TimeText, (rv.Code + " " + rv.Name).Trim(), rv.ResultText, rv.Remark, rv.ReviewerText, rv.FlagsText }));

            // 六、附件索引
            AddSection("六、附件索引");
            if (d.Attachments.Count == 0) AddParagraph("无附件记录。");
            else AddTable(new[] { "文件名", "关联对象", "大小", "添加人", "时间", "状态" }, new[] { 1.6, 1.5, 0.6, 0.7, 1.1, 0.9 },
                d.Attachments.Select(a => new[] { a.FileName, a.LinkText, a.SizeText, a.AddedByText, a.TimeText, a.StatusText }));

            // ============ 以下为审计与技术信息 ============

            // 七、条目完整变更历史（审计）
            AddSection("七、条目完整变更历史（导入、状态、修改、撤销、补做）");
            if (d.Events.Count == 0) AddParagraph("无条目事件记录。");
            else AddTable(new[] { "时间", "条目", "事件", "状态变化", "变更内容（旧值 → 新值）", "操作人", "标记" }, new[] { 1.2, 1.2, 0.7, 0.9, 1.8, 1.0, 0.6 },
                d.Events.Select(ev => new[] { ev.TimeText, (ev.Code + " " + ev.Name).Trim(), ev.EventText, ev.StatusChangeText, ev.ChangeText, ev.OperatorText, ev.FlagsText }));

            // 八、清单来源与导入批次
            AddSection("八、清单来源与导入批次");
            if (d.Batches.Count == 0) AddParagraph("无导入批次记录。");
            else AddTable(new[] { "时间", "模式", "文件名", "操作人", "摘要" }, new[] { 1.5, 0.55, 1.7, 0.8, 1.9 },
                d.Batches.Select(b => new[] { b.TimeText, b.ModeText, b.FileName, b.OperatorText, b.Summary }));

            // 九、参与人员与会话
            AddSection("九、参与人员与会话");
            if (d.Participants.Count == 0) AddParagraph("无参与人员记录。");
            else AddTable(new[] { "姓名", "工号", "部门/岗位", "操作数", "首次操作", "最近操作" }, new[] { 0.8, 0.8, 1.8, 0.6, 1.5, 1.5 },
                d.Participants.Select(p => new[] { p.Name, p.EmployeeNo, p.DeptPost, p.ActionCount.ToString(), p.FirstActionText, p.LastActionText }));
            AddSubHeading("会话记录（登录 / 锁定 / 解锁 / 登出）");
            if (d.Sessions.Count == 0) AddParagraph("无会话记录。");
            else AddTable(new[] { "姓名", "工号", "登录", "锁定", "解锁", "登出", "原因" }, new[] { 0.7, 0.7, 1.3, 1.3, 1.3, 1.3, 0.8 },
                d.Sessions.Select(x => new[] { x.UserName, x.EmployeeNo, x.LoginText, x.LockText, x.UnlockText, x.LogoutText, x.ReasonText }));

            // 十、时间异常与补录标记
            AddSection("十、时间异常与补录标记");
            AddSubHeading("时间异常标记（" + s.AnomalyCount + "）");
            foreach (var line in d.AnomalyLines) AddParagraph("· " + line, 11.5);
            AddSubHeading("补录标记（" + s.BackfillCount + "）");
            foreach (var line in d.BackfillLines) AddParagraph("· " + line, 11.5);

            // 十一、报告与归档信息（技术信息与完整统计）
            AddSection("十一、报告与归档信息（技术信息与完整统计）");
            AddKeyValues(d.ReportFields);
            // 首页未展示的补充任务字段集中在末尾，保证信息不丢失
            string[] supplementKeys = { "任务编号", "任务名称", "项目", "设备 / 机台", "产品型号", "任务 ID（系统）" };
            var supplementFields = d.TaskFields
                .Where(kv => !supplementKeys.Contains(kv.Key) && !string.IsNullOrWhiteSpace(kv.Value))
                .ToList();
            if (supplementFields.Count > 0)
            {
                AddSubHeading("任务补充信息");
                AddKeyValues(supplementFields);
            }
            AddSubHeading("条目统计摘要（与明细同一统计口径）");
            AddKeyValues(new List<KeyValuePair<string, string>>
            {
                Kv("有效条目", s.ActiveItems + " 条（完成 " + s.ActiveCompleted + " / 未完成 " + s.ActiveNotCompleted + " / 异常 " + s.ActiveAbnormal + " / 不适用 " + s.ActiveNotApplicable + " / 未记录 " + s.ActiveNotRecorded + "）"),
                Kv("全部条目", s.TotalItems + " 条（有效 " + s.ActiveItems + " / 已撤销 " + s.InactiveItems + "）"),
                Kv("条目事件", s.EventCount + " 条（补录 " + s.BackfillCount + " / 时间异常 " + s.AnomalyCount + "）"),
                Kv("复核记录", s.ReviewCount + " 条（通过 " + s.ReviewPass + " / 不通过 " + s.ReviewFail + "）"),
                Kv("软件更新 / 问题整改", s.UpdateCount + " 条 / " + s.IssueCount + " 条（未关闭 " + s.OpenIssueCount + "）"),
                Kv("附件", s.AttachmentCount + " 个（文件缺失 " + s.AttachmentMissingCount + "）")
            });

            // 十二、导出与校验说明
            AddSection("十二、导出与校验说明");
            AddParagraph("本预览由当前真实业务数据实时生成；预览与最终 PDF 均锁定同一份数据。最终 PDF 另含页码/总页数、斜向水印，并生成 .fclogx 专用归档。", 11.5);
            AddParagraph("导出人：" + d.ExporterName + "（" + d.ExporterEmployeeNo + "）　归档编号：" + (d.ArchiveNo.Length > 0 ? d.ArchiveNo : "（未填写）") + "　预览时间：" + d.ExportTimeText, 11.5);
            string sysTaskId = string.Empty;
            foreach (var kv in d.TaskFields)
            {
                if (kv.Key == "任务 ID（系统）") { sysTaskId = kv.Value ?? string.Empty; break; }
            }
            if (sysTaskId.Length > 0) AddParagraph("任务 ID（系统）：" + sysTaskId, 11);

            AddSignatureArea(d);
        }

        private static KeyValuePair<string, string> Kv(string k, string v)
        {
            return new KeyValuePair<string, string>(k, v);
        }

        private void AddSignatureArea(ReportData d)
        {
            if (_curPageRoot.Children.Count > 0 && _curHeight + 360 > PageCapacity) NewPage();
            AddSection("十三、现场确认签名");
            AddParagraph("签名性质：本签名为软件内部现场确认记录，不等同于 CA 认证或法定电子签名。签署人身份取自当前登录账号：" + _user.Name + "（" + _user.EmployeeNo + "）。", 11.5);
            AddParagraph("报告版本：R" + _preview.NextVersion + "（生成时确定）", 10.5, true);

            var pad = new InkCanvas
            {
                Background = Brushes.White,
                EditingMode = InkCanvasEditingMode.Ink,
                Width = 438,
                Height = 148
            };
            pad.DefaultDrawingAttributes.Color = Color.FromRgb(0x17, 0x2B, 0x4D);
            pad.DefaultDrawingAttributes.Width = 2.6;
            pad.DefaultDrawingAttributes.Height = 2.6;
            pad.DefaultDrawingAttributes.FitToCurve = true;
            pad.DefaultDrawingAttributes.IgnorePressure = false;
            pad.Strokes.StrokesChanged += delegate { UpdateSigState(); };
            _sigPad = pad;

            var box = new Border
            {
                Width = 440,
                Height = 150,
                Background = Brushes.White,
                BorderBrush = Res("BrushBorderStrong"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Child = pad,
                HorizontalAlignment = HorizontalAlignment.Left
            };

            var grid = new Grid { Margin = new Thickness(0, 8, 0, 4) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.Children.Add(box);

            var right = new StackPanel { Margin = new Thickness(16, 2, 0, 0) };
            var state = new TextBlock
            {
                Text = "未签名",
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = Res("BrushTextMuted")
            };
            _sigStateText = state;
            right.Children.Add(state);
            right.Children.Add(new TextBlock
            {
                Text = "· 支持鼠标；设备支持时兼容触摸与手写笔\n· 可「清除重签」反复书写，笔迹实时显示\n· 签名将嵌入最终 PDF 并纳入 .fclogx 完整性清单\n· 未签名导出会在报告与归档中明确标注“未签署”",
                FontSize = 11,
                Foreground = Res("BrushTextSecondary"),
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 6, 0, 0)
            });
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);

            _curPageRoot.Children.Add(grid);
            _curHeight += 170;
            AddParagraph("每次重新生成都会形成新的报告版本（R 递增）与新的签名记录，不覆盖旧记录。", 11);
            UpdateSigState();
        }

        /// <summary>§4 .fclogx 归档：与最终 PDF 复用同一 ReportData 快照，生成后自校验哈希完整性并登记。</summary>
        private string CreateArchiveForExport(ReportExport exp, string pdfPath, ReportData usedData, out string note)
        {
            note = null;
            if (_svc.Archives == null) return null;
            ArchiveExportResult res = _svc.Archives.Export(_taskId, exp, pdfPath, usedData, _user, _sessionId);
            if (!res.IntegrityOk)
            {
                note = "归档生成后完整性校验未通过：" + res.IntegrityText;
                return null;
            }
            // 成功条件：归档文件存在 + 自校验通过 + 归档记录已写入数据库（ArchiveService.Export 内已完成）
            if (!File.Exists(res.FilePath))
            {
                note = "归档记录已登记但归档文件不存在：" + res.FilePath;
                return null;
            }
            ResultArchive = res;
            return res.FilePath;
        }
    }
}
