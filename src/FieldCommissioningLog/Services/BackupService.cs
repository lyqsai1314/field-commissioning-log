using System;
using System.Collections.Generic;
using System.Data.SQLite;
using System.IO;
using System.Linq;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    public sealed class BackupInfo
    {
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public long FileSize { get; set; }
        public DateTime ModifiedLocal { get; set; }
    }

    /// <summary>
    /// 本地数据备份/恢复（P0）：
    /// - 使用 SQLite BackupDatabase API 做一致性备份（正确处理 WAL，不盲目 File.Copy 活动 db）；
    /// - 备份后执行 PRAGMA integrity_check 校验；
    /// - 恢复前先校验备份文件、对当前库做保护性备份（pre-restore），失败自动回滚。
    /// </summary>
    public sealed class BackupService
    {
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

        public string CreateBackup(string label, User user, string sessionId)
        {
            Directory.CreateDirectory(_paths.BackupsDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string safeLabel = SanitizeLabel(label);
            string dest = Path.Combine(_paths.BackupsDir, "fieldlog_" + stamp + "_" + safeLabel + ".db");
            string temp = dest + ".tmp";
            if (File.Exists(temp)) File.Delete(temp);

            using (var src = _db.Open())
            using (var dst = new SQLiteConnection("Data Source=" + temp + ";Version=3;"))
            {
                dst.Open();
                src.BackupDatabase(dst, "main", "main", -1, null, 0);
            }

            string detail;
            if (!Schema.CheckIntegrity(temp, out detail))
            {
                try { File.Delete(temp); } catch { }
                throw new InvalidOperationException("备份完整性校验失败：" + detail);
            }
            File.Move(temp, dest);

            _db.Write((conn, tx) =>
            {
                var credit = _time.CaptureForWrite(conn, tx);
                AuditRepository.Add(conn, tx, user != null ? user.UserId : null, sessionId, "BackupCreate", "backup",
                    Path.GetFileName(dest), null, "数据备份：" + Path.GetFileName(dest), null, null, null, credit);
            });
            return dest;
        }

        public List<BackupInfo> ListBackups()
        {
            var list = new List<BackupInfo>();
            if (!Directory.Exists(_paths.BackupsDir)) return list;
            foreach (var f in Directory.GetFiles(_paths.BackupsDir, "*.db"))
            {
                var fi = new FileInfo(f);
                list.Add(new BackupInfo { FilePath = f, FileName = fi.Name, FileSize = fi.Length, ModifiedLocal = fi.LastWriteTime });
            }
            list.Sort((a, b) => b.ModifiedLocal.CompareTo(a.ModifiedLocal));
            return list;
        }

        /// <summary>
        /// 恢复备份：校验备份 → 对当前库做保护性备份 → 原子恢复 → 校验/迁移 → 写审计。
        /// 恢复失败时自动用保护性备份回滚。
        /// </summary>
        public string RestoreBackup(string backupPath, User user, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                throw new FileNotFoundException("备份文件不存在：" + backupPath, backupPath);

            string detail;
            if (!Schema.CheckIntegrity(backupPath, out detail))
                throw new InvalidOperationException("备份文件校验失败，不能恢复：" + detail);

            string protective = CreateBackup("pre-restore", user, sessionId);
            try
            {
                RestoreRaw(backupPath);
                if (!Schema.CheckIntegrity(_db.DbPath, out detail))
                    throw new InvalidOperationException("恢复后的数据库完整性校验失败：" + detail);

                // 兼容旧版本备份：按需执行迁移（迁移前备份由 Schema.Initialize 负责）
                Schema.Initialize(_db, _paths.BackupsDir, _time.Clock, null);

                _db.Write((conn, tx) =>
                {
                    var credit = _time.CaptureForWrite(conn, tx);
                    AuditRepository.Add(conn, tx, user != null ? user.UserId : null, sessionId, "BackupRestore", "backup",
                        Path.GetFileName(backupPath), null,
                        "恢复备份：" + Path.GetFileName(backupPath) + "（恢复前保护性备份：" + Path.GetFileName(protective) + "）",
                        null, null, null, credit);
                });
                return protective;
            }
            catch (Exception ex)
            {
                try { RestoreRaw(protective); } catch { /* 保留原始异常 */ }
                throw new InvalidOperationException("恢复失败，已尝试回滚到恢复前数据。原因：" + ex.Message, ex);
            }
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
}
