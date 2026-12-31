using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    public sealed class ArchiveExportResult
    {
        public string ArchiveId { get; set; }
        public string TaskId { get; set; }
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public string RelativePath { get; set; }
        public long FileSize { get; set; }
        public string ArchiveSha256 { get; set; }
        public string ManifestSha256 { get; set; }
        public string FormatVersion { get; set; }
        public bool IntegrityOk { get; set; }
        public string IntegrityText { get; set; }
        public string SignatureStatus { get; set; }
        public string SignatureText { get; set; }
        public ArchiveVerifyResult Verify { get; set; }
    }

    /// <summary>
    /// §4 专用归档 .fclogx：ZIP 容器 + 专用扩展名 + 明确格式版本；完全离线导出与验证。
    /// 双层可信：哈希完整性始终生成并校验；配置证书时另对“规范化清单摘要”（manifest.json 字节的 SHA-256）签名。
    /// 私钥从不进入 EXE/源码/配置/归档；签名器通过 <see cref="IArchiveSigner"/> 可插拔。
    /// </summary>
    public sealed class ArchiveService
    {
        private readonly Db _db;
        private readonly TimeService _time;
        private readonly AppPaths _paths;
        private readonly ReportService _reports;

        /// <summary>可插拔签名器；默认未配置（仅哈希完整性）。</summary>
        public IArchiveSigner Signer { get; set; }

        public ArchiveService(Db db, TimeService time, AppPaths paths, ReportService reports = null)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            _db = db;
            _time = time ?? new TimeService(db);
            _paths = paths;
            _reports = reports;
            Signer = new NullArchiveSigner();
        }

        /// <summary>按配置创建签名器：仅公钥指纹与存储位置进入配置；无指纹时为未配置（仅哈希完整性）。</summary>
        public void ConfigureFromSettings(AppSettings settings)
        {
            string thumb = settings != null ? settings.ArchiveSigningThumbprint : null;
            if (string.IsNullOrWhiteSpace(thumb))
            {
                Signer = new NullArchiveSigner();
                return;
            }
            Signer = new WindowsStoreArchiveSigner(thumb, settings.ArchiveSigningStore);
        }

        public static string SafeFileName(string name)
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

        /// <summary>归档文件写入与完整备份/恢复之间的协调锁。</summary>
        public static readonly object ArchiveLibraryLock = new object();

        /// <summary>生成 .fclogx 归档（须在最终 PDF 导出成功后调用，复用同一 ReportData 快照）。</summary>
        public ArchiveExportResult Export(string taskId, ReportExport export, string pdfFullPath, ReportData data, User exporter, string sessionId)
        {
            lock (ArchiveLibraryLock)
            {
                return ExportCore(taskId, export, pdfFullPath, data, exporter, sessionId);
            }
        }

        private ArchiveExportResult ExportCore(string taskId, ReportExport export, string pdfFullPath, ReportData data, User exporter, string sessionId)
        {
            if (export == null) throw new ArgumentNullException(nameof(export));
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (exporter == null) throw new ArgumentNullException(nameof(exporter));
            if (string.IsNullOrEmpty(pdfFullPath) || !File.Exists(pdfFullPath))
                throw new FileNotFoundException("最终 PDF 不存在，无法生成归档：" + pdfFullPath, pdfFullPath);

            var credit = _db.Write((conn, tx) => _time.CaptureForWrite(conn, tx));
            string archiveId = Guid.NewGuid().ToString("D");
            byte[] pdfBytes = File.ReadAllBytes(pdfFullPath);

            // ---------- 载荷文件（除 manifest/integrity/signing 之外的全部内容） ----------
            var payload = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            Action<string, object> putJson = (path, obj) => payload[path] = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(obj));

            putJson("task.json", new ArchiveTaskPayload
            {
                TaskId = taskId,
                TaskNo = data.TaskNo,
                TaskName = data.TaskName,
                ArchiveNo = data.ArchiveNo,
                ReportVersion = export.ReportVersion,
                TaskFields = data.TaskFields,
                ReportFields = data.ReportFields,
                Stats = data.Stats
            });
            var rawItems = _db.Read(conn => ItemRepository.ListByTask(conn, null, taskId));
            var itemChanges = _db.Read(conn => ItemChangeRepository.ListByTask(conn, null, taskId));
            putJson("checklist.json", new ArchiveChecklistPayload { Items = data.Items, TaskItems = rawItems });
            putJson("history.json", new ArchiveHistoryPayload { Events = data.Events, Reviews = data.Reviews, BackfillLines = data.BackfillLines, AnomalyLines = data.AnomalyLines, ItemChanges = itemChanges });
            putJson("members.json", new ArchiveMembersPayload { Participants = data.Participants, Sessions = data.Sessions });
            putJson("updates.json", new ArchiveUpdatesPayload { Updates = data.Updates });
            putJson("issues.json", new ArchiveIssuesPayload { Issues = data.Issues });
            payload[ArchiveFormat.ReportPath] = pdfBytes;

            var handMeta = new ArchiveHandSignatureMeta
            {
                IsSigned = data.IsSigned && data.SignaturePng != null && data.SignaturePng.Length > 0,
                SignatureId = data.SignatureId,
                SignerUserId = data.IsSigned ? exporter.UserId : null,
                SignerName = data.IsSigned ? data.SignerName : null,
                SignerEmployeeNo = data.IsSigned ? data.SignerEmployeeNo : null,
                SignedAtTimeText = data.IsSigned ? data.SignedTimeText : null,
                ReportVersion = export.ReportVersion,
                SnapshotSha256 = data.SnapshotSha256,
                SignatureFile = data.IsSigned ? ArchiveFormat.SignaturePngPath : null,
                StatusText = data.IsSigned ? "已签署（现场手写确认）" : "未签署",
                Note = "手写签名属于软件内部现场确认记录，不等同于 CA 认证或法定电子签名。"
            };
            putJson(ArchiveFormat.SignatureMetaPath, handMeta);
            if (handMeta.IsSigned) payload[ArchiveFormat.SignaturePngPath] = data.SignaturePng;

            // 附件原件（仅归档存在的文件；缺失项在 manifest 中标注）
            var attachmentRefs = new List<ArchiveAttachmentRef>();
            int attIndex = 0;
            foreach (var a in data.Attachments)
            {
                attIndex++;
                var rf = new ArchiveAttachmentRef
                {
                    FileName = a.FileName,
                    LinkText = a.LinkText,
                    AddedByText = a.AddedByText,
                    TimeText = a.TimeText,
                    Sha256 = a.Sha256,
                    Length = a.SizeBytes,
                    Missing = !a.Exists
                };
                if (a.Exists && !string.IsNullOrEmpty(a.FullPath) && File.Exists(a.FullPath))
                {
                    try
                    {
                        string safe = SafeFileName(Path.GetFileName(a.FileName));
                        string entry = "attachments/" + attIndex.ToString("000", CultureInfo.InvariantCulture) + "_" + safe;
                        var bytes = File.ReadAllBytes(a.FullPath);
                        payload[entry] = bytes;
                        rf.EntryPath = entry;
                        rf.Missing = false;
                        rf.Sha256 = Sha256Helper.ComputeBytes(bytes);
                        rf.Length = bytes.Length;
                    }
                    catch
                    {
                        rf.Missing = true;
                    }
                }
                attachmentRefs.Add(rf);
            }

            // ---------- manifest.json（确定性：固定属性顺序 + 文件按路径 Ordinal 排序） ----------
            var manifest = new ArchiveManifest
            {
                FormatVersion = ArchiveFormat.FormatVersion,
                ArchiveId = archiveId,
                TaskId = taskId,
                TaskNo = data.TaskNo,
                TaskName = data.TaskName,
                ArchiveNo = data.ArchiveNo,
                ReportVersion = export.ReportVersion,
                Signed = handMeta.IsSigned,
                ExportTimeUtc = credit.UtcText,
                ExportTimeText = TimeText.ToLocalDisplay(credit.UtcText),
                ExportedBy = new ArchiveExporter { UserId = exporter.UserId, Name = exporter.Name, EmployeeNo = exporter.EmployeeNo },
                Software = new ArchiveSoftware { Name = ArchiveFormat.SoftwareName, Version = ArchiveFormat.SoftwareVersion },
                Attachments = attachmentRefs.OrderBy(x => x.EntryPath ?? string.Empty, StringComparer.Ordinal).ToList()
            };
            manifest.Files = payload.Keys.OrderBy(k => k, StringComparer.Ordinal)
                .Select(k => new ArchiveFileEntry { Path = k, Length = payload[k].LongLength, Sha256 = Sha256Helper.ComputeBytes(payload[k]) })
                .ToList();
            manifest.FileCount = manifest.Files.Count;
            byte[] manifestBytes = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(manifest));
            string manifestDigest = Sha256Helper.ComputeBytes(manifestBytes);
            payload[ArchiveFormat.ManifestPath] = manifestBytes;

            // ---------- integrity.json（覆盖 manifest + 全部载荷；不包含 integrity 自身与 signing/） ----------
            var integrity = new ArchiveIntegrity
            {
                FormatVersion = ArchiveFormat.FormatVersion,
                Algorithm = "SHA-256",
                GeneratedAtUtc = credit.UtcText,
                Files = payload.Keys.OrderBy(k => k, StringComparer.Ordinal)
                    .Select(k => new ArchiveFileEntry { Path = k, Length = payload[k].LongLength, Sha256 = Sha256Helper.ComputeBytes(payload[k]) })
                    .ToList()
            };
            integrity.FileCount = integrity.Files.Count;
            payload[ArchiveFormat.IntegrityPath] = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(integrity));

            // ---------- 可选证书签名（覆盖规范化清单摘要 = manifest.json 字节的 SHA-256） ----------
            byte[] signingBytes = null;
            if (Signer != null && Signer.IsConfigured)
            {
                try
                {
                    byte[] digest = Sha256ToBytes(manifestDigest);
                    var sf = Signer.Sign(digest, credit.UtcNow);
                    sf.ManifestDigest = manifestDigest;
                    sf.SignedBy = exporter.Name + "（" + exporter.EmployeeNo + "）";
                    signingBytes = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(sf));
                }
                catch (Exception ex)
                {
                    // 已配置证书但签名失败：不静默降级为“未提供签名”，直接失败并说明原因
                    throw new InvalidOperationException("归档数字签名失败（已配置签名证书）：" + ex.Message, ex);
                }
            }
            else if (Signer is WindowsStoreArchiveSigner && !string.IsNullOrEmpty(((WindowsStoreArchiveSigner)Signer).ConfiguredThumbprint))
            {
                throw new InvalidOperationException("已配置归档签名证书指纹 " + ((WindowsStoreArchiveSigner)Signer).ConfiguredThumbprint +
                                                    "，但在证书存储中未找到带私钥的证书，无法签名。请检查证书安装或清空配置（仅使用哈希完整性）。");
            }

            // ---------- 写 ZIP（先临时文件，验证后原子改名） ----------
            Directory.CreateDirectory(_paths.ArchivesDir);
            string stamp = credit.UtcNow.ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
            string baseName = SafeFileName(data.TaskNo) + "_" + stamp + "_R" + export.ReportVersion + (handMeta.IsSigned ? "_已签署" : "_未签署") + "_完整归档";
            string fileName = baseName + ArchiveFormat.Extension;
            int n = 2;
            while (File.Exists(Path.Combine(_paths.ArchivesDir, fileName)) || File.Exists(Path.Combine(_paths.ArchivesDir, fileName + ".tmp"))
                   || _db.Read(c => ArchiveExportRepository.FileNameExists(c, null, fileName)))
            {
                fileName = baseName + "_" + n + ArchiveFormat.Extension;
                n++;
            }
            string full = Path.Combine(_paths.ArchivesDir, fileName);
            string temp = full + ".tmp";
            if (File.Exists(temp)) File.Delete(temp);
            try
            {
                using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    foreach (var kv in payload.OrderBy(x => x.Key, StringComparer.Ordinal))
                    {
                        var entry = zip.CreateEntry(kv.Key, CompressionLevel.Optimal);
                        using (var es = entry.Open()) es.Write(kv.Value, 0, kv.Value.Length);
                    }
                    if (signingBytes != null)
                    {
                        var entry = zip.CreateEntry(ArchiveFormat.SigningPath, CompressionLevel.Optimal);
                        using (var es = entry.Open()) es.Write(signingBytes, 0, signingBytes.Length);
                    }
                }

                // 生成后自校验（哈希完整性 + 签名状态必须与写入时一致）
                var verify = new ArchiveVerifier(_paths, _time).Verify(temp);
                if (!verify.IntegrityOk) throw new InvalidOperationException("归档生成后完整性自检失败：" + verify.IntegrityText);
                if (signingBytes == null)
                {
                    if (verify.SignatureStatus != ArchiveSignatureStatus.NotProvided)
                        throw new InvalidOperationException("归档生成后签名自检不一致：预期未提供签名，实际 " + verify.SignatureStatus + "（" + verify.SignatureDetail + "）");
                }
                else if (verify.SignatureStatus == ArchiveSignatureStatus.Invalid || verify.SignatureStatus == ArchiveSignatureStatus.Error ||
                         verify.SignatureStatus == ArchiveSignatureStatus.NotProvided)
                {
                    throw new InvalidOperationException("归档生成后签名自检失败：" + verify.SignatureStatus + "（" + verify.SignatureDetail + "）");
                }
                File.Move(temp, full);

                var rec = new ArchiveExportRecord
                {
                    ArchiveId = archiveId,
                    TaskId = taskId,
                    FileName = fileName,
                    RelativePath = "Archives/" + fileName,
                    FileSize = new FileInfo(full).Length,
                    ArchiveSha256 = verify.ArchiveSha256,
                    FormatVersion = ArchiveFormat.FormatVersion,
                    ManifestSha256 = manifestDigest,
                    ReportFileName = export.FileName,
                    IntegrityOk = verify.IntegrityOk,
                    SignatureStatus = verify.SignatureStatus,
                    ExportedBy = exporter.UserId,
                    ExportedAtUtc = credit.UtcText,
                    ExportedAtOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                };
                try
                {
                    _db.Write((conn, tx) =>
                    {
                        ArchiveExportRepository.Insert(conn, tx, rec);
                        AuditRepository.Add(conn, tx, exporter.UserId, sessionId, "ExportArchive", "archive", archiveId, taskId,
                            "导出 .fclogx 归档：" + fileName + "（格式 " + ArchiveFormat.FormatVersion + "，报告版本 R" + export.ReportVersion + "，" +
                            (handMeta.IsSigned ? "已签署" : "未签署") + "，完整性通过，" + ArchiveSignatureStatus.Display(verify.SignatureStatus) +
                            "，清单摘要 " + manifestDigest + "）", null, verify.ArchiveSha256, null, credit);
                    });
                }
                catch
                {
                    try { if (File.Exists(full)) File.Delete(full); } catch { }
                    throw;
                }

                return new ArchiveExportResult
                {
                    ArchiveId = archiveId,
                    TaskId = taskId,
                    FilePath = full,
                    FileName = fileName,
                    RelativePath = rec.RelativePath,
                    FileSize = rec.FileSize,
                    ArchiveSha256 = rec.ArchiveSha256,
                    ManifestSha256 = manifestDigest,
                    FormatVersion = ArchiveFormat.FormatVersion,
                    IntegrityOk = verify.IntegrityOk,
                    IntegrityText = verify.IntegrityText,
                    SignatureStatus = verify.SignatureStatus,
                    SignatureText = verify.SignatureText,
                    Verify = verify
                };
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }

        private static byte[] Sha256ToBytes(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(i * 2, 2), 16);
            return bytes;
        }

        public List<ArchiveExportRecord> ListByTask(string taskId)
        {
            return _db.Read(c => ArchiveExportRepository.ListByTask(c, null, taskId));
        }

        public ArchiveVerifyResult Verify(string archivePath)
        {
            return new ArchiveVerifier(_paths, _time).Verify(archivePath);
        }
    }
}
