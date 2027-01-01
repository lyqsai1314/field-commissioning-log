using System;
using System.Collections.Generic;
using System.Data.SQLite;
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
    public sealed class BackupInfo
    {
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public long FileSize { get; set; }
        public DateTime ModifiedLocal { get; set; }
        /// <summary>full = 完整备份（数据库+附件+正式归档）；db = 仅数据库；pre-restore = 恢复前保护性备份；pre-migrate = 迁移前备份。</summary>
        public string Kind { get; set; }
        /// <summary>列表展示的类型文本（清晰区分完整备份与旧格式仅数据库备份）。</summary>
        public string KindText { get; set; }
        public bool IsFullBackup { get; set; }
        public int? AttachmentCount { get; set; }
        public int? ArchiveCount { get; set; }
    }

    /// <summary>一次完整备份（.fclbackup）的创建结果。</summary>
    public sealed class FullBackupCreateResult
    {
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public long FileSize { get; set; }
        public string PackageSha256 { get; set; }
        public int AttachmentCount { get; set; }
        public int ArchiveCount { get; set; }
        public long AttachmentTotalBytes { get; set; }
        /// <summary>true 表示数据库、附件库与正式归档库检查无异常；保护性备份在当前数据已有异常时为 false。</summary>
        public bool Complete { get; set; }
        public int AnomalyCount { get; set; }
        public FullBackupVerifyResult Verify { get; set; }
    }

    /// <summary>一次恢复操作的完整结果（界面据此明确反馈成功/失败、回滚结果与手工恢复指引）。</summary>
    public sealed class RestoreResult
    {
        public bool Success { get; set; }
        public string BackupPath { get; set; }
        /// <summary>true = 从 .fclbackup 完整备份恢复（数据库 + 附件 + 正式归档）；false = 从旧格式 .db 仅恢复数据库。</summary>
        public bool IsFullBackup { get; set; }
        public int RestoredAttachmentCount { get; set; }
        public int RestoredArchiveCount { get; set; }
        public string ArchiveCheckText { get; set; }
        /// <summary>完整备份恢复后的附件核对结果（数据库记录数、文件数、缺失/多余/哈希不符）。</summary>
        public string AttachmentCheckText { get; set; }
        /// <summary>恢复前对当前数据生成的保护性备份路径（校验备份失败、尚未开始时为空）。</summary>
        public string ProtectiveBackupPath { get; set; }
        public bool RollbackAttempted { get; set; }
        public bool RollbackSucceeded { get; set; }
        public string ErrorMessage { get; set; }
        public string RollbackError { get; set; }
        /// <summary>当前（操作结束后）数据状态说明。</summary>
        public string CurrentStateText { get; set; }
        /// <summary>回滚失败时的手工恢复步骤；其他情况为空。</summary>
        public string ManualRecoverySteps { get; set; }
        /// <summary>可直接展示给用户的完整反馈文本。</summary>
        public string UserMessage { get; set; }
        public Exception Exception { get; set; }
    }

    /// <summary>
    /// 本地数据备份/恢复（P0 + §13 完整备份）：
    /// - 旧格式 .db：SQLite BackupDatabase 一致性数据库备份（明确标注“仅数据库，不含附件”）；
    /// - 新格式 .fclbackup：数据库一致性快照 + 完整 Attachments/ 附件库 + Archives/ 正式归档 + manifest（逐文件长度/SHA-256）+ integrity 清单；
    ///   创建后自校验再原子改名；恢复前先校验备份包并生成保护性完整备份，采用附件目录暂存切换 + 数据库恢复，失败自动回滚并明确反馈；
    /// - 附件入库、正式归档导出与完整备份/恢复分别通过协调锁串行化，避免文件目录扫描/切换与业务写入交错。
    /// </summary>
    public sealed class BackupService
    {
        /// <summary>附件入库（AttachmentService）与完整备份/恢复快照的协调锁（同一进程内串行化）。</summary>
        public static readonly object AttachmentLibraryLock = new object();

        private readonly Db _db;
        private readonly TimeService _time;
        private readonly AppPaths _paths;

        public BackupService(Db db, TimeService time, AppPaths paths)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            _db = db;
            _time = time ?? new TimeService(db);
            _paths = paths;
        }

        /// <summary>测试钩子：旧格式备份临时文件写好后、校验/改名之前调用（可抛 IOException 模拟磁盘写满）。</summary>
        public Action<string> FaultDuringBackup { get; set; }
        /// <summary>测试钩子：完整备份包临时文件写好后、校验/改名之前调用（可抛异常模拟磁盘写满/中断）。</summary>
        public Action<string> FaultDuringFullBackup { get; set; }
        /// <summary>测试钩子：完整备份恢复开始改动任何数据之前调用（可抛异常模拟磁盘写满）。</summary>
        public Action<string> FaultBeforeFullRestore { get; set; }
        /// <summary>测试钩子：完整备份已切换附件目录、尚未写入数据库时调用（可抛异常模拟恢复中途失败）。</summary>
        public Action<string> FaultDuringFullRestore { get; set; }
        /// <summary>测试钩子：恢复原始数据完成后调用（可抛异常模拟恢复后的校验/迁移/审计失败）。</summary>
        public Action<string> FaultAfterRestore { get; set; }
        /// <summary>测试钩子：开始回滚之前调用，参数为保护性备份路径（可破坏该文件模拟回滚失败）。</summary>
        public Action<string> FaultBeforeRollback { get; set; }
        /// <summary>测试钩子：回滚前、写入当前库之前调用（可抛 IOException 模拟恢复阶段磁盘写满）。</summary>
        public Action<string> FaultBeforeRestoreWrite { get; set; }

        public static string NormalizeAttachmentRel(string relativePath)
        {
            string rel = (relativePath ?? string.Empty).Replace('\\', '/').Trim();
            const string prefix = "Attachments/";
            if (rel.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) rel = rel.Substring(prefix.Length);
            return rel.TrimStart('/');
        }

        // =====================================================================
        // 旧格式：仅数据库备份（.db）
        // =====================================================================

        public string CreateBackup(string label, User user, string sessionId)
        {
            Directory.CreateDirectory(_paths.BackupsDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string safeLabel = SanitizeLabel(label);
            string dest = Path.Combine(_paths.BackupsDir, "台账备份_" + stamp + "_" + safeLabel + ".db");
            string temp = dest + ".tmp";
            if (File.Exists(temp)) File.Delete(temp);

            long dbSize = 0;
            try { dbSize = new FileInfo(_db.DbPath).Length; } catch { }
            EnsureFreeSpace(_paths.BackupsDir, dbSize + 2 * 1024 * 1024, "创建备份");

            try
            {
                using (var src = _db.Open())
                using (var dst = new SQLiteConnection("Data Source=" + temp + ";Version=3;"))
                {
                    dst.Open();
                    src.BackupDatabase(dst, "main", "main", -1, null, 0);
                }

                if (FaultDuringBackup != null) FaultDuringBackup(temp);
                string detail;
                if (!Schema.CheckIntegrity(temp, out detail))
                {
                    throw new InvalidOperationException("备份完整性校验失败：" + detail);
                }
                File.Move(temp, dest);
            }
            catch
            {
                try { File.Delete(temp); } catch { }
                throw;
            }

            _db.Write((conn, tx) =>
            {
                var credit = _time.CaptureForWrite(conn, tx);
                AuditRepository.Add(conn, tx, user != null ? user.UserId : null, sessionId, "BackupCreate", "backup",
                    Path.GetFileName(dest), null, "数据备份（仅数据库，不含附件）：" + Path.GetFileName(dest), null, null, null, credit);
            });
            return dest;
        }

        private static void EnsureFreeSpace(string dir, long requiredBytes, string what)
        {
            try
            {
                string root = Path.GetPathRoot(Path.GetFullPath(dir));
                if (string.IsNullOrEmpty(root)) return;
                var di = new DriveInfo(root);
                if (!di.IsReady) return;
                long free = di.AvailableFreeSpace;
                if (free < requiredBytes)
                {
                    throw new InvalidOperationException(what + "失败：磁盘可用空间不足（需要约 " + FormatMb(requiredBytes) + "，当前可用 " + FormatMb(free) + "）。");
                }
            }
            catch (InvalidOperationException)
            {
                throw;
            }
            catch
            {
                // 无法读取磁盘信息时不阻断（如网络位置/权限限制），由后续写入失败兜底
            }
        }

        private static string FormatMb(long bytes)
        {
            return (bytes / 1024.0 / 1024.0).ToString("0.0", CultureInfo.InvariantCulture) + " MB";
        }

        public List<BackupInfo> ListBackups()
        {
            var list = new List<BackupInfo>();
            if (!Directory.Exists(_paths.BackupsDir)) return list;
            foreach (var f in Directory.GetFiles(_paths.BackupsDir, "*.db"))
            {
                var fi = new FileInfo(f);
                string kind = f.IndexOf("pre-restore", StringComparison.OrdinalIgnoreCase) >= 0 ? "pre-restore"
                    : (f.IndexOf("pre-migrate", StringComparison.OrdinalIgnoreCase) >= 0 ? "pre-migrate" : "db");
                list.Add(new BackupInfo
                {
                    FilePath = f,
                    FileName = fi.Name,
                    FileSize = fi.Length,
                    ModifiedLocal = fi.LastWriteTime,
                    Kind = kind,
                    IsFullBackup = false,
                    KindText = kind == "pre-restore" ? "恢复前保护性备份（仅数据库）"
                        : (kind == "pre-migrate" ? "迁移前备份（仅数据库）" : "仅数据库备份（旧格式，不含附件）")
                });
            }
            foreach (var f in Directory.GetFiles(_paths.BackupsDir, "*" + BackupFormat.Extension))
            {
                var fi = new FileInfo(f);
                string kind = f.IndexOf("pre-restore", StringComparison.OrdinalIgnoreCase) >= 0 ? "pre-restore" : "full";
                int? attCount = null;
                int? archiveCount = null;
                try
                {
                    using (var zip = ZipFile.OpenRead(f))
                    {
                        var me = zip.GetEntry(BackupFormat.ManifestPath);
                        if (me != null)
                        {
                            using (var s = me.Open())
                            using (var ms = new MemoryStream())
                            {
                                s.CopyTo(ms);
                                var m = JsonHelper.Deserialize<BackupManifest>(Encoding.UTF8.GetString(ms.ToArray()));
                                if (m != null) { attCount = m.Attachments != null ? m.Attachments.Count : (int?)null; archiveCount = m.Archives != null ? m.Archives.Count : (int?)null; }
                            }
                        }
                    }
                }
                catch
                {
                }
                list.Add(new BackupInfo
                {
                    FilePath = f,
                    FileName = fi.Name,
                    FileSize = fi.Length,
                    ModifiedLocal = fi.LastWriteTime,
                    Kind = kind,
                    IsFullBackup = true,
                    AttachmentCount = attCount,
                    ArchiveCount = archiveCount,
                    KindText = kind == "pre-restore" ? "恢复前保护性完整备份" : "完整备份（数据库 + 附件 + 归档）"
                });
            }
            list.Sort((a, b) => b.ModifiedLocal.CompareTo(a.ModifiedLocal));
            return list;
        }

        /// <summary>最近一次完整备份（.fclbackup，数据库 + 附件库）；从未备份或仅做过旧格式备份时返回 null。</summary>
        public BackupInfo GetLatestFullBackup()
        {
            return ListBackups().FirstOrDefault(b => b.IsFullBackup);
        }

        /// <summary>
        /// 读取完整备份包内的 manifest（含逐附件 RelativePath + SHA256），用于可靠核对附件备份覆盖情况。
        /// 包损坏或 manifest 缺失时返回 null（调用方应回退到保守判断）。
        /// </summary>
        public BackupManifest ReadFullBackupManifest(string backupFilePath)
        {
            if (string.IsNullOrEmpty(backupFilePath) || !File.Exists(backupFilePath)) return null;
            try
            {
                using (var zip = ZipFile.OpenRead(backupFilePath))
                {
                    var me = zip.GetEntry(BackupFormat.ManifestPath);
                    if (me == null) return null;
                    using (var s = me.Open())
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        return JsonHelper.Deserialize<BackupManifest>(Encoding.UTF8.GetString(ms.ToArray()));
                    }
                }
            }
            catch
            {
                return null;
            }
        }

        // =====================================================================
        // 新格式：完整备份 .fclbackup（数据库 + 附件库）
        // =====================================================================

        /// <summary>
        /// 创建完整备份包（数据库一致性快照 + 完整附件库 + 正式归档库 + manifest + integrity），校验通过后原子改名。
        /// 严格模式（默认）：数据库附件/正式归档记录存在缺失文件或哈希不一致时，显式报错且不生成“完整备份成功”。
        /// </summary>
        public FullBackupCreateResult CreateFullBackup(string label, User user, string sessionId)
        {
            return CreateFullBackupCore(label, user, sessionId, false);
        }

        private FullBackupCreateResult CreateFullBackupCore(string label, User user, string sessionId, bool allowAnomalies)
        {
            lock (AttachmentLibraryLock)
            lock (ArchiveService.ArchiveLibraryLock)
            {
                Directory.CreateDirectory(_paths.BackupsDir);
                string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff", CultureInfo.InvariantCulture);
                string safeLabel = SanitizeLabel(label);
                string fileName = "台账完整备份_" + stamp + "_" + safeLabel + BackupFormat.Extension;
                string dest = Path.Combine(_paths.BackupsDir, fileName);
                string temp = dest + ".tmp";
                if (File.Exists(temp)) File.Delete(temp);
                string work = Path.Combine(Path.GetTempPath(), "FieldLogFullBackup", Guid.NewGuid().ToString("N"));
                try
                {
                    Directory.CreateDirectory(Path.Combine(work, "database"));
                    string snap = Path.Combine(work, "database", "fieldlog.db");

                    // 1) 数据库一致性快照（继续使用 SQLite BackupDatabase，不直接复制活动 WAL 数据库）
                    using (var src = _db.Open())
                    using (var dst = new SQLiteConnection("Data Source=" + snap + ";Version=3;"))
                    {
                        dst.Open();
                        src.BackupDatabase(dst, "main", "main", -1, null, 0);
                    }
                    string detail;
                    if (!Schema.CheckIntegrity(snap, out detail))
                        throw new InvalidOperationException("数据库快照完整性校验失败：" + detail);
                    int schemaVersion;
                    using (var c = new SQLiteConnection("Data Source=" + snap + ";Version=3;"))
                    {
                        c.Open();
                        schemaVersion = Convert.ToInt32(Sql.Scalar(c, null, "PRAGMA user_version;"));
                    }
                    byte[] dbBytes = File.ReadAllBytes(snap);
                    string dbSha = Sha256Helper.ComputeBytes(dbBytes);

                    // 2) 附件库稳定快照（与附件入库共用锁）：枚举文件并检测与数据库记录的一致性
                    var anomalies = new List<string>();
                    var dbAtts = _db.Read(c => AttachmentRepository.ListAll(c, null));
                    var dbByRel = new Dictionary<string, Attachment>(StringComparer.OrdinalIgnoreCase);
                    foreach (var a in dbAtts)
                    {
                        string rel = NormalizeAttachmentRel(a.RelativePath);
                        if (rel.Length == 0) { anomalies.Add("附件记录缺少相对路径：" + a.FileName); continue; }
                        if (dbByRel.ContainsKey(rel)) { anomalies.Add("数据库存在重复附件路径记录：" + a.FileName); continue; }
                        dbByRel[rel] = a;
                    }

                    var fileEntries = new List<BackupAttachmentEntry>();
                    var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    if (Directory.Exists(_paths.AttachmentsDir))
                    {
                        foreach (var f in Directory.GetFiles(_paths.AttachmentsDir, "*", SearchOption.AllDirectories))
                        {
                            string rel = NormalizeAttachmentRel(f.Substring(_paths.AttachmentsDir.Length));
                            if (rel.Length == 0) continue;
                            if (!seenFiles.Add(rel))
                            {
                                anomalies.Add("附件库存在仅大小写不同的重复路径：" + rel);
                                continue;
                            }
                            var fi = new FileInfo(f);
                            string sha = Sha256Helper.ComputeFile(f);
                            fileEntries.Add(new BackupAttachmentEntry { RelativePath = rel, Length = fi.Length, Sha256 = sha });
                            Attachment rec;
                            if (dbByRel.TryGetValue(rel, out rec))
                            {
                                if (!string.Equals(sha, rec.Sha256, StringComparison.OrdinalIgnoreCase) || fi.Length != rec.FileSize)
                                    anomalies.Add("附件内容与数据库记录不一致（哈希/大小不符）：" + rel);
                            }
                            else
                            {
                                anomalies.Add("附件库存在未登记文件（数据库无对应记录）：" + rel);
                            }
                        }
                    }
                    foreach (var kv in dbByRel)
                    {
                        if (!seenFiles.Contains(kv.Key)) anomalies.Add("附件文件缺失（数据库有记录但文件不存在）：" + kv.Key);
                    }

                    fileEntries = fileEntries.OrderBy(x => x.RelativePath, StringComparer.Ordinal).ToList();

                    // 正式归档文件与数据库记录分离存储，必须和数据库一起进入完整备份。
                    var archiveEntries = new List<BackupAttachmentEntry>();
                    if (Directory.Exists(_paths.ArchivesDir))
                    {
                        foreach (var f in Directory.GetFiles(_paths.ArchivesDir, "*.fclogx", SearchOption.TopDirectoryOnly))
                        {
                            string rel = NormalizeAttachmentRel(f.Substring(_paths.ArchivesDir.Length));
                            if (rel.Length == 0) continue;
                            var fi = new FileInfo(f);
                            archiveEntries.Add(new BackupAttachmentEntry
                            {
                                RelativePath = rel,
                                Length = fi.Length,
                                Sha256 = Sha256Helper.ComputeFile(f)
                            });
                        }
                    }
                    archiveEntries = archiveEntries.OrderBy(x => x.RelativePath, StringComparer.Ordinal).ToList();
                    var archiveByPath = archiveEntries.ToDictionary(x => x.RelativePath, x => x, StringComparer.OrdinalIgnoreCase);
                    var archiveRecords = _db.Read(conn => ArchiveExportRepository.ListAll(conn, null));
                    foreach (var rec in archiveRecords)
                    {
                        string rel = NormalizeAttachmentRel(rec.RelativePath);
                        if (rel.StartsWith("Archives/", StringComparison.OrdinalIgnoreCase))
                            rel = rel.Substring("Archives/".Length);
                        BackupAttachmentEntry diskArchive = null;
                        if (rel.Length > 0 && !archiveByPath.TryGetValue(rel, out diskArchive))
                            anomalies.Add("正式归档文件缺失（数据库有记录但文件不存在）：" + rec.FileName);
                        else if (diskArchive != null &&
                                 (rec.FileSize != diskArchive.Length ||
                                  (!string.IsNullOrEmpty(rec.ArchiveSha256) && !string.Equals(rec.ArchiveSha256, diskArchive.Sha256, StringComparison.OrdinalIgnoreCase))))
                            anomalies.Add("正式归档文件与数据库登记的大小或 SHA-256 不一致：" + rec.FileName);
                    }
                    bool complete = anomalies.Count == 0;
                    if (!complete && !allowAnomalies)
                    {
                        throw new InvalidOperationException("完整备份失败：附件库存在异常或正式归档库存在异常，共 " + anomalies.Count + " 项，不能生成“完整备份成功”。\n" +
                            string.Join("\n", anomalies.Take(10).Select(x => "· " + x)) + (anomalies.Count > 10 ? "\n… 其余 " + (anomalies.Count - 10) + " 项" : string.Empty));
                    }

                    long attachmentBytes = fileEntries.Sum(x => x.Length);
                    long archiveBytes = archiveEntries.Sum(x => x.Length);
                    long dbSize = 0;
                    try { dbSize = new FileInfo(_db.DbPath).Length; } catch { }
                    EnsureFreeSpace(_paths.BackupsDir, dbSize + attachmentBytes + archiveBytes + 4 * 1024 * 1024, "创建完整备份");

                    var credit = _db.Write((conn, tx) => _time.CaptureForWrite(conn, tx));
                    string backupId = Guid.NewGuid().ToString("D");
                    var manifest = new BackupManifest
                    {
                        FormatVersion = BackupFormat.FormatVersion,
                        BackupId = backupId,
                        Label = safeLabel,
                        CreatedAtUtc = credit.UtcText,
                        CreatedAtText = TimeText.ToLocalDisplay(credit.UtcText),
                        CreatedByUserId = user != null ? user.UserId : null,
                        CreatedByName = user != null ? user.Name : null,
                        CreatedByEmployeeNo = user != null ? user.EmployeeNo : null,
                        SoftwareName = ArchiveFormat.SoftwareName,
                        SoftwareVersion = ArchiveFormat.SoftwareVersion,
                        SchemaVersion = schemaVersion,
                        DbEntry = BackupFormat.DbEntryPath,
                        DbLength = dbBytes.LongLength,
                        DbSha256 = dbSha,
                        AttachmentCount = fileEntries.Count,
                        AttachmentTotalBytes = attachmentBytes,
                        ArchiveCount = archiveEntries.Count,
                        ArchiveTotalBytes = archiveEntries.Sum(x => x.Length),
                        Complete = complete,
                        AnomalyCount = anomalies.Count,
                        Anomalies = anomalies,
                        Attachments = fileEntries,
                        Archives = archiveEntries
                    };
                    byte[] manifestBytes = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(manifest));

                    // 3) 写临时备份包（manifest + 数据库 + 附件 + 正式归档 + integrity）
                    var integrityFiles = new List<ArchiveFileEntry>
                    {
                        new ArchiveFileEntry { Path = BackupFormat.ManifestPath, Length = manifestBytes.LongLength, Sha256 = Sha256Helper.ComputeBytes(manifestBytes) },
                        new ArchiveFileEntry { Path = BackupFormat.DbEntryPath, Length = dbBytes.LongLength, Sha256 = dbSha }
                    };
                    var integrity = new BackupIntegrity
                    {
                        FormatVersion = BackupFormat.FormatVersion,
                        Algorithm = "SHA-256",
                        GeneratedAtUtc = credit.UtcText,
                        ManifestSha256 = integrityFiles[0].Sha256,
                        Files = integrityFiles
                    };
                    using (var fs = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                    using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                    {
                        WriteEntry(zip, BackupFormat.ManifestPath, manifestBytes);
                        WriteEntry(zip, BackupFormat.DbEntryPath, dbBytes);
                        foreach (var e in fileEntries)
                        {
                            string entryPath = BackupFormat.AttachmentsPrefix + e.RelativePath;
                            string full = Path.Combine(_paths.AttachmentsDir, e.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                            byte[] bytes = File.ReadAllBytes(full);
                            string sha = Sha256Helper.ComputeBytes(bytes);
                            integrity.Files.Add(new ArchiveFileEntry { Path = entryPath, Length = bytes.LongLength, Sha256 = sha });
                            WriteEntry(zip, entryPath, bytes);
                        }
                        foreach (var e in archiveEntries)
                        {
                            string entryPath = BackupFormat.ArchivesPrefix + e.RelativePath;
                            string full = Path.Combine(_paths.ArchivesDir, e.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                            byte[] bytes = File.ReadAllBytes(full);
                            string sha = Sha256Helper.ComputeBytes(bytes);
                            integrity.Files.Add(new ArchiveFileEntry { Path = entryPath, Length = bytes.LongLength, Sha256 = sha });
                            WriteEntry(zip, entryPath, bytes);
                        }
                        integrity.Files = integrity.Files.OrderBy(x => x.Path, StringComparer.Ordinal).ToList();
                        integrity.FileCount = integrity.Files.Count;
                        byte[] integrityBytes = new UTF8Encoding(false).GetBytes(JsonHelper.Serialize(integrity));
                        WriteEntry(zip, BackupFormat.IntegrityPath, integrityBytes);
                    }

                    if (FaultDuringFullBackup != null) FaultDuringFullBackup(temp);

                    // 4) 生成后校验（结构/哈希/数据库完整性）→ 原子改名
                    var verify = FullBackupVerifier.Verify(temp);
                    if (!verify.Ok) throw new InvalidOperationException("完整备份包生成后自检失败：" + string.Join("；", verify.Problems));
                    if (verify.AttachmentCount != fileEntries.Count) throw new InvalidOperationException("完整备份包附件数量自检不一致。");
                    File.Move(temp, dest);

                    string auditDetail = "完整备份（数据库 + " + fileEntries.Count + " 个附件 + " + archiveEntries.Count + " 个正式归档，" + FormatMb(attachmentBytes) +
                        (complete ? "，校验通过" : "，含 " + anomalies.Count + " 项当前异常（保护性备份）") + "）：" + fileName;
                    _db.Write((conn, tx) =>
                    {
                        AuditRepository.Add(conn, tx, user != null ? user.UserId : null, sessionId, "BackupCreateFull", "backup",
                            fileName, null, auditDetail, null, verify.PackageSha256, null, credit);
                    });

                    return new FullBackupCreateResult
                    {
                        FilePath = dest,
                        FileName = fileName,
                        FileSize = new FileInfo(dest).Length,
                        PackageSha256 = verify.PackageSha256,
                        AttachmentCount = fileEntries.Count,
                        AttachmentTotalBytes = attachmentBytes,
                        ArchiveCount = archiveEntries.Count,
                        Complete = complete,
                        AnomalyCount = anomalies.Count,
                        Verify = verify
                    };
                }
                catch
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                    throw;
                }
                finally
                {
                    try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
                }
            }
        }

        private static void WriteEntry(ZipArchive zip, string path, byte[] bytes)
        {
            var entry = zip.CreateEntry(path, CompressionLevel.Optimal);
            using (var es = entry.Open()) es.Write(bytes, 0, bytes.Length);
        }

        /// <summary>提取保护性备份包中的数据库条目到指定临时文件（回滚用）。</summary>
        private static void ExtractDbEntry(string packagePath, string destPath)
        {
            using (var zip = ZipFile.OpenRead(packagePath))
            {
                var e = zip.GetEntry(BackupFormat.DbEntryPath);
                if (e == null) throw new InvalidOperationException("保护性备份包缺少数据库快照：" + BackupFormat.DbEntryPath);
                Directory.CreateDirectory(Path.GetDirectoryName(destPath));
                using (var es = e.Open())
                using (var fs = new FileStream(destPath, FileMode.Create, FileAccess.Write))
                {
                    es.CopyTo(fs);
                }
            }
        }

        /// <summary>
        /// 从完整备份包（.fclbackup）恢复数据库与附件库：
        /// 校验备份包 → 生成保护性完整备份 → 暂存解包 → 附件目录切换 + 数据库恢复 → 核对附件记录与文件 → 审计；
        /// 任一步失败自动回滚到恢复前状态（旧附件回切 + 保护性备份数据库还原），回滚失败时给出保护性备份路径、当前状态与手工恢复步骤。
        /// </summary>
        public RestoreResult RestoreFullBackupEx(string packagePath, User user, string sessionId)
        {
            lock (AttachmentLibraryLock)
            lock (ArchiveService.ArchiveLibraryLock)
            {
                return RestoreFullBackupExCore(packagePath, user, sessionId);
            }
        }

        private RestoreResult RestoreFullBackupExCore(string packagePath, User user, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
                throw new FileNotFoundException("备份文件不存在：" + packagePath, packagePath);
            string backupName = Path.GetFileName(packagePath);
            var result = new RestoreResult { BackupPath = packagePath, IsFullBackup = true };

            // ① 校验待恢复的完整备份包（结构/路径/哈希/数据库完整性）
            var verify = FullBackupVerifier.Verify(packagePath);
            if (!verify.Ok)
            {
                result.Success = false;
                result.ErrorMessage = "完整备份包校验失败，不能恢复：" + string.Join("；", verify.Problems);
                result.CurrentStateText = "当前数据未作任何改动。";
                result.UserMessage = "恢复失败：完整备份包校验未通过，未执行恢复，当前数据未受影响。\n原因：" + string.Join("\n", verify.Problems.Select(x => "· " + x));
                return result;
            }
            if (verify.SchemaVersion > Schema.CurrentVersion)
            {
                // 校验器已通过 CheckIntegrity 拒绝高版本；此处为显式双保险
                result.Success = false;
                result.ErrorMessage = "备份内数据库版本（v" + verify.SchemaVersion + "）高于当前程序支持版本（v" + Schema.CurrentVersion + "）。";
                result.CurrentStateText = "当前数据未作任何改动。";
                result.UserMessage = "恢复失败：" + result.ErrorMessage + "，当前数据未受影响。";
                return result;
            }

            string stage = Path.Combine(_paths.BackupsDir, ".restore-stage-" + Guid.NewGuid().ToString("N"));
            string oldAtt = Path.Combine(_paths.DataDir, "Attachments.old-" + Guid.NewGuid().ToString("N"));
            string attDir = _paths.AttachmentsDir;
            string oldArchives = Path.Combine(_paths.DataDir, "Archives.old-" + Guid.NewGuid().ToString("N"));
            string archivesDir = _paths.ArchivesDir;

            // ② 解包到受控暂存目录
            try
            {
                FullBackupVerifier.ExtractToDirectory(packagePath, stage);
            }
            catch (Exception ex)
            {
                TryDeleteDirectory(stage);
                result.Success = false;
                result.ErrorMessage = "完整备份包解包失败：" + ex.Message;
                result.CurrentStateText = "当前数据未作任何改动。";
                result.UserMessage = "恢复失败：备份包解包失败，当前数据未受影响。\n原因：" + ex.Message;
                result.Exception = ex;
                return result;
            }
            string stagedDb = Path.Combine(stage, "database", "fieldlog.db");
            string stagedAtt = Path.Combine(stage, "attachments");
            string stagedArchives = Path.Combine(stage, "archives");

            // ③ 对当前数据创建保护性完整备份（允许当前附件已有异常，保证任何情况下都能回滚）
            string protective;
            try
            {
                protective = CreateFullBackupCore("pre-restore", user, sessionId, true).FilePath;
                var pv = FullBackupVerifier.Verify(protective);
                if (!pv.Ok) throw new InvalidOperationException("保护性完整备份校验失败：" + string.Join("；", pv.Problems));
            }
            catch (Exception ex)
            {
                TryDeleteDirectory(stage);
                result.Success = false;
                result.ErrorMessage = "恢复前生成保护性完整备份失败，已中止恢复：" + ex.Message;
                result.CurrentStateText = "当前数据未作任何改动（尚未开始恢复）。";
                result.UserMessage = "恢复失败：恢复前保护性完整备份失败，已中止恢复，当前数据未受影响。\n原因：" + ex.Message;
                result.Exception = ex;
                return result;
            }
            result.ProtectiveBackupPath = protective;

            bool movedOld = false;
            bool placedNew = false;
            bool rolledBackAtt = false;
            bool movedOldArchives = false;
            bool placedNewArchives = false;
            bool rolledBackArchives = false;
            try
            {
                if (FaultBeforeFullRestore != null) FaultBeforeFullRestore(packagePath);

                // ④ 暂存切换附件目录：当前 Attachments → Attachments.old-xxx；暂存附件 → Attachments
                if (Directory.Exists(attDir))
                {
                    Directory.Move(attDir, oldAtt);
                    movedOld = true;
                }
                if (Directory.Exists(stagedAtt)) Directory.Move(stagedAtt, attDir);
                else Directory.CreateDirectory(attDir);
                placedNew = true;

                // 正式归档目录与附件目录一并切换，保证数据库中的归档路径仍可用。
                // 旧版完整备份没有 archives/ 条目：为避免升级前的归档被清空，保持当前归档目录不变。
                bool backupHasArchiveManifest = verify.Manifest != null && verify.Manifest.Archives != null;
                if (backupHasArchiveManifest)
                {
                    if (Directory.Exists(archivesDir))
                    {
                        Directory.Move(archivesDir, oldArchives);
                        movedOldArchives = true;
                    }
                    if (Directory.Exists(stagedArchives))
                        Directory.Move(stagedArchives, archivesDir);
                    else
                        Directory.CreateDirectory(archivesDir); // 新版备份明确记录 0 份归档，也必须恢复为空目录
                    placedNewArchives = true;
                }
                else if (!Directory.Exists(archivesDir))
                {
                    Directory.CreateDirectory(archivesDir);
                }

                if (FaultDuringFullRestore != null) FaultDuringFullRestore(packagePath);

                // ⑤ 写入数据库快照
                RestoreRaw(stagedDb);
                if (FaultAfterRestore != null) FaultAfterRestore(packagePath);
                string detail;
                if (!Schema.CheckIntegrity(_db.DbPath, out detail))
                    throw new InvalidOperationException("恢复后的数据库完整性校验失败：" + detail);

                // 兼容旧版本完整备份：按需执行迁移（迁移前备份由 Schema.Initialize 负责）
                Schema.Initialize(_db, _paths.BackupsDir, _time.Clock, null);

                // ⑥ 恢复后核对数据库附件记录与文件实体
                var check = CheckAttachmentConsistency();
                // 完整备份声明附件集合完整时，恢复后的实体核对也必须通过；否则不能报成功，交由统一回滚流程恢复现场。
                // 对恢复前已有异常的保护性备份（Complete=false）保留兼容行为，并在结果中展示核对异常。
                if (verify.Manifest != null && verify.Manifest.Complete && !check.Clean)
                    throw new InvalidOperationException("恢复后附件核对失败：" + check.Summary);
                result.AttachmentCheckText = check.Summary;
                result.RestoredAttachmentCount = verify.AttachmentCount;
                result.RestoredArchiveCount = verify.Manifest != null ? verify.Manifest.ArchiveCount : 0;
                result.ArchiveCheckText = CheckRestoredArchives(verify.Manifest);

                _db.Write((conn, tx) =>
                {
                    var credit = _time.CaptureForWrite(conn, tx);
                    AuditRepository.Add(conn, tx, user != null ? user.UserId : null, sessionId, "BackupRestore", "backup",
                        backupName, null,
                        "从完整备份恢复（数据库 + " + verify.AttachmentCount + " 个附件；恢复前保护性备份：" + Path.GetFileName(protective) + "）：" + backupName +
                        (verify.Manifest != null && verify.Manifest.Complete ? "" : "（含当前异常保护性备份）"),
                        null, null, check.Summary, credit);
                });
                result.Success = true;
                result.CurrentStateText = "已从完整备份恢复到备份时点（数据库、附件库与正式归档库），完整性校验通过。" + (check.Summary.Length > 0 ? " " + check.Summary : string.Empty);
                result.UserMessage = "恢复成功：已从完整备份 " + backupName + " 恢复数据库、附件库（" + verify.AttachmentCount + " 个附件）与正式归档库（" + (verify.Manifest != null ? verify.Manifest.ArchiveCount : 0) + " 个文件），并通过完整性校验。\n" +
                                     "恢复前数据已保护性完整备份为：" + Path.GetFileName(protective) + "\n" + result.AttachmentCheckText + "\n" + result.ArchiveCheckText;

                // 成功后清理旧附件与暂存目录
                TryDeleteDirectory(oldAtt);
                TryDeleteDirectory(oldArchives);
                TryDeleteDirectory(stage);
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
                result.Exception = ex;
                result.RollbackAttempted = true;

                string rollbackError = null;
                try
                {
                    if (FaultBeforeRollback != null) FaultBeforeRollback(protective);
                    // 回滚附件目录：删除新附件，旧附件回切
                    if (placedNew)
                    {
                        if (Directory.Exists(attDir)) Directory.Delete(attDir, true);
                        placedNew = false;
                    }
                    if (movedOld && Directory.Exists(oldAtt) && !Directory.Exists(attDir))
                    {
                        Directory.Move(oldAtt, attDir);
                        rolledBackAtt = true;
                    }
                    if (placedNewArchives)
                    {
                        if (Directory.Exists(archivesDir)) Directory.Delete(archivesDir, true);
                        placedNewArchives = false;
                    }
                    if (movedOldArchives && Directory.Exists(oldArchives) && !Directory.Exists(archivesDir))
                    {
                        Directory.Move(oldArchives, archivesDir);
                        rolledBackArchives = true;
                    }
                    // 回滚数据库：从保护性完整备份包提取数据库快照并写回
                    string rbDb = Path.Combine(stage, "rollback_protective.db");
                    ExtractDbEntry(protective, rbDb);
                    RestoreRaw(rbDb);
                    string rdetail;
                    if (!Schema.CheckIntegrity(_db.DbPath, out rdetail))
                        throw new InvalidOperationException("回滚后数据库完整性校验失败：" + rdetail);
                    result.RollbackSucceeded = true;
                }
                catch (Exception rex)
                {
                    // 绝不吞掉回滚异常：记录并完整告知用户；保留保护性备份与旧附件目录便于人工恢复
                    rollbackError = rex.Message;
                    result.RollbackSucceeded = false;
                    result.RollbackError = rollbackError;
                    try { LogService.Error("完整备份恢复回滚失败", rex); } catch { }
                }

                if (result.RollbackSucceeded)
                {
                    TryDeleteDirectory(stage);
                    result.CurrentStateText = "恢复失败，已自动回滚到恢复前的数据库、附件库与正式归档库并通过完整性校验；可继续使用。保护性备份：" + protective;
                    result.UserMessage =
                        "恢复失败：已自动回滚到恢复前的数据库、附件库与正式归档库（完整性校验通过）。\n" +
                        "失败原因：" + ex.Message + "\n" +
                        "保护性完整备份：" + protective;
                }
                else
                {
                    string keepOldAtt = (movedOld && !rolledBackAtt) ? oldAtt : null;
                    string keepOldArchives = (movedOldArchives && !rolledBackArchives) ? oldArchives : null;
                    string steps = BuildFullManualRecoverySteps(protective, packagePath, keepOldAtt, keepOldArchives);
                    result.CurrentStateText =
                        "回滚未完成：当前数据库、附件库或正式归档库可能处于不完整状态。" +
                        "（目标完整备份：" + packagePath + "；恢复前保护性完整备份：" + protective + "）";
                    result.ManualRecoverySteps = steps;
                    result.UserMessage =
                        "恢复失败，且自动回滚也失败！当前数据可能不可用，请按以下步骤手工恢复。\n" +
                        "失败原因：" + ex.Message + "\n" +
                        "回滚失败原因：" + (rollbackError ?? "未知") + "\n" +
                        "保护性完整备份（含恢复前的数据库、附件库与正式归档库）：" + protective + "\n" +
                        "当前数据状态：" + result.CurrentStateText + "\n" +
                        "手工恢复步骤：\n" + steps;
                }
                return result;
            }
        }

        private static void TryDeleteDirectory(string dir)
        {
            try { if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }

        private static string BuildFullManualRecoverySteps(string protectivePackage, string backupPath, string oldAttachmentsDir, string oldArchivesDir)
        {
            var lines = new List<string>
            {
                "1. 立即停止当前程序，并复制一份整个 FieldLog_Data 目录作为现场保留，不要继续写入；",
                "2. 恢复前的数据库与附件库都在保护性完整备份包中：" + protectivePackage + "（ZIP 容器，可用资源管理器或解压工具打开）；",
                "3. 解压该包：把其中的 database/fieldlog.db 复制到 FieldLog_Data\\fieldlog.db（同时删除/改名 fieldlog.db-wal、fieldlog.db-shm）；",
                "4. 把该包中的 attachments/ 整个目录复制为 FieldLog_Data\\Attachments（先改名或删除损坏的 Attachments 目录）；",
                "5. 若备份包包含 archives/，把该目录复制为 FieldLog_Data\\Archives（先改名或删除损坏的 Archives 目录）；"
            };
            if (!string.IsNullOrEmpty(oldAttachmentsDir))
                lines.Add("   也可把保留的旧附件目录 " + oldAttachmentsDir + " 改名为 FieldLog_Data\\Attachments；");
            if (!string.IsNullOrEmpty(oldArchivesDir))
                lines.Add("   旧正式归档目录保留在 " + oldArchivesDir + "，必要时可改名恢复为 FieldLog_Data\\Archives；");
            lines.Add("6. 重新启动程序，使用恢复前的账号登录，确认任务/清单/历史/附件/正式归档均可打开；");
            lines.Add("7. 若保护性备份包不可用，可尝试目标完整备份包：" + backupPath + "（注意其为更早时点的数据）；");
            lines.Add("8. 仍无法恢复时，请保留 FieldLog_Data 目录、上述备份包与程序 Logs 目录一并交给管理员排查。");
            return string.Join("\n", lines);
        }

        /// <summary>核对恢复后的正式归档文件与备份清单及数据库导出记录。</summary>
        private string CheckRestoredArchives(BackupManifest manifest)
        {
            if (manifest == null || manifest.Archives == null)
                return "正式归档核对：旧版完整备份未提供归档清单，已按兼容策略保留当前归档目录。";

            var problems = new List<string>();
            foreach (var item in manifest.Archives)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.RelativePath))
                {
                    problems.Add("备份清单存在空归档路径");
                    continue;
                }
                string full = Path.Combine(_paths.ArchivesDir, item.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full))
                {
                    problems.Add("恢复后正式归档缺失：" + item.RelativePath);
                    continue;
                }
                var fi = new FileInfo(full);
                if (fi.Length != item.Length || !string.Equals(Sha256Helper.ComputeFile(full), item.Sha256, StringComparison.OrdinalIgnoreCase))
                    problems.Add("恢复后正式归档大小或 SHA-256 不符：" + item.RelativePath);
            }

            var records = _db.Read(conn => ArchiveExportRepository.ListAll(conn, null));
            foreach (var record in records)
            {
                string rel = NormalizeAttachmentRel(record.RelativePath);
                if (rel.StartsWith("Archives/", StringComparison.OrdinalIgnoreCase))
                    rel = rel.Substring("Archives/".Length);
                if (rel.Length == 0) continue;
                string full = Path.Combine(_paths.ArchivesDir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (!File.Exists(full))
                {
                    problems.Add("数据库登记的正式归档文件缺失：" + record.FileName);
                    continue;
                }
                var fi = new FileInfo(full);
                if (record.FileSize != fi.Length ||
                    (!string.IsNullOrEmpty(record.ArchiveSha256) && !string.Equals(Sha256Helper.ComputeFile(full), record.ArchiveSha256, StringComparison.OrdinalIgnoreCase)))
                    problems.Add("正式归档与数据库登记不一致：" + record.FileName);
            }

            if (problems.Count == 0)
                return "正式归档核对： " + manifest.ArchiveCount + " 份归档，文件存在且长度/SHA-256 与备份清单及数据库登记一致。";
            if (manifest.Complete)
                throw new InvalidOperationException("恢复后正式归档核对失败：" + string.Join("；", problems));
            return "正式归档核对发现 " + problems.Count + " 项原有数据异常（保护性备份）： " + string.Join("；", problems.Take(8));
        }

        /// <summary>核对数据库附件记录与附件库文件实体：缺失 / 多余 / 哈希不符。</summary>
        public AttachmentConsistencyReport CheckAttachmentConsistency()
        {
            var report = new AttachmentConsistencyReport();
            try
            {
                var dbAtts = _db.Read(c => AttachmentRepository.ListAll(c, null));
                var byRel = new Dictionary<string, Attachment>(StringComparer.OrdinalIgnoreCase);
                foreach (var a in dbAtts)
                {
                    string rel = NormalizeAttachmentRel(a.RelativePath);
                    if (rel.Length == 0) { report.Missing.Add("（空路径）" + a.FileName); continue; }
                    if (!byRel.ContainsKey(rel)) byRel[rel] = a;
                }
                var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (Directory.Exists(_paths.AttachmentsDir))
                {
                    foreach (var f in Directory.GetFiles(_paths.AttachmentsDir, "*", SearchOption.AllDirectories))
                    {
                        string rel = NormalizeAttachmentRel(f.Substring(_paths.AttachmentsDir.Length));
                        files.Add(rel);
                        Attachment rec;
                        if (byRel.TryGetValue(rel, out rec))
                        {
                            var fi = new FileInfo(f);
                            string sha = Sha256Helper.ComputeFile(f);
                            if (!string.Equals(sha, rec.Sha256, StringComparison.OrdinalIgnoreCase) || fi.Length != rec.FileSize)
                                report.HashMismatch.Add(rel);
                        }
                        else
                        {
                            report.Extra.Add(rel);
                        }
                    }
                }
                foreach (var kv in byRel)
                {
                    if (!files.Contains(kv.Key)) report.Missing.Add(kv.Key);
                }
                report.RecordCount = dbAtts.Count;
                report.FileCount = files.Count;
            }
            catch (Exception ex)
            {
                report.Error = ex.Message;
            }
            return report;
        }

        // =====================================================================
        // 旧格式 .db 恢复（仅数据库）：保留既有行为，明确提示不含附件
        // =====================================================================

        public string RestoreBackup(string backupPath, User user, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                throw new FileNotFoundException("备份文件不存在：" + backupPath, backupPath);

            var result = RestoreBackupEx(backupPath, user, sessionId);
            if (result.Success) return result.ProtectiveBackupPath;
            throw new InvalidOperationException(result.UserMessage, result.Exception);
        }

        /// <summary>
        /// 恢复旧格式 .db 备份（仅数据库，不含附件）：校验备份 → 对当前库做保护性备份 → 恢复 → 校验/迁移 → 审计。
        /// 恢复失败时自动用保护性备份回滚；返回结构化结果。
        /// </summary>
        public RestoreResult RestoreBackupEx(string backupPath, User user, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                throw new FileNotFoundException("备份文件不存在：" + backupPath, backupPath);
            string backupName = Path.GetFileName(backupPath);
            var result = new RestoreResult { BackupPath = backupPath, IsFullBackup = false };

            // ① 恢复前校验待恢复备份是否合法（损坏/格式/版本/核心表）
            string detail;
            if (!Schema.CheckIntegrity(backupPath, out detail))
            {
                result.Success = false;
                result.ErrorMessage = "备份文件校验失败，不能恢复：" + detail;
                result.CurrentStateText = "当前数据未作任何改动。";
                result.UserMessage = "恢复失败：备份文件校验未通过，未执行恢复，当前数据未受影响。\n原因：" + detail;
                return result;
            }

            // ② 对当前数据生成保护性备份并再次校验完整性；任一步失败都不得开始恢复
            string protective;
            try
            {
                protective = CreateBackup("pre-restore", user, sessionId);
                if (!Schema.CheckIntegrity(protective, out detail))
                {
                    throw new InvalidOperationException("保护性备份完整性校验失败：" + detail);
                }
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = "恢复前生成保护性备份失败，已中止恢复：" + ex.Message;
                result.CurrentStateText = "当前数据未作任何改动（尚未开始恢复）。";
                result.UserMessage = "恢复失败：恢复前保护性备份失败，已中止恢复，当前数据未受影响。\n原因：" + ex.Message;
                result.Exception = ex;
                return result;
            }
            result.ProtectiveBackupPath = protective;

            try
            {
                if (FaultBeforeRestoreWrite != null) FaultBeforeRestoreWrite(backupPath);
                RestoreRaw(backupPath);
                if (FaultAfterRestore != null) FaultAfterRestore(backupPath);
                if (!Schema.CheckIntegrity(_db.DbPath, out detail))
                    throw new InvalidOperationException("恢复后的数据库完整性校验失败：" + detail);

                // 兼容旧版本备份：按需执行迁移（迁移前备份由 Schema.Initialize 负责）
                Schema.Initialize(_db, _paths.BackupsDir, _time.Clock, null);

                _db.Write((conn, tx) =>
                {
                    var credit = _time.CaptureForWrite(conn, tx);
                    AuditRepository.Add(conn, tx, user != null ? user.UserId : null, sessionId, "BackupRestore", "backup",
                        backupName, null,
                        "从旧格式备份恢复（仅数据库，不含附件；恢复前保护性备份：" + Path.GetFileName(protective) + "）：" + backupName,
                        null, null, null, credit);
                });
                result.Success = true;
                result.CurrentStateText = "已恢复到备份时点，完整性校验通过（仅数据库，附件库未回滚）。";
                result.UserMessage = "恢复成功：已从备份 " + backupName + " 恢复数据库并通过完整性校验。\n" +
                                     "注意：该文件为旧格式“仅数据库备份”，不包含附件；Attachments/ 中的附件文件未回滚，数据库中的附件记录可能需要人工核对。\n" +
                                     "恢复前数据已保护性备份为：" + Path.GetFileName(protective);
                return result;
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
                result.Exception = ex;
                result.RollbackAttempted = true;

                string rollbackError = null;
                try
                {
                    if (FaultBeforeRollback != null) FaultBeforeRollback(protective);
                    RestoreRaw(protective);
                    string rdetail;
                    if (!Schema.CheckIntegrity(_db.DbPath, out rdetail))
                    {
                        throw new InvalidOperationException("回滚后数据库完整性校验失败：" + rdetail);
                    }
                    result.RollbackSucceeded = true;
                }
                catch (Exception rex)
                {
                    // 绝不吞掉回滚异常：记录并完整告知用户
                    rollbackError = rex.Message;
                    result.RollbackSucceeded = false;
                    result.RollbackError = rollbackError;
                    try { LogService.Error("恢复备份回滚失败", rex); } catch { }
                }

                if (result.RollbackSucceeded)
                {
                    result.CurrentStateText = "恢复失败，已自动回滚到恢复前的数据并通过完整性校验；可继续使用。保护性备份：" + protective;
                    result.UserMessage =
                        "恢复失败：已自动回滚到恢复前的数据（完整性校验通过）。\n" +
                        "失败原因：" + ex.Message + "\n" +
                        "保护性备份：" + protective;
                }
                else
                {
                    string steps = BuildManualRecoverySteps(protective, backupPath);
                    result.CurrentStateText =
                        "回滚未完成：当前数据库可能处于不完整或不可用状态。" +
                        "（目标备份：" + backupPath + "；恢复前保护性备份：" + protective + "）";
                    result.ManualRecoverySteps = steps;
                    result.UserMessage =
                        "恢复失败，且自动回滚也失败！当前数据可能不可用，请按以下步骤手工恢复。\n" +
                        "失败原因：" + ex.Message + "\n" +
                        "回滚失败原因：" + (rollbackError ?? "未知") + "\n" +
                        "保护性备份（恢复前的数据）：" + protective + "\n" +
                        "当前数据状态：" + result.CurrentStateText + "\n" +
                        "手工恢复步骤：\n" + steps;
                }
                return result;
            }
        }

        private static string BuildManualRecoverySteps(string protectivePath, string backupPath)
        {
            return string.Join("\n", new[]
            {
                "1. 立即停止当前程序，并复制一份 FieldLog_Data 目录作为现场保留，不要继续写入；",
                "2. 打开数据目录（默认在程序同级的 FieldLog_Data 下），将 fieldlog.db、fieldlog.db-wal、fieldlog.db-shm（如存在）改名留存；",
                "3. 复制保护性备份到数据目录并改名为 fieldlog.db：" + protectivePath + " → FieldLog_Data\\fieldlog.db；",
                "4. 重新启动程序，使用恢复前的账号登录，确认任务/清单/历史/审计数据是否完整；",
                "5. 若保护性备份不可用，可再把目标备份复制为 fieldlog.db（" + backupPath + "），注意其为更早时点的数据；",
                "6. 仍无法恢复时，请保留 FieldLog_Data 目录、上述备份文件以及程序 Logs 目录一并交给管理员排查。"
            });
        }

        private void RestoreRaw(string sourceDbPath)
        {
            SQLiteConnection.ClearAllPools();
            using (var src = new SQLiteConnection("Data Source=" + sourceDbPath + ";Version=3;"))
            using (var dst = new SQLiteConnection("Data Source=" + _db.DbPath + ";Version=3;"))
            {
                src.Open();
                dst.Open();
                using (var cmd = dst.CreateCommand())
                {
                    cmd.CommandText = "PRAGMA foreign_keys = OFF;";
                    cmd.ExecuteNonQuery();
                }
                src.BackupDatabase(dst, "main", "main", -1, null, 0);
                try
                {
                    using (var cmd = dst.CreateCommand())
                    {
                        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
                        cmd.ExecuteNonQuery();
                    }
                }
                catch { }
            }
            SQLiteConnection.ClearAllPools();
        }

        private static string SanitizeLabel(string label)
        {
            if (string.IsNullOrWhiteSpace(label)) return "backup";
            var chars = label.Trim().Select(ch => (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_') ? ch : '_').ToArray();
            var s = new string(chars);
            return s.Length > 40 ? s.Substring(0, 40) : s;
        }
    }

    /// <summary>数据库附件记录与附件库文件的一致性核对结果。</summary>
    public sealed class AttachmentConsistencyReport
    {
        public int RecordCount { get; set; }
        public int FileCount { get; set; }
        public List<string> Missing { get; set; }
        public List<string> Extra { get; set; }
        public List<string> HashMismatch { get; set; }
        public string Error { get; set; }

        public bool Clean
        {
            get { return Error == null && Missing.Count == 0 && Extra.Count == 0 && HashMismatch.Count == 0; }
        }

        public string Summary
        {
            get
            {
                if (Error != null) return "附件核对异常：" + Error;
                return "附件核对：数据库记录 " + RecordCount + " 项，附件库文件 " + FileCount + " 个；缺失 " + Missing.Count +
                       "，哈希不符 " + HashMismatch.Count + "，未登记文件 " + Extra.Count + "。";
            }
        }

        public AttachmentConsistencyReport()
        {
            Missing = new List<string>();
            Extra = new List<string>();
            HashMismatch = new List<string>();
        }
    }
}
