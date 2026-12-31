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
    /// <summary>.fclbackup 完整备份包（数据库 + 附件）格式常量与上限。</summary>
    public static class BackupFormat
    {
        public const string Extension = ".fclbackup";
        public const string FormatVersion = "1.0";
        public const string ManifestPath = "manifest.json";
        public const string IntegrityPath = "integrity.json";
        public const string DbEntryPath = "database/fieldlog.db";
        public const string AttachmentsPrefix = "attachments/";
        public const string ArchivesPrefix = "archives/";

        public const int MaxEntries = 50000;
        public const long MaxSingleEntryBytes = 512L * 1024 * 1024;
        public const long MaxTotalUncompressedBytes = 4L * 1024 * 1024 * 1024;
    }

    public sealed class BackupAttachmentEntry
    {
        /// <summary>数据目录 Attachments/ 下的相对路径（使用 / 分隔）。</summary>
        public string RelativePath { get; set; }
        public long Length { get; set; }
        public string Sha256 { get; set; }
    }

    /// <summary>manifest.json：备份 ID、时间、人员、软件/数据版本、数据库快照、附件与正式归档清单（长度 + SHA-256）。</summary>
    public sealed class BackupManifest
    {
        public string FormatVersion { get; set; }
        public string BackupId { get; set; }
        public string Label { get; set; }
        public string CreatedAtUtc { get; set; }
        public string CreatedAtText { get; set; }
        public string CreatedByUserId { get; set; }
        public string CreatedByName { get; set; }
        public string CreatedByEmployeeNo { get; set; }
        public string SoftwareName { get; set; }
        public string SoftwareVersion { get; set; }
        public int SchemaVersion { get; set; }
        public string DbEntry { get; set; }
        public long DbLength { get; set; }
        public string DbSha256 { get; set; }
        public int AttachmentCount { get; set; }
        public long AttachmentTotalBytes { get; set; }
        /// <summary>保护性备份可能记录当前已存在的附件异常；用户手动完整备份 Complete 必须为 true。</summary>
        public bool Complete { get; set; }
        public int AnomalyCount { get; set; }
        public List<string> Anomalies { get; set; }
        public List<BackupAttachmentEntry> Attachments { get; set; }
        public int ArchiveCount { get; set; }
        public long ArchiveTotalBytes { get; set; }
        public List<BackupAttachmentEntry> Archives { get; set; }

        public BackupManifest()
        {
            Anomalies = new List<string>();
            Attachments = new List<BackupAttachmentEntry>();
        }
    }

    /// <summary>integrity.json：覆盖 manifest.json、数据库快照、全部附件与正式归档文件（按路径确定性排序）。</summary>
    public sealed class BackupIntegrity
    {
        public string FormatVersion { get; set; }
        public string Algorithm { get; set; }
        public string GeneratedAtUtc { get; set; }
        public string ManifestSha256 { get; set; }
        public int FileCount { get; set; }
        public List<ArchiveFileEntry> Files { get; set; }

        public BackupIntegrity()
        {
            Files = new List<ArchiveFileEntry>();
        }
    }

    public sealed class BackupVerifyLimits
    {
        public int MaxEntries { get; set; } = BackupFormat.MaxEntries;
        public long MaxSingleEntryBytes { get; set; } = BackupFormat.MaxSingleEntryBytes;
        public long MaxTotalUncompressedBytes { get; set; } = BackupFormat.MaxTotalUncompressedBytes;
    }

    public sealed class FullBackupVerifyResult
    {
        public bool Ok { get; set; }
        public string FormatVersion { get; set; }
        public string BackupId { get; set; }
        public string CreatedAtUtc { get; set; }
        public string CreatedAtText { get; set; }
        public string CreatedByText { get; set; }
        public int SchemaVersion { get; set; }
        public int AttachmentCount { get; set; }
        public long AttachmentTotalBytes { get; set; }
        public long DbLength { get; set; }
        public string DbSha256 { get; set; }
        public long PackageSize { get; set; }
        public string PackageSha256 { get; set; }
        public BackupManifest Manifest { get; set; }
        public List<string> Problems { get; set; }

        public FullBackupVerifyResult()
        {
            Problems = new List<string>();
        }

        public string Summary
        {
            get
            {
                if (!Ok) return "完整备份校验失败：" + (Problems.Count > 0 ? Problems[0] : "未知原因");
                return "完整备份校验通过（数据库 + " + AttachmentCount + " 个附件 + " + (Manifest != null ? Manifest.ArchiveCount : 0) + " 份正式归档，数据版本 v" + SchemaVersion + "）";
            }
        }
    }

    /// <summary>
    /// .fclbackup 校验器：拒绝绝对路径 / 目录穿越 / 重复条目 / 解压炸弹 / 缺失与多余文件，
    /// 校验 manifest 与 integrity 的一致性以及数据库完整性。完全离线。
    /// </summary>
    public static class FullBackupVerifier
    {
        public static FullBackupVerifyResult Verify(string packagePath, BackupVerifyLimits limits = null)
        {
            limits = limits ?? new BackupVerifyLimits();
            var result = new FullBackupVerifyResult();
            if (string.IsNullOrWhiteSpace(packagePath) || !File.Exists(packagePath))
            {
                result.Problems.Add("备份包文件不存在");
                return result;
            }
            var fi = new FileInfo(packagePath);
            result.PackageSize = fi.Length;
            result.PackageSha256 = Sha256Helper.ComputeFile(packagePath);

            try
            {
                using (var zip = ZipFile.OpenRead(packagePath))
                {
                    var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
                    long total = 0;
                    if (zip.Entries.Count > limits.MaxEntries)
                    {
                        result.Problems.Add("备份包条目数超过上限（" + zip.Entries.Count + " > " + limits.MaxEntries + "）");
                        return result;
                    }
                    foreach (var e in zip.Entries)
                    {
                        string name = e.FullName ?? string.Empty;
                        string bad = ValidateEntryPath(name);
                        if (bad != null)
                        {
                            result.Problems.Add(bad + "：" + name);
                            return result;
                        }
                        if (name.EndsWith("/", StringComparison.Ordinal)) continue; // 目录条目
                        if (entries.ContainsKey(name))
                        {
                            result.Problems.Add("备份包存在重复条目：" + name);
                            return result;
                        }
                        if (e.Length > limits.MaxSingleEntryBytes)
                        {
                            result.Problems.Add("备份包单个条目超过大小上限：" + name);
                            return result;
                        }
                        total += e.Length;
                        if (total > limits.MaxTotalUncompressedBytes)
                        {
                            result.Problems.Add("备份包解压总大小超过上限");
                            return result;
                        }
                        entries[name] = e;
                    }

                    ZipArchiveEntry manifestEntry, integrityEntry;
                    if (!entries.TryGetValue(BackupFormat.ManifestPath, out manifestEntry) || !entries.TryGetValue(BackupFormat.IntegrityPath, out integrityEntry))
                    {
                        result.Problems.Add("备份包缺少 manifest.json 或 integrity.json（不是有效的 .fclbackup 完整备份）");
                        return result;
                    }

                    byte[] manifestBytes = ReadAll(manifestEntry);
                    byte[] integrityBytes = ReadAll(integrityEntry);
                    BackupIntegrity integrity;
                    BackupManifest manifest;
                    try
                    {
                        integrity = JsonHelper.Deserialize<BackupIntegrity>(Encoding.UTF8.GetString(integrityBytes));
                        manifest = JsonHelper.Deserialize<BackupManifest>(Encoding.UTF8.GetString(manifestBytes));
                    }
                    catch (Exception ex)
                    {
                        result.Problems.Add("备份包清单解析失败：" + ex.Message);
                        return result;
                    }
                    if (integrity == null || manifest == null || integrity.Files == null || manifest.Attachments == null)
                    {
                        result.Problems.Add("备份包清单内容为空或不完整");
                        return result;
                    }
                    if (!string.Equals(integrity.FormatVersion, BackupFormat.FormatVersion, StringComparison.Ordinal) ||
                        !string.Equals(manifest.FormatVersion, BackupFormat.FormatVersion, StringComparison.Ordinal))
                    {
                        result.Problems.Add("不支持的备份格式版本：manifest=" + (manifest.FormatVersion ?? "—") + "，integrity=" + (integrity.FormatVersion ?? "—"));
                        return result;
                    }

                    string manifestSha = Sha256Helper.ComputeBytes(manifestBytes);
                    if (!string.Equals(manifestSha, integrity.ManifestSha256, StringComparison.OrdinalIgnoreCase))
                    {
                        result.Problems.Add("manifest.json 的 SHA-256 与 integrity.json 登记不一致（清单被修改）");
                    }

                    // integrity 文件集合必须与实际条目（除 integrity.json 自身）完全一致：检测缺失与额外/注入文件
                    var listed = new Dictionary<string, ArchiveFileEntry>(StringComparer.Ordinal);
                    foreach (var f in integrity.Files)
                    {
                        if (f == null || string.IsNullOrEmpty(f.Path))
                        {
                            result.Problems.Add("integrity.json 存在空的文件登记项");
                            continue;
                        }
                        if (!listed.ContainsKey(f.Path)) listed[f.Path] = f;
                        string badPath = ValidateEntryPath(f.Path);
                        if (badPath != null) result.Problems.Add(badPath + "：" + f.Path);
                        ZipArchiveEntry ze;
                        if (!entries.TryGetValue(f.Path, out ze))
                        {
                            result.Problems.Add("备份包缺少登记文件：" + f.Path);
                            continue;
                        }
                        if (ze.Length != f.Length)
                        {
                            result.Problems.Add("文件长度不符：" + f.Path + "（登记 " + f.Length + "，实际 " + ze.Length + "）");
                            continue;
                        }
                        string actual = Sha256Helper.ComputeBytes(ReadAll(ze));
                        if (!string.Equals(actual, f.Sha256, StringComparison.OrdinalIgnoreCase))
                            result.Problems.Add("文件哈希不符（内容被修改）：" + f.Path);
                    }
                    foreach (var name in entries.Keys)
                    {
                        if (name == BackupFormat.IntegrityPath) continue;
                        if (!listed.ContainsKey(name)) result.Problems.Add("备份包存在未登记的多余文件：" + name);
                    }

                    if (!integrity.Files.Any(x => x != null && x.Path == BackupFormat.ManifestPath))
                        result.Problems.Add("integrity.json 未登记 manifest.json");
                    if (integrity.FileCount != integrity.Files.Count)
                        result.Problems.Add("integrity.json 的文件数量与登记列表不一致");

                    // manifest 与 integrity 对数据库/附件的登记必须一致
                    if (string.IsNullOrEmpty(manifest.DbEntry)) manifest.DbEntry = BackupFormat.DbEntryPath;
                    ArchiveFileEntry dbListed;
                    if (!listed.TryGetValue(manifest.DbEntry, out dbListed))
                    {
                        result.Problems.Add("备份包缺少数据库快照：" + manifest.DbEntry);
                    }
                    else
                    {
                        if (!string.Equals(dbListed.Sha256, manifest.DbSha256, StringComparison.OrdinalIgnoreCase) || dbListed.Length != manifest.DbLength)
                            result.Problems.Add("manifest 与 integrity 对数据库快照的登记不一致");
                    }
                    var attPaths = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var a in manifest.Attachments)
                    {
                        if (a == null || string.IsNullOrEmpty(a.RelativePath))
                        {
                            result.Problems.Add("manifest 存在空的附件登记项");
                            continue;
                        }
                        string entryPath = BackupFormat.AttachmentsPrefix + a.RelativePath;
                        if (!attPaths.Add(entryPath)) result.Problems.Add("manifest 存在重复附件登记：" + a.RelativePath);
                        ArchiveFileEntry ae;
                        if (!listed.TryGetValue(entryPath, out ae))
                        {
                            result.Problems.Add("manifest 登记的附件未出现在 integrity.json：" + entryPath);
                            continue;
                        }
                        if (ae.Length != a.Length || !string.Equals(ae.Sha256, a.Sha256, StringComparison.OrdinalIgnoreCase))
                            result.Problems.Add("manifest 与 integrity 对附件登记不一致：" + a.RelativePath);
                    }
                    foreach (var p in listed.Keys)
                    {
                        if (p == BackupFormat.ManifestPath || p == manifest.DbEntry) continue;
                        if (p.StartsWith(BackupFormat.AttachmentsPrefix, StringComparison.Ordinal))
                        {
                            if (!attPaths.Contains(p)) result.Problems.Add("备份包含未在 manifest 登记的附件：" + p);
                        }
                        else if (p.StartsWith(BackupFormat.ArchivesPrefix, StringComparison.Ordinal))
                        {
                            // 正式归档登记在下方与 manifest.Archives 逐项核对。
                        }
                        else if (p != BackupFormat.IntegrityPath)
                        {
                            result.Problems.Add("备份包包含未知文件：" + p);
                        }
                    }

                    var archivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var archiveList = manifest.Archives;
                    foreach (var a in (archiveList ?? new List<BackupAttachmentEntry>()))
                    {
                        if (a == null || string.IsNullOrEmpty(a.RelativePath))
                        {
                            result.Problems.Add("manifest 存在空的正式归档登记项");
                            continue;
                        }
                        if (!string.Equals(Path.GetExtension(a.RelativePath), ".fclogx", StringComparison.OrdinalIgnoreCase))
                        {
                            result.Problems.Add("正式归档文件扩展名无效：" + a.RelativePath);
                            continue;
                        }
                        string entryPath = BackupFormat.ArchivesPrefix + a.RelativePath;
                        if (!archivePaths.Add(entryPath)) result.Problems.Add("manifest 存在重复正式归档登记：" + a.RelativePath);
                        ArchiveFileEntry ae;
                        if (!listed.TryGetValue(entryPath, out ae))
                        {
                            result.Problems.Add("manifest 登记的正式归档未出现在 integrity.json：" + entryPath);
                            continue;
                        }
                        if (ae.Length != a.Length || !string.Equals(ae.Sha256, a.Sha256, StringComparison.OrdinalIgnoreCase))
                            result.Problems.Add("manifest 与 integrity 对正式归档登记不一致：" + a.RelativePath);
                    }
                    foreach (var p in listed.Keys)
                    {
                        if (p.StartsWith(BackupFormat.ArchivesPrefix, StringComparison.Ordinal) && !archivePaths.Contains(p))
                            result.Problems.Add("备份包含未在 manifest 登记的正式归档：" + p);
                    }
                    if (archiveList != null)
                    {
                        if (manifest.ArchiveCount != archiveList.Count)
                            result.Problems.Add("manifest 正式归档数量与登记列表不一致");
                        if (manifest.ArchiveTotalBytes != archiveList.Sum(x => x != null ? x.Length : 0))
                            result.Problems.Add("manifest 正式归档总大小与登记列表不一致");
                    }

                    // 数据库快照完整性校验（解压到受控临时文件，校验后立即删除）
                    ZipArchiveEntry dbEntry;
                    if (result.Problems.Count == 0 && entries.TryGetValue(manifest.DbEntry, out dbEntry))
                    {
                        string tmpDir = Path.Combine(Path.GetTempPath(), "FieldLogBackupVerify", Guid.NewGuid().ToString("N"));
                        Directory.CreateDirectory(tmpDir);
                        string tmpDb = Path.Combine(tmpDir, "fieldlog.db");
                        try
                        {
                            using (var es = dbEntry.Open())
                            using (var fs = new FileStream(tmpDb, FileMode.CreateNew, FileAccess.Write))
                            {
                                es.CopyTo(fs);
                            }
                            string detail;
                            if (!Schema.CheckIntegrity(tmpDb, out detail))
                                result.Problems.Add("备份内数据库快照校验失败：" + detail);
                            else
                            {
                                try
                                {
                                    using (var c = new System.Data.SQLite.SQLiteConnection("Data Source=" + tmpDb + ";Version=3;"))
                                    {
                                        c.Open();
                                        result.SchemaVersion = Convert.ToInt32(Sql.Scalar(c, null, "PRAGMA user_version;"));
                                    }
                                }
                                catch
                                {
                                    result.SchemaVersion = manifest.SchemaVersion;
                                }
                            }
                        }
                        finally
                        {
                            try { if (File.Exists(tmpDb)) File.Delete(tmpDb); } catch { }
                            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
                        }
                    }

                    result.FormatVersion = manifest.FormatVersion;
                    result.BackupId = manifest.BackupId;
                    result.CreatedAtUtc = manifest.CreatedAtUtc;
                    result.CreatedAtText = string.IsNullOrEmpty(manifest.CreatedAtText) ? TimeText.ToLocalDisplay(manifest.CreatedAtUtc) : manifest.CreatedAtText;
                    result.CreatedByText = string.IsNullOrEmpty(manifest.CreatedByName) ? "—" : manifest.CreatedByName + (string.IsNullOrEmpty(manifest.CreatedByEmployeeNo) ? "" : "（" + manifest.CreatedByEmployeeNo + "）");
                    result.AttachmentCount = manifest.Attachments.Count;
                    result.AttachmentTotalBytes = manifest.Attachments.Sum(x => x != null ? x.Length : 0);
                    result.DbLength = manifest.DbLength;
                    result.DbSha256 = manifest.DbSha256;
                    result.Manifest = manifest;
                    result.Ok = result.Problems.Count == 0;
                    return result;
                }
            }
            catch (Exception ex)
            {
                result.Problems.Add("读取备份包失败：" + ex.Message);
                result.Ok = false;
                return result;
            }
        }

        /// <summary>校验 ZIP 条目相对路径：禁止绝对路径、反斜杠、盘符、目录穿越、空段与控制字符。</summary>
        public static string ValidateEntryPath(string name)
        {
            if (string.IsNullOrEmpty(name)) return "条目路径为空";
            if (name.IndexOf('\\') >= 0) return "条目路径包含反斜杠";
            if (name.StartsWith("/", StringComparison.Ordinal)) return "条目路径为绝对路径";
            if (name.Length >= 2 && name[1] == ':') return "条目路径包含盘符";
            foreach (char ch in name)
            {
                if (ch < 0x20) return "条目路径包含控制字符";
            }
            string trimmed = name.EndsWith("/", StringComparison.Ordinal) ? name.Substring(0, name.Length - 1) : name;
            string[] parts = trimmed.Split('/');
            foreach (var seg in parts)
            {
                if (seg.Length == 0) return "条目路径包含空路径段";
                if (seg == "." || seg == "..") return "条目路径包含目录穿越";
            }
            return null;
        }

        private static byte[] ReadAll(ZipArchiveEntry e)
        {
            using (var s = e.Open())
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        /// <summary>校验通过后把备份包安全解压到指定暂存目录（database/fieldlog.db 与 attachments/...）。</summary>
        public static void ExtractToDirectory(string packagePath, string stageDir)
        {
            var verify = Verify(packagePath);
            if (!verify.Ok) throw new InvalidOperationException("备份包校验未通过：" + string.Join("；", verify.Problems));
            Directory.CreateDirectory(stageDir);
            string fullRoot = Path.GetFullPath(stageDir);
            using (var zip = ZipFile.OpenRead(packagePath))
            {
                foreach (var e in zip.Entries)
                {
                    if (string.IsNullOrEmpty(e.FullName) || e.FullName.EndsWith("/", StringComparison.Ordinal)) continue;
                    string bad = ValidateEntryPath(e.FullName);
                    if (bad != null) throw new InvalidOperationException(bad + "：" + e.FullName);
                    string dest = Path.GetFullPath(Path.Combine(fullRoot, e.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!dest.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("备份包条目路径越界：" + e.FullName);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest));
                    using (var es = e.Open())
                    using (var fs = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
                    {
                        es.CopyTo(fs);
                    }
                }
            }
        }
    }
}
