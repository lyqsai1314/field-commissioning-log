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

        /// <summary>测试钩子：临时 PDF 渲染完成之后调用（可抛异常模拟渲染/中断失败）。</summary>
        public Action<string> FaultAfterRender { get; set; }
        /// <summary>测试钩子：待完成记录写入之前调用。</summary>
        public Action<string> FaultBeforePendingInsert { get; set; }
        /// <summary>测试钩子：正式文件移动完成之后、标记完成事务之前调用（可抛异常模拟提交失败或进程中断）。</summary>
        public Action<string> FaultAfterMove { get; set; }

        /// <summary>
        /// 导出完整任务 PDF。采用可恢复状态机：
        /// 临时 PDF → 数据库 pending 记录 → 原子移动到正式路径 → 同目录 .sha256 校验文件 → 数据库标记 done（同事务写归档编号与审计）。
        /// 任一步失败会清理临时文件/待完成记录；无法清理时保留 pending 记录，由 <see cref="RecoverPending"/> 在启动时恢复或清理。
        /// </summary>
        public ReportExport Export(string taskId, User exporter, string archiveNo, string sessionId, out string pdfFullPath)
        {
            ReportData data;
            return ExportCore(taskId, exporter, archiveNo, sessionId, null, null, out pdfFullPath, out data);
        }

        /// <summary>同 <see cref="Export"/>，同时返回本次生成所使用的报告数据快照（供 .fclogx 归档复用同一快照）。</summary>
        public ReportExport Export(string taskId, User exporter, string archiveNo, string sessionId, out string pdfFullPath, out ReportData reportData)
        {
            return ExportCore(taskId, exporter, archiveNo, sessionId, null, null, out pdfFullPath, out reportData);
        }

        /// <summary>
        /// 带现场手写签名导出：签名必须绑定预览时的数据快照摘要；若预览后业务数据变化则拒绝导出（抛出 <see cref="PreviewChangedException"/>）。
        /// 签署人与签署时间取自当前登录用户（exporter）与写入时钟；每次成功导出生成新的报告版本与签名记录，不覆盖旧记录。
        /// </summary>
        public ReportExport ExportSigned(string taskId, User exporter, string archiveNo, string sessionId, byte[] signaturePng, string previewSnapshotSha256, out string pdfFullPath)
        {
            ReportData data;
            return ExportSigned(taskId, exporter, archiveNo, sessionId, signaturePng, previewSnapshotSha256, out pdfFullPath, out data);
        }

        public ReportExport ExportSigned(string taskId, User exporter, string archiveNo, string sessionId, byte[] signaturePng, string previewSnapshotSha256, out string pdfFullPath, out ReportData reportData)
        {
            if (signaturePng == null || signaturePng.Length == 0)
                throw new InvalidOperationException("签名为空：请先在报告预览末页手写签名，或选择“无签名导出”。");
            if (string.IsNullOrEmpty(previewSnapshotSha256))
                throw new InvalidOperationException("缺少预览数据摘要：请从报告预览页进入签署导出。");
            return ExportCore(taskId, exporter, archiveNo, sessionId, signaturePng, previewSnapshotSha256, out pdfFullPath, out reportData);
        }

        private ReportExport ExportCore(string taskId, User exporter, string archiveNo, string sessionId, byte[] signaturePng, string previewSnapshotSha256, out string pdfFullPath, out ReportData reportData)
        {
            if (exporter == null) throw new ArgumentNullException(nameof(exporter));
            string exportId = Guid.NewGuid().ToString("D");
            var credit = _db.Write((conn, tx) => _time.CaptureForWrite(conn, tx));
            string archive = (archiveNo ?? string.Empty).Trim();

            var data = BuildData(taskId, exporter, archive, credit, exportId);

            // ---------- 预览摘要绑定 / 报告版本 / 签名信息（必须在计算报告内容 SHA-256 之前写入 data） ----------
            string snapshot = ComputeSnapshotSha256(data);
            data.SnapshotSha256 = snapshot;
            int reportVersion = _db.Read(conn => ReportExportRepository.NextVersion(conn, null, taskId));
            data.ReportVersion = reportVersion;
            string signatureId = null;
            if (signaturePng != null)
            {
                if (!string.Equals(snapshot, previewSnapshotSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PreviewChangedException("预览后业务数据已发生变化，不能签署与当前内容不一致的报告。请刷新预览并重新签名。");
                }
                signatureId = Guid.NewGuid().ToString("D");
                data.IsSigned = true;
                data.SignatureId = signatureId;
                data.SignerName = exporter.Name;
                data.SignerEmployeeNo = exporter.EmployeeNo;
                data.SignedTimeText = TimeText.ToLocalDisplay(credit.UtcText);
                data.SignaturePng = signaturePng;
            }
            data.ReportFields.Add(new KeyValuePair<string, string>("报告版本", "R" + reportVersion));
            data.ReportFields.Add(new KeyValuePair<string, string>("签名状态", signaturePng != null ? "已签署（现场手写确认，非 CA / 法定电子签名）" : "未签署"));

            string dir = _paths.ReportsDir;
            Directory.CreateDirectory(dir);
            string stamp = credit.UtcNow.ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string baseName = SafeFileName(data.TaskNo) + "_" + stamp + "_完整报告";
            string fileName = baseName + ".pdf";
            int n = 2;
            while (File.Exists(Path.Combine(dir, fileName)) || File.Exists(Path.Combine(dir, fileName + ".tmp"))
                || _db.Read(conn => ReportExportRepository.FileNameExists(conn, null, fileName)))
            {
                fileName = baseName + "_" + n + ".pdf";
                n++;
            }
            data.SidecarFileName = fileName + ".sha256";
            data.ContentSha256 = Sha256Helper.ComputeText(JsonHelper.Serialize(data));

            string full = Path.Combine(dir, fileName);
            string temp = full + ".tmp";
            string sidecar = full + ".sha256";
            if (File.Exists(temp)) File.Delete(temp);

            // ① 临时 PDF：失败只清理临时文件，不产生任何数据库记录
            try
            {
                PdfReportRenderer.Render(data, temp);
                if (FaultAfterRender != null) FaultAfterRender(temp);
            }
            catch
            {
                TryDeleteFile(temp);
                throw;
            }

            // ② 计算回执，写入“待完成”记录（pending 不进入界面列表）
            string fileSha;
            long size;
            try
            {
                fileSha = Sha256Helper.ComputeFile(temp);
                size = new FileInfo(temp).Length;
            }
            catch
            {
                TryDeleteFile(temp);
                throw;
            }
            data.FileSha256 = fileSha;

            var export = new ReportExport
            {
                ExportId = exportId,
                TaskId = taskId,
                ArchiveNo = archive,
                FileName = fileName,
                RelativePath = "Reports/" + fileName,
                FileSize = size,
                PdfSha256 = fileSha,
                ContentSha256 = data.ContentSha256,
                ExportedBy = exporter.UserId,
                ExportedAtUtc = credit.UtcText,
                ExportedAtOffsetMin = credit.OffsetMinutes,
                IsTimeAnomaly = credit.IsAnomaly,
                Status = ReportExportRepository.StatusPending,
                SignatureId = signatureId,
                ReportVersion = reportVersion
            };
            try
            {
                if (FaultBeforePendingInsert != null) FaultBeforePendingInsert(temp);
                _db.Write((conn, tx) =>
                {
                    ReportExportRepository.Insert(conn, tx, export);
                    if (signaturePng != null)
                    {
                        // 签名记录与待完成导出记录同一事务写入；导出最终完成前不进入正式列表（随 pending 一起被清理）
                        ReportSignatureRepository.Insert(conn, tx, new ReportSignature
                        {
                            SignatureId = signatureId,
                            TaskId = taskId,
                            ReportExportId = exportId,
                            UserId = exporter.UserId,
                            SignerName = exporter.Name,
                            SignerEmployeeNo = exporter.EmployeeNo,
                            SnapshotSha256 = snapshot,
                            SignedAtUtc = credit.UtcText,
                            SignedAtOffsetMin = credit.OffsetMinutes,
                            ReportVersion = reportVersion,
                            Png = signaturePng,
                            Note = string.Empty,
                            IsTimeAnomaly = credit.IsAnomaly
                        });
                    }
                });
            }
            catch
            {
                TryDeleteFile(temp);
                throw;
            }

            // ③ 原子移动到正式路径（同目录改名）
            try
            {
                File.Move(temp, full);
            }
            catch (Exception ex)
            {
                TryDeleteFile(temp);
                TryDeletePendingRow(exportId);
                throw new IOException("PDF 报告发布失败：无法将临时文件移动到正式路径 " + full + "。" + ex.Message, ex);
            }

            // ④ 写入同目录 SHA-256 校验文件，并在同一事务中标记完成、写归档编号与审计
            try
            {
                if (FaultAfterMove != null) FaultAfterMove(full);
                File.WriteAllText(sidecar, fileSha + "  " + fileName + "\r\n", new UTF8Encoding(false));
                _db.Write((conn, tx) =>
                {
                    ReportExportRepository.SetStatus(conn, tx, exportId, ReportExportRepository.StatusDone, string.Empty);
                    if (archive.Length > 0) TaskRepository.UpdateArchive(conn, tx, taskId, archive, credit.UtcText);
                    AuditRepository.Add(conn, tx, exporter.UserId, sessionId, "ExportPdf", "report_export", exportId, taskId,
                        "导出完整任务 PDF（报告版本 R" + reportVersion + "，" + (signaturePng != null ? "已签署，签名记录 " + signatureId : "未签署") +
                        "）：" + fileName + "（归档编号 " + archive + "，PDF SHA-256 " + fileSha + "）",
                        null, fileSha, null, credit);
                });
            }
            catch (Exception ex)
            {
                // 补偿：删除正式文件与校验文件并清理待完成记录。清理不彻底时保留 pending 记录，启动时由 RecoverPending 处理。
                bool cleaned = TryDeleteFile(full) && TryDeleteFile(sidecar) && TryDeletePendingRow(exportId);
                if (!cleaned)
                {
                    throw new InvalidOperationException(
                        "PDF 报告发布失败且自动清理未完全成功：已保留待完成记录（" + fileName + "），下次启动时将自动恢复或清理。原因：" + ex.Message, ex);
                }
                throw;
            }

            export.Status = ReportExportRepository.StatusDone;
            pdfFullPath = full;
            reportData = data;
            return export;
        }

        /// <summary>
        /// 报告预览（不写任何业务记录、不推进时间高水位）：基于当前真实数据构建报告数据与快照摘要。
        /// 摘要只覆盖业务数据与归档编号，不含导出动作字段（导出记录 ID、导出时间等），因此预览与最终导出一致。
        /// </summary>
        public ReportPreview BuildPreview(string taskId, User exporter, string archiveNo)
        {
            if (exporter == null) throw new ArgumentNullException(nameof(exporter));
            var credit = _time.CapturePreview();
            string archive = (archiveNo ?? string.Empty).Trim();
            var data = BuildData(taskId, exporter, archive, credit, "preview");
            int version = _db.Read(conn => ReportExportRepository.NextVersion(conn, null, taskId));
            data.ReportVersion = version;
            data.ReportFields.Add(new KeyValuePair<string, string>("报告版本", "R" + version + "（生成时确定）"));
            data.ReportFields.Add(new KeyValuePair<string, string>("签名状态", "未签署（预览）"));
            data.SnapshotSha256 = ComputeSnapshotSha256(data);
            return new ReportPreview
            {
                Data = data,
                SnapshotSha256 = data.SnapshotSha256,
                NextVersion = version,
                IsTimeAnomaly = credit.IsAnomaly,
                TaskId = taskId,
                ArchiveNo = archive
            };
        }

        /// <summary>业务数据 + 归档编号的确定性快照摘要（与导出动作无关）。</summary>
        public static string ComputeSnapshotSha256(ReportData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            var snapshot = new
            {
                data.TaskNo,
                data.TaskName,
                data.ArchiveNo,
                data.TaskFields,
                data.Stats,
                data.Batches,
                data.Participants,
                data.Sessions,
                data.Items,
                data.Events,
                data.Reviews,
                data.Updates,
                data.Issues,
                data.Attachments,
                data.AnomalyLines,
                data.BackfillLines
            };
            return Sha256Helper.ComputeText(JsonHelper.Serialize(snapshot));
        }

        private static bool TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool TryDeletePendingRow(string exportId)
        {
            try
            {
                _db.Write((conn, tx) =>
                {
                    var row = ReportExportRepository.GetById(conn, tx, exportId);
                    if (row != null && row.Status == ReportExportRepository.StatusPending)
                    {
                        ReportSignatureRepository.DeleteByExport(conn, tx, exportId);
                        ReportExportRepository.DeleteById(conn, tx, exportId);
                    }
                });
                return true;
            }
            catch
            {
                return false;
            }
        }

        public sealed class ReportRecoveryResult
        {
            public int Finalized { get; set; }
            public int Dropped { get; set; }
            public int OrphansQuarantined { get; set; }
            public int MissingMarkedFailed { get; set; }
            public List<string> Messages { get; } = new List<string>();
        }

        /// <summary>
        /// 启动恢复：处理上次中断遗留的 pending 导出、残留 .tmp 与孤儿 PDF。
        /// - pending 且正式文件存在、大小与 SHA-256 一致 → 标记 done；
        /// - pending 且文件缺失/内容不一致 → 移入 Reports/_quarantine 并删除 pending 记录；
        /// - done 但文件缺失 → 标记 failed（保留可追踪记录，不再出现在正式列表）；
        /// - 正式目录中无对应 done/pending 记录的孤儿 PDF → 移入 Reports/_quarantine。
        /// </summary>
        public ReportRecoveryResult RecoverPending()
        {
            var result = new ReportRecoveryResult();
            string dir = _paths.ReportsDir;
            if (!Directory.Exists(dir)) return result;

            string quarantine = Path.Combine(dir, "_quarantine");

            foreach (var tmp in Directory.GetFiles(dir, "*.tmp"))
            {
                if (TryDeleteFile(tmp)) result.Messages.Add("已清理残留临时文件：" + Path.GetFileName(tmp));
            }

            var pending = _db.Read(c => ReportExportRepository.ListByStatus(c, null, ReportExportRepository.StatusPending));
            foreach (var e in pending)
            {
                string full = Path.Combine(_paths.DataDir, e.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(full))
                {
                    string sha = null;
                    long size = 0;
                    try
                    {
                        sha = Sha256Helper.ComputeFile(full);
                        size = new FileInfo(full).Length;
                    }
                    catch
                    {
                    }
                    if (sha != null && string.Equals(sha, e.PdfSha256, StringComparison.OrdinalIgnoreCase) && size == e.FileSize)
                    {
                        // 进程可能在 PDF 移动后、sidecar 写入前中断；恢复完成前补齐/修复校验回执。
                        // 先写回执再将 pending 标记 done，避免正式列表出现缺少 .sha256 的报告。
                        string sidecar = full + ".sha256";
                        string receipt = e.PdfSha256 + "  " + e.FileName + "\\r\\n";
                        if (!File.Exists(sidecar) || !string.Equals(File.ReadAllText(sidecar), receipt, StringComparison.Ordinal))
                            File.WriteAllText(sidecar, receipt, new UTF8Encoding(false));
                        _db.Write((c, t) => ReportExportRepository.SetStatus(c, t, e.ExportId, ReportExportRepository.StatusDone, string.Empty));
                        result.Finalized++;
                        result.Messages.Add("已确认完整并补齐校验回执、补记完成：" + e.FileName);
                        continue;
                    }
                    try
                    {
                        Directory.CreateDirectory(quarantine);
                        string dest = Path.Combine(quarantine, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + "_" + e.FileName);
                        File.Move(full, dest);
                        result.Messages.Add("待完成记录的文件校验不一致，已隔离：" + dest);
                    }
                    catch
                    {
                    }
                }
                _db.Write((c, t) =>
                {
                    ReportSignatureRepository.DeleteByExport(c, t, e.ExportId);
                    ReportExportRepository.DeleteById(c, t, e.ExportId);
                });
                result.Dropped++;
                result.Messages.Add("已清理失效的待完成记录：" + e.FileName);
            }

            var all = _db.Read(c => ReportExportRepository.ListAll(c, null));
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in all)
            {
                string full = Path.Combine(_paths.DataDir, e.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (e.Status == ReportExportRepository.StatusDone)
                {
                    known.Add(e.RelativePath);
                    if (!File.Exists(full))
                    {
                        _db.Write((c, t) => ReportExportRepository.SetStatus(c, t, e.ExportId, ReportExportRepository.StatusFailed, "启动校验：报告文件缺失"));
                        result.MissingMarkedFailed++;
                        result.Messages.Add("报告文件缺失，已标记失败：" + e.FileName);
                    }
                }
                else if (e.Status == ReportExportRepository.StatusPending)
                {
                    known.Add(e.RelativePath);
                }
            }

            foreach (var pdf in Directory.GetFiles(dir, "*.pdf"))
            {
                string rel = "Reports/" + Path.GetFileName(pdf);
                if (known.Contains(rel)) continue;
                try
                {
                    Directory.CreateDirectory(quarantine);
                    string dest = Path.Combine(quarantine, DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture) + "_" + Path.GetFileName(pdf));
                    File.Move(pdf, dest);
                    result.OrphansQuarantined++;
                    result.Messages.Add("发现无记录的孤儿 PDF，已隔离：" + dest);
                }
                catch
                {
                }
            }
            return result;
        }

        public ReportData BuildData(string taskId, User exporter, string archiveNo, TimeCredit credit, string exportId)
        {
            CommissioningTask task = null;
            List<TaskItem> items = new List<TaskItem>();
            List<ItemEvent> events = new List<ItemEvent>();
            List<ItemReview> reviews = new List<ItemReview>();
            List<ImportBatch> batches = new List<ImportBatch>();
            List<SoftwareUpdate> updates = new List<SoftwareUpdate>();
            List<SoftwareUpdateHistory> updateHistory = new List<SoftwareUpdateHistory>();
            List<IssueRecord> issues = new List<IssueRecord>();
            List<IssueLog> issueLogs = new List<IssueLog>();
            List<Attachment> attachments = new List<Attachment>();
            List<User> users = new List<User>();
            List<SessionRecord> sessions = new List<SessionRecord>();
            List<ItemChangeRecord> itemChanges = new List<ItemChangeRecord>();

            using (var conn = _db.Open())
            {
                task = TaskRepository.GetById(conn, null, taskId);
                if (task == null) throw new InvalidOperationException("任务不存在。");
                items = ItemRepository.ListByTask(conn, null, taskId);
                events = EventRepository.ListByTask(conn, null, taskId);
                reviews = ReviewRepository.ListByTask(conn, null, taskId);
                batches = ImportBatchRepository.ListByTask(conn, null, taskId);
                updates = SoftwareUpdateRepository.ListByTask(conn, null, taskId);
                updateHistory = SoftwareUpdateHistoryRepository.ListByTask(conn, null, taskId);
                issues = IssueRepository.ListByTask(conn, null, taskId);
                issueLogs = IssueLogRepository.ListByTask(conn, null, taskId);
                attachments = AttachmentRepository.ListByTask(conn, null, taskId);
                users = UserRepository.ListAll(conn, null);
                sessions = SessionRepository.ListAll(conn, null);
                itemChanges = ItemChangeRepository.ListByTask(conn, null, taskId);
            }

            // 内容两层模型：报告呈现导出人的有效视图（导入来源只读 + 导出人本人修订的字段覆盖）；
            // 个人变更记录（含他人的修订/补充）仍完整保留在变更明细中，不丢失任何账号的记录。
            var effectiveItems = ItemContentResolver.ResolveAll(items, itemChanges, exporter != null ? exporter.UserId : null);
            items = items.Select(it => effectiveItems[it.TaskItemId]).ToList();

            var userMap = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in users) userMap[u.UserId] = u;
            var itemMap = new Dictionary<string, TaskItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items) itemMap[it.TaskItemId] = it;
            // 完成状态与备注按账号隔离：报告只呈现导出人本人的执行记录，清单/标准为共享内容
            var myStatuses = UserStatusResolver.Latest(events, exporter != null ? exporter.UserId : null, items);
            Func<TaskItem, UserItemStatus> myStatusOf = it =>
            {
                UserItemStatus st;
                return myStatuses.TryGetValue(it.TaskItemId, out st) ? st : null;
            };
            Func<TaskItem, string> myStatus = it =>
            {
                var st = myStatusOf(it);
                return st != null ? st.Status : null;
            };
            var changesByItem = new Dictionary<string, List<ItemChangeRecord>>(StringComparer.OrdinalIgnoreCase);
            foreach (var ch in itemChanges)
            {
                List<ItemChangeRecord> list;
                if (!changesByItem.TryGetValue(ch.TaskItemId, out list)) { list = new List<ItemChangeRecord>(); changesByItem[ch.TaskItemId] = list; }
                list.Add(ch);
            }
            var updateMap = new Dictionary<string, SoftwareUpdate>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in updates) updateMap[u.UpdateId] = u;
            var updateHistoryMap = new Dictionary<string, List<SoftwareUpdateHistory>>(StringComparer.OrdinalIgnoreCase);
            foreach (var h in updateHistory)
            {
                List<SoftwareUpdateHistory> list;
                if (!updateHistoryMap.TryGetValue(h.UpdateId, out list)) { list = new List<SoftwareUpdateHistory>(); updateHistoryMap[h.UpdateId] = list; }
                list.Add(h);
            }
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
            data.TaskFields.Add(new KeyValuePair<string, string>("项目", task.ProjectName));
            data.TaskFields.Add(new KeyValuePair<string, string>("设备 / 机台", task.Equipment));
            data.TaskFields.Add(new KeyValuePair<string, string>("产品型号", task.ProductModelText));
            data.TaskFields.Add(new KeyValuePair<string, string>("任务类型", task.TaskType));
            data.TaskFields.Add(new KeyValuePair<string, string>("清单版本", task.ListVersion));
            data.TaskFields.Add(new KeyValuePair<string, string>("部门", task.Department));
            data.TaskFields.Add(new KeyValuePair<string, string>("备注", task.Remark));
            data.TaskFields.Add(new KeyValuePair<string, string>("创建人", userWithNo(task.CreatedBy)));
            data.TaskFields.Add(new KeyValuePair<string, string>("创建时间", TimeText.ToLocalDisplay(task.CreatedAtUtc)));
            data.TaskFields.Add(new KeyValuePair<string, string>("任务 ID（系统）", task.TaskId));

            data.ReportFields.Add(new KeyValuePair<string, string>("归档编号", data.ArchiveNo.Length > 0 ? data.ArchiveNo : "（未填写）"));
            data.ReportFields.Add(new KeyValuePair<string, string>("导出人", exporter.Name + "（" + exporter.EmployeeNo + "）"));
            data.ReportFields.Add(new KeyValuePair<string, string>("执行记录范围", "导出人本人（" + exporter.Name + "）的检查状态与备注；清单与标准为任务共享内容"));
            data.ReportFields.Add(new KeyValuePair<string, string>("导出时间", data.ExportTimeText));
            data.ReportFields.Add(new KeyValuePair<string, string>("导出记录 ID", exportId));

            // ---------- 统计（顶部统计与下方明细使用同一数据源） ----------
            var stats = new ReportStatsInfo();
            stats.TotalItems = items.Count;
            stats.ActiveItems = items.Count(i => i.IsActive);
            stats.InactiveItems = stats.TotalItems - stats.ActiveItems;
            stats.ActiveCompleted = items.Count(i => i.IsActive && myStatus(i) == ItemStatus.Completed);
            stats.ActiveNotCompleted = items.Count(i => i.IsActive && myStatus(i) == ItemStatus.NotCompleted);
            stats.ActiveAbnormal = items.Count(i => i.IsActive && myStatus(i) == ItemStatus.Abnormal);
            stats.ActiveNotApplicable = items.Count(i => i.IsActive && myStatus(i) == ItemStatus.NotApplicable);
            stats.ActiveNotRecorded = items.Count(i => i.IsActive && string.IsNullOrEmpty(myStatus(i)));
            stats.EventCount = events.Count;
            stats.ReviewCount = reviews.Count;
            stats.ReviewPass = reviews.Count(r => r.ReviewResult == ReviewResults.Pass);
            stats.ReviewFail = reviews.Count(r => r.ReviewResult == ReviewResults.Fail);
            stats.UpdateCount = updates.Count;
            stats.IssueCount = issues.Count;
            stats.OpenIssueCount = issues.Count(i => !i.IsClosed);
            stats.AttachmentCount = attachments.Count;
            stats.BackfillCount = events.Count(e => e.IsBackfill) + reviews.Count(r => r.IsBackfill);
            // AnomalyCount 在全部异常明细收集完成后统一赋值（见 BuildData 末尾），保证顶部统计严格等于明细行数。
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
                List<ItemChangeRecord> ch;
                changesByItem.TryGetValue(it.TaskItemId, out ch);
                ItemOrigin origin = ItemOrigin.Parse(it.OriginJson);
                var mine = myStatusOf(it);
                string remark = mine != null ? (mine.Remark ?? string.Empty) : string.Empty;
                if (!it.IsActive && !string.IsNullOrEmpty(it.VoidReason))
                {
                    remark = (remark.Length > 0 ? remark + "；" : string.Empty) + "撤销：" + it.VoidReason;
                }
                data.Items.Add(new ReportItemRow
                {
                    TaskItemId = it.TaskItemId,
                    CheckCode = it.CheckCode,
                    Category = it.Category,
                    Name = it.ItemName,
                    Standard = it.CheckStandard,
                    DefaultCheckText = it.DefaultCheck.HasValue ? (it.DefaultCheck.Value ? "是" : "否") : "未指定",
                    DefaultRequiredText = it.DefaultRequired.HasValue ? (it.DefaultRequired.Value ? "是" : "否") : "未指定",
                    StatusText = ItemStatus.Display(myStatus(it)),
                    ReviewText = rv == null ? "未复核" : ReviewResults.Display(rv.ReviewResult),
                    SourceText = ItemSources.Display(it.Source),
                    ActiveText = it.IsActive ? "有效" : "已撤销",
                    Remark = remark,
                    OriginText = ItemContentFormatter.FormatOrigin(origin, userMap),
                    ChangesText = ch != null && ch.Count > 0 ? ItemContentFormatter.FormatChanges(ch, userMap) : string.Empty,
                    ChangeCount = ch != null ? ch.Count : 0,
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

                List<SoftwareUpdateHistory> uh;
                updateHistoryMap.TryGetValue(u.UpdateId, out uh);
                string updateRemark = u.Remark ?? string.Empty;
                if (uh != null && uh.Count > 0)
                {
                    updateRemark += (updateRemark.Length > 0 ? "\n" : string.Empty) + "修改/补充历史：\n" + SoftwareUpdateHistoryFormatter.FormatAll(uh, userMap);
                }
                data.Updates.Add(new ReportUpdateRow
                {
                    TimeText = TimeText.ToLocalDisplay(u.OperatedAtUtc),
                    SoftwareName = u.SoftwareName,
                    OperationText = SoftwareUpdateOperations.Display(u.OperationType),
                    VersionText = (string.IsNullOrEmpty(u.OldVersion) && string.IsNullOrEmpty(u.NewVersion))
                        ? "—"
                        : (u.OldVersion ?? string.Empty) + " → " + (u.NewVersion ?? string.Empty),
                    ModelText = string.IsNullOrEmpty(u.NewProductModel) ? (string.IsNullOrEmpty(u.OldProductModel) ? "—" : u.OldProductModel) : u.NewProductModel,
                    PathsText = paths.ToString(),
                    OperatorText = userWithNo(u.OperatorUserId),
                    ResultText = u.Result + (u.IsTimeAnomaly ? "  [时间异常]" : string.Empty),
                    FileText = file.ToString(),
                    Remark = updateRemark,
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
            // 所有异常来源（导入批次、条目事件、复核、软件更新、问题登记、问题处理、本次导出）均已收集完成：
            // 顶部统计 = 实际异常明细行数；仅当没有任何异常时才写入占位说明行，且占位行不计入数量。
            stats.AnomalyCount = data.AnomalyLines.Count;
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
