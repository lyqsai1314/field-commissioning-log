using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services.Reporting;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// 完整任务 PDF 报告（P0）：
    /// 汇总任务信息、来源/导入批次、参与人员与会话、有效及已撤销条目、完整变更历史、复核记录、
    /// 软件更新、问题整改、附件索引、补录/时间异常标记、导出人/时间、归档编号、页码/总页数、
    /// 报告内容 SHA-256 与 PDF 文件 SHA-256 回执（.sha256 校验文件 + report_exports 记录）。
    /// </summary>
    public sealed class ReportService
    {
        private readonly Db _db;
        private readonly TimeService _time;
        private readonly AppPaths _paths;

        public ReportService(Db db, TimeService time, AppPaths paths)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            _db = db;
            _time = time ?? new TimeService(db);
            _paths = paths;
        }

        public ReportExport Export(string taskId, User exporter, string archiveNo, string sessionId, out string pdfFullPath)
        {
            if (exporter == null) throw new ArgumentNullException(nameof(exporter));
            string exportId = Guid.NewGuid().ToString("D");
            var credit = _db.Write((conn, tx) => _time.CaptureForWrite(conn, tx));
            string archive = (archiveNo ?? string.Empty).Trim();

            var data = BuildData(taskId, exporter, archive, credit, exportId);

            string dir = _paths.ReportsDir;
            Directory.CreateDirectory(dir);
            string stamp = credit.UtcNow.ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string baseName = SafeFileName(data.TaskNo) + "_" + stamp + "_完整报告";
            string fileName = baseName + ".pdf";
            int n = 2;
            while (File.Exists(Path.Combine(dir, fileName)))
            {
                fileName = baseName + "_" + n + ".pdf";
                n++;
            }
            data.SidecarFileName = fileName + ".sha256";
            data.ReportFields.Add(new KeyValuePair<string, string>("PDF 文件 SHA-256", "导出后写入同目录校验文件：" + data.SidecarFileName));
            data.ContentSha256 = Sha256Helper.ComputeText(JsonHelper.Serialize(data));
            data.ReportFields.Add(new KeyValuePair<string, string>("报告内容 SHA-256", data.ContentSha256));

            string full = Path.Combine(dir, fileName);
            string temp = full + ".tmp";
            if (File.Exists(temp)) File.Delete(temp);

            try
            {
                PdfReportRenderer.Render(data, temp);
                File.Move(temp, full);
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }

            string fileSha = Sha256Helper.ComputeFile(full);
            data.FileSha256 = fileSha;
            string sidecar = full + ".sha256";
            File.WriteAllText(sidecar, fileSha + "  " + fileName + "\r\n", new UTF8Encoding(false));

            var export = new ReportExport
            {
                ExportId = exportId,
                TaskId = taskId,
                ArchiveNo = archive,
                FileName = fileName,
                RelativePath = "Reports/" + fileName,
                FileSize = new FileInfo(full).Length,
                PdfSha256 = fileSha,
                ContentSha256 = data.ContentSha256,
                ExportedBy = exporter.UserId,
                ExportedAtUtc = credit.UtcText,
                ExportedAtOffsetMin = credit.OffsetMinutes,
                IsTimeAnomaly = credit.IsAnomaly
            };
            _db.Write((conn, tx) =>
            {
                ReportExportRepository.Insert(conn, tx, export);
                if (archive.Length > 0) TaskRepository.UpdateArchive(conn, tx, taskId, archive, credit.UtcText);
                AuditRepository.Add(conn, tx, exporter.UserId, sessionId, "ExportPdf", "report_export", exportId, taskId,
                    "导出完整任务 PDF：" + fileName + "（归档编号 " + archive + "，PDF SHA-256 " + fileSha + "）",
                    null, fileSha, null, credit);
            });

            pdfFullPath = full;
            return export;
        }

        public ReportData BuildData(string taskId, User exporter, string archiveNo, TimeCredit credit, string exportId)
        {
            CommissioningTask task = null;
            List<TaskItem> items = new List<TaskItem>();
            List<ItemEvent> events = new List<ItemEvent>();
            List<ItemReview> reviews = new List<ItemReview>();
            List<ImportBatch> batches = new List<ImportBatch>();
            List<SoftwareUpdate> updates = new List<SoftwareUpdate>();
            List<IssueRecord> issues = new List<IssueRecord>();
            List<IssueLog> issueLogs = new List<IssueLog>();
            List<Attachment> attachments = new List<Attachment>();
            List<User> users = new List<User>();
            List<SessionRecord> sessions = new List<SessionRecord>();

            using (var conn = _db.Open())
            {
                task = TaskRepository.GetById(conn, null, taskId);
                if (task == null) throw new InvalidOperationException("任务不存在。");
                items = ItemRepository.ListByTask(conn, null, taskId);
                events = EventRepository.ListByTask(conn, null, taskId);
                reviews = ReviewRepository.ListByTask(conn, null, taskId);
                batches = ImportBatchRepository.ListByTask(conn, null, taskId);
                updates = SoftwareUpdateRepository.ListByTask(conn, null, taskId);
                issues = IssueRepository.ListByTask(conn, null, taskId);
                issueLogs = IssueLogRepository.ListByTask(conn, null, taskId);
                attachments = AttachmentRepository.ListByTask(conn, null, taskId);
                users = UserRepository.ListAll(conn, null);
                sessions = SessionRepository.ListAll(conn, null);
            }

            var userMap = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in users) userMap[u.UserId] = u;
            var itemMap = new Dictionary<string, TaskItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items) itemMap[it.TaskItemId] = it;
            var updateMap = new Dictionary<string, SoftwareUpdate>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in updates) updateMap[u.UpdateId] = u;
            var issueMap = new Dictionary<string, IssueRecord>(StringComparer.OrdinalIgnoreCase);
            foreach (var i in issues) issueMap[i.IssueId] = i;

            Func<string, string> userName = id =>
            {
                User u;
                return id != null && userMap.TryGetValue(id, out u) ? u.Name : string.Empty;
            };
            Func<string, string> userWithNo = id =>
            {
                User u;
                return id != null && userMap.TryGetValue(id, out u) ? u.Name + "（" + u.EmployeeNo + "）" : string.Empty;
            };

            var latestReview = new Dictionary<string, ItemReview>(StringComparer.OrdinalIgnoreCase);
            foreach (var rv in reviews) latestReview[rv.TaskItemId] = rv;
            var anomalyItems = new HashSet<string>(events.Where(e => e.IsTimeAnomaly).Select(e => e.TaskItemId), StringComparer.OrdinalIgnoreCase);

            var data = new ReportData
            {
                ExportId = exportId,
                TaskNo = task.TaskNo,
                TaskName = task.TaskName,
                ExporterName = exporter.Name,
                ExporterEmployeeNo = exporter.EmployeeNo,
                ExportTimeText = TimeText.ToLocalDisplay(credit.UtcNow),
                ArchiveNo = archiveNo ?? string.Empty,
                SidecarFileName = string.Empty
            };

            data.TaskFields.Add(new KeyValuePair<string, string>("任务编号", task.TaskNo));
            data.TaskFields.Add(new KeyValuePair<string, string>("任务名称", task.TaskName));
            data.TaskFields.Add(new KeyValuePair<string, string>("设备/产线", task.Equipment));
            data.TaskFields.Add(new KeyValuePair<string, string>("原产品型号", task.OldProductModel));
            data.TaskFields.Add(new KeyValuePair<string, string>("新产品型号", task.NewProductModel));
            data.TaskFields.Add(new KeyValuePair<string, string>("任务类型", task.TaskType));
            data.TaskFields.Add(new KeyValuePair<string, string>("清单版本", task.ListVersion));
            data.TaskFields.Add(new KeyValuePair<string, string>("部门", task.Department));
            data.TaskFields.Add(new KeyValuePair<string, string>("备注", task.Remark));
            data.TaskFields.Add(new KeyValuePair<string, string>("创建人", userWithNo(task.CreatedBy)));
            data.TaskFields.Add(new KeyValuePair<string, string>("创建时间", TimeText.ToLocalDisplay(task.CreatedAtUtc)));
            data.TaskFields.Add(new KeyValuePair<string, string>("任务 ID（系统）", task.TaskId));

            data.ReportFields.Add(new KeyValuePair<string, string>("归档编号", data.ArchiveNo.Length > 0 ? data.ArchiveNo : "（未填写）"));
            data.ReportFields.Add(new KeyValuePair<string, string>("导出人", exporter.Name + "（" + exporter.EmployeeNo + "）"));
            data.ReportFields.Add(new KeyValuePair<string, string>("导出时间", data.ExportTimeText));
            data.ReportFields.Add(new KeyValuePair<string, string>("导出记录 ID", exportId));

            // ---------- 统计（顶部统计与下方明细使用同一数据源） ----------
            var stats = new ReportStatsInfo();
            stats.TotalItems = items.Count;
            stats.ActiveItems = items.Count(i => i.IsActive);
            stats.InactiveItems = stats.TotalItems - stats.ActiveItems;
            stats.ActiveCompleted = items.Count(i => i.IsActive && i.CurrentStatus == ItemStatus.Completed);
            stats.ActiveNotCompleted = items.Count(i => i.IsActive && i.CurrentStatus == ItemStatus.NotCompleted);
            stats.ActiveAbnormal = items.Count(i => i.IsActive && i.CurrentStatus == ItemStatus.Abnormal);
            stats.ActiveNotApplicable = items.Count(i => i.IsActive && i.CurrentStatus == ItemStatus.NotApplicable);
            stats.ActiveNotRecorded = items.Count(i => i.IsActive && string.IsNullOrEmpty(i.CurrentStatus));
            stats.EventCount = events.Count;
            stats.ReviewCount = reviews.Count;
            stats.ReviewPass = reviews.Count(r => r.ReviewResult == ReviewResults.Pass);
            stats.ReviewFail = reviews.Count(r => r.ReviewResult == ReviewResults.Fail);
            stats.UpdateCount = updates.Count;
            stats.IssueCount = issues.Count;
            stats.OpenIssueCount = issues.Count(i => !i.IsClosed);
            stats.AttachmentCount = attachments.Count;
            stats.BackfillCount = events.Count(e => e.IsBackfill) + reviews.Count(r => r.IsBackfill);
            stats.AnomalyCount = events.Count(e => e.IsTimeAnomaly) + reviews.Count(r => r.IsTimeAnomaly) + (credit.IsAnomaly ? 1 : 0);
            data.Stats = stats;

            // ---------- 导入批次 ----------
            foreach (var b in batches)
            {
                data.Batches.Add(new ReportBatchRow
                {
                    TimeText = TimeText.ToLocalDisplay(b.CreatedAtUtc),
                    ModeText = ImportModes.Display(b.Mode),
                    FileName = b.SourceFileName,
                    SizeText = FormatSize(b.SourceFileSize),
                    OperatorText = userWithNo(b.OperatorUserId),
                    Summary = b.Summary + (b.IsTimeAnomaly ? "  [时间异常]" : string.Empty),
                    Sha256 = b.SourceFileSha256,
                    Note = b.Note,
                    IsTimeAnomaly = b.IsTimeAnomaly
                });
                if (b.IsTimeAnomaly) data.AnomalyLines.Add("导入批次 · " + TimeText.ToLocalDisplay(b.CreatedAtUtc) + " · " + ImportModes.Display(b.Mode) + " · " + b.SourceFileName + " · " + userWithNo(b.OperatorUserId));
            }

            // ---------- 参与人员与会话 ----------
            var agg = new Dictionary<string, ParticipantAgg>(StringComparer.OrdinalIgnoreCase);
            Action<string, string, string> touch = (uid, kind, utc) =>
            {
                if (string.IsNullOrEmpty(uid)) return;
                ParticipantAgg a;
                if (!agg.TryGetValue(uid, out a)) { a = new ParticipantAgg(); agg[uid] = a; }
                a.Count++;
                a.Kinds.Add(kind);
                var t = TimeText.ParseUtc(utc);
                if (t != DateTime.MinValue)
                {
                    if (t < a.First) a.First = t;
                    if (t > a.Last) a.Last = t;
                }
            };
            touch(task.CreatedBy, "创建任务", task.CreatedAtUtc);
            foreach (var it in items) touch(it.CreatedBy, "清单条目", it.CreatedAtUtc);
            foreach (var ev in events) touch(ev.OperatorUserId, "条目操作", ev.EventAtUtc);
            foreach (var rv in reviews) touch(rv.ReviewerUserId, "复核", rv.ReviewedAtUtc);
            foreach (var b in batches) touch(b.OperatorUserId, "导入", b.CreatedAtUtc);
            foreach (var u in updates) touch(u.OperatorUserId, "软件更新", u.OperatedAtUtc);
            foreach (var i in issues) touch(i.CreatedBy, "问题登记", i.CreatedAtUtc);
            foreach (var l in issueLogs) touch(l.OperatorUserId, "问题处理", l.AtUtc);
            foreach (var a in attachments) touch(a.AddedBy, "附件", a.AddedAtUtc);

            foreach (var kv in agg.OrderBy(k => k.Value.First))
            {
                User u;
                if (!userMap.TryGetValue(kv.Key, out u)) continue;
                var a = kv.Value;
                data.Participants.Add(new ReportParticipant
                {
                    Name = u.Name,
                    EmployeeNo = u.EmployeeNo,
                    DeptPost = u.DepartmentPosition,
                    ActionCount = a.Count,
                    FirstActionText = a.First == DateTime.MaxValue ? "" : TimeText.ToLocalDisplay(a.First),
                    LastActionText = a.Last == DateTime.MinValue ? "" : TimeText.ToLocalDisplay(a.Last)
                });
            }

            foreach (var s in sessions.Where(s => agg.ContainsKey(s.UserId)).OrderBy(s => s.LoginAtUtc))
            {
                User u;
                if (!userMap.TryGetValue(s.UserId, out u)) continue;
                data.Sessions.Add(new ReportSessionRow
                {
                    UserName = u.Name,
                    EmployeeNo = u.EmployeeNo,
                    LoginText = TimeText.ToLocalDisplay(s.LoginAtUtc),
                    LockText = s.LockAtUtc != null ? TimeText.ToLocalDisplay(s.LockAtUtc) : string.Empty,
                    UnlockText = s.UnlockAtUtc != null ? TimeText.ToLocalDisplay(s.UnlockAtUtc) : string.Empty,
                    LogoutText = s.LogoutAtUtc != null ? TimeText.ToLocalDisplay(s.LogoutAtUtc) : string.Empty,
                    ReasonText = ReasonDisplay(s.EndReason)
                });
            }

            // ---------- 条目 ----------
            foreach (var it in items)
            {
                ItemReview rv;
                latestReview.TryGetValue(it.TaskItemId, out rv);
                string remark = it.LastRemark ?? string.Empty;
                if (!it.IsActive && !string.IsNullOrEmpty(it.VoidReason))
                {
                    remark = (remark.Length > 0 ? remark + "；" : string.Empty) + "撤销：" + it.VoidReason;
                }
                data.Items.Add(new ReportItemRow
                {
                    CheckCode = it.CheckCode,
                    Category = it.Category,
                    Name = it.ItemName,
                    Standard = it.CheckStandard,
                    StatusText = ItemStatus.Display(it.CurrentStatus),
                    ReviewText = rv == null ? "未复核" : ReviewResults.Display(rv.ReviewResult),
                    SourceText = ItemSources.Display(it.Source),
                    ActiveText = it.IsActive ? "有效" : "已撤销",
                    Remark = remark,
                    IsActive = it.IsActive,
                    HasTimeAnomaly = anomalyItems.Contains(it.TaskItemId)
                });
            }

            // ---------- 完整变更历史 ----------
            foreach (var ev in events)
            {
                TaskItem it;
                itemMap.TryGetValue(ev.TaskItemId, out it);
                string statusChange = string.Empty;
                if (ev.NewStatus != null)
                {
                    statusChange = (ev.OldStatus == null ? "未记录" : ItemStatus.Display(ev.OldStatus)) + " → " + ItemStatus.Display(ev.NewStatus);
                }
                string change = ev.EventType == ItemEventTypes.Edit ? DescribeEdit(ev.OldValue, ev.NewValue) : string.Empty;
                data.Events.Add(new ReportEventRow
                {
                    TimeText = TimeText.ToLocalDisplay(ev.EventAtUtc),
                    Code = it != null ? it.CheckCode : string.Empty,
                    Name = it != null ? it.ItemName : string.Empty,
                    EventText = ItemEventTypes.Display(ev.EventType),
                    StatusChangeText = statusChange,
                    ChangeText = change,
                    Remark = ev.Remark,
                    OperatorText = userWithNo(ev.OperatorUserId),
                    FlagsText = Flags(ev.IsBackfill, ev.IsTimeAnomaly),
                    IsTimeAnomaly = ev.IsTimeAnomaly,
                    IsBackfill = ev.IsBackfill
                });
                if (ev.IsTimeAnomaly)
                {
                    data.AnomalyLines.Add("条目事件 · " + TimeText.ToLocalDisplay(ev.EventAtUtc) + " · " + (it != null ? it.CheckCode + " " + it.ItemName : "") + " · " + ItemEventTypes.Display(ev.EventType) + " · " + userWithNo(ev.OperatorUserId) + (ev.Remark.Length > 0 ? " · " + ev.Remark : string.Empty));
                }
                if (ev.IsBackfill)
                {
                    data.BackfillLines.Add("补录事件 · " + TimeText.ToLocalDisplay(ev.EventAtUtc) + " · " + (it != null ? it.CheckCode + " " + it.ItemName : "") + " · " + ItemEventTypes.Display(ev.EventType) + " · " + userWithNo(ev.OperatorUserId) + (ev.Remark.Length > 0 ? " · " + ev.Remark : string.Empty));
                }
            }

            // ---------- 复核记录 ----------
            foreach (var rv in reviews)
            {
                TaskItem it;
                itemMap.TryGetValue(rv.TaskItemId, out it);
                data.Reviews.Add(new ReportReviewRow
                {
                    TimeText = TimeText.ToLocalDisplay(rv.ReviewedAtUtc),
                    Code = it != null ? it.CheckCode : string.Empty,
                    Name = it != null ? it.ItemName : string.Empty,
                    ResultText = ReviewResults.Display(rv.ReviewResult),
                    Remark = rv.ReviewRemark,
                    ReviewerText = userWithNo(rv.ReviewerUserId),
                    FlagsText = Flags(rv.IsBackfill, rv.IsTimeAnomaly)
                });
                if (rv.IsTimeAnomaly)
                {
                    data.AnomalyLines.Add("复核记录 · " + TimeText.ToLocalDisplay(rv.ReviewedAtUtc) + " · " + (it != null ? it.CheckCode + " " + it.ItemName : "") + " · " + ReviewResults.Display(rv.ReviewResult) + " · " + userWithNo(rv.ReviewerUserId));
                }
                if (rv.IsBackfill)
                {
                    data.BackfillLines.Add("补录复核 · " + TimeText.ToLocalDisplay(rv.ReviewedAtUtc) + " · " + (it != null ? it.CheckCode + " " + it.ItemName : "") + " · " + ReviewResults.Display(rv.ReviewResult) + " · " + userWithNo(rv.ReviewerUserId));
                }
            }

            // ---------- 软件更新履历 ----------
            foreach (var u in updates)
            {
                var paths = new StringBuilder();
                if (!string.IsNullOrEmpty(u.InstallPath)) paths.Append("安装: ").Append(u.InstallPath);
                if (!string.IsNullOrEmpty(u.BackupPath)) { if (paths.Length > 0) paths.Append('\n'); paths.Append("备份: ").Append(u.BackupPath); }
                var file = new StringBuilder();
                if (!string.IsNullOrEmpty(u.SourceFileName)) file.Append(u.SourceFileName);
                if (u.SourceFileSize > 0) file.Append(" (").Append(FormatSize(u.SourceFileSize)).Append(')');
                if (!string.IsNullOrEmpty(u.SourceFileSha256)) { if (file.Length > 0) file.Append('\n'); file.Append(u.SourceFileSha256); }

                data.Updates.Add(new ReportUpdateRow
                {
                    TimeText = TimeText.ToLocalDisplay(u.OperatedAtUtc),
                    SoftwareName = u.SoftwareName,
                    VersionText = (u.OldVersion ?? string.Empty) + " → " + (u.NewVersion ?? string.Empty),
                    ModelText = (string.IsNullOrEmpty(u.OldProductModel) && string.IsNullOrEmpty(u.NewProductModel)) ? "—" : (u.OldProductModel ?? string.Empty) + " → " + (u.NewProductModel ?? string.Empty),
                    PathsText = paths.ToString(),
                    OperatorText = userWithNo(u.OperatorUserId),
                    ResultText = u.Result + (u.IsTimeAnomaly ? "  [时间异常]" : string.Empty),
                    FileText = file.ToString(),
                    Remark = u.Remark,
                    IsTimeAnomaly = u.IsTimeAnomaly
                });
                if (u.IsTimeAnomaly)
                {
                    data.AnomalyLines.Add("软件更新 · " + TimeText.ToLocalDisplay(u.OperatedAtUtc) + " · " + u.SoftwareName + " " + u.OldVersion + " → " + u.NewVersion + " · " + userWithNo(u.OperatorUserId));
                }
            }

            // ---------- 问题整改 ----------
            foreach (var iss in issues)
            {
                TaskItem linked;
                string linkedText = iss.TaskItemId != null && itemMap.TryGetValue(iss.TaskItemId, out linked) ? "关联检查项: " + linked.CheckCode + " " + linked.ItemName : "关联检查项: 无";
                var row = new ReportIssueRow
                {
                    Title = iss.Title,
                    MetaText = "发现人: " + iss.FoundBy + " · 发现时间: " + TimeText.ToLocalDisplay(iss.FoundAtUtc) + " · 责任人: " + (string.IsNullOrEmpty(iss.Owner) ? "未指定" : iss.Owner) + " · 状态: " + (iss.IsClosed ? "已关闭" : "处理中") + " · " + linkedText,
                    Description = iss.Description,
                    ProcessText = iss.Process,
                    RetestText = iss.RetestAtUtc != null ? "复测人: " + iss.RetestBy + " · 复测时间: " + TimeText.ToLocalDisplay(iss.RetestAtUtc) + " · 复测结果: " + iss.RetestResult : "未复测",
                    CloseText = iss.IsClosed ? "关闭时间: " + TimeText.ToLocalDisplay(iss.ClosedAtUtc) : string.Empty,
                    IsClosed = iss.IsClosed
                };
                foreach (var l in issueLogs.Where(l => l.IssueId == iss.IssueId))
                {
                    row.Logs.Add(new ReportIssueLogRow
                    {
                        TimeText = TimeText.ToLocalDisplay(l.AtUtc),
                        ActionText = IssueActions.Display(l.Action),
                        Detail = l.Detail,
                        OperatorText = userWithNo(l.OperatorUserId),
                        FlagsText = l.IsTimeAnomaly ? "时间异常" : string.Empty
                    });
                    if (l.IsTimeAnomaly)
                    {
                        data.AnomalyLines.Add("问题处理 · " + TimeText.ToLocalDisplay(l.AtUtc) + " · " + iss.Title + " · " + IssueActions.Display(l.Action) + " · " + userWithNo(l.OperatorUserId));
                    }
                }
                if (iss.IsTimeAnomaly)
                {
                    data.AnomalyLines.Add("问题登记 · " + TimeText.ToLocalDisplay(iss.CreatedAtUtc) + " · " + iss.Title + " · " + userWithNo(iss.CreatedBy));
                }
                data.Issues.Add(row);
            }

            // ---------- 附件索引 ----------
            int missing = 0;
            foreach (var a in attachments)
            {
                string full = Path.Combine(_paths.DataDir, (a.RelativePath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar));
                bool exists = File.Exists(full);
                if (!exists) missing++;
                string link = "任务";
                TaskItem li;
                if (a.TaskItemId != null && itemMap.TryGetValue(a.TaskItemId, out li)) link = "检查项 " + li.CheckCode;
                else
                {
                    SoftwareUpdate lu;
                    IssueRecord li2;
                    if (a.UpdateId != null && updateMap.TryGetValue(a.UpdateId, out lu)) link = "软件更新：" + lu.SoftwareName;
                    else if (a.IssueId != null && issueMap.TryGetValue(a.IssueId, out li2)) link = "问题整改：" + li2.Title;
                }
                data.Attachments.Add(new ReportAttachmentRow
                {
                    FileName = a.FileName,
                    LinkText = link,
                    SizeText = FormatSize(a.FileSize),
                    AddedByText = userName(a.AddedBy),
                    TimeText = TimeText.ToLocalDisplay(a.AddedAtUtc),
                    Sha256 = a.Sha256,
                    PathText = a.RelativePath + " · " + (exists ? "文件存在" : "文件缺失"),
                    StatusText = exists ? "存在" : "缺失",
                    FullPath = full,
                    SizeBytes = a.FileSize,
                    Exists = exists,
                    IsImage = a.FileExt == ".jpg" || a.FileExt == ".jpeg" || a.FileExt == ".png"
                });
            }
            stats.AttachmentMissingCount = missing;

            if (credit.IsAnomaly)
            {
                data.AnomalyLines.Add("本次导出 · " + data.ExportTimeText + " · 导出时检测到系统时间早于库内最近事件时间，导出操作已标记“时间异常”。");
            }
            if (data.AnomalyLines.Count == 0) data.AnomalyLines.Add("未检测到时间异常事件。");
            if (data.BackfillLines.Count == 0) data.BackfillLines.Add("无补录记录。");

            string localDate = credit.UtcNow.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            data.WatermarkText = (exporter.Name ?? "") + "  " + (exporter.EmployeeNo ?? "") + "  " + localDate + "  " + (task.TaskNo ?? "");
            data.HeaderRightText = "任务编号：" + task.TaskNo;
            data.FooterLeftText = "导出人：" + exporter.Name + "（" + exporter.EmployeeNo + "）　导出时间：" + data.ExportTimeText;
            return data;
        }

        private static string DescribeEdit(string oldJson, string newJson)
        {
            try
            {
                var oldMap = JsonHelper.DeserializeDict(oldJson);
                var newMap = JsonHelper.DeserializeDict(newJson);
                var parts = new List<string>();
                foreach (var k in newMap.Keys)
                {
                    string o = oldMap.ContainsKey(k) && oldMap[k] != null ? Convert.ToString(oldMap[k]) : string.Empty;
                    string n = newMap[k] != null ? Convert.ToString(newMap[k]) : string.Empty;
                    parts.Add(k + ": " + o + " → " + n);
                }
                return string.Join("；", parts);
            }
            catch
            {
                return string.Empty;
            }
        }

        private static string Flags(bool backfill, bool anomaly)
        {
            var parts = new List<string>();
            if (backfill) parts.Add("补录");
            if (anomaly) parts.Add("时间异常");
            return string.Join("、", parts);
        }

        private static string ReasonDisplay(string reason)
        {
            switch (reason)
            {
                case "logout": return "退出登录";
                case "switch_user": return "切换用户";
                case "timeout": return "会话超时";
                case "app_close": return "关闭程序";
                default: return reason ?? string.Empty;
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            if (bytes < 1024 * 1024) return (bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " KB";
            return (bytes / 1024.0 / 1024.0).ToString("0.00", CultureInfo.InvariantCulture) + " MB";
        }

        private static string SafeFileName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "task";
            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder();
            foreach (char ch in name.Trim())
            {
                sb.Append(Array.IndexOf(invalid, ch) >= 0 || ch == ' ' ? '_' : ch);
            }
            string s = sb.ToString();
            if (s.Length > 60) s = s.Substring(0, 60);
            return s.Length == 0 ? "task" : s;
        }

        private sealed class ParticipantAgg
        {
            public int Count;
            public DateTime First = DateTime.MaxValue;
            public DateTime Last = DateTime.MinValue;
            public HashSet<string> Kinds = new HashSet<string>();
        }
    }
}
