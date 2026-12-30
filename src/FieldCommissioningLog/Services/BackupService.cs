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

    /// <summary>一次恢复操作的完整结果（界面据此明确反馈成功/失败、回滚结果与手工恢复指引）。</summary>
    public sealed class RestoreResult
    {
        public bool Success { get; set; }
        public string BackupPath { get; set; }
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
    /// 本地数据备份/恢复（P0）：
    /// - 使用 SQLite BackupDatabase API 做一致性备份（正确处理 WAL，不盲目 File.Copy 活动 db）；
    /// - 备份后执行 PRAGMA integrity_check 校验；
    /// - 恢复前先校验备份文件、对当前库做保护性备份（pre-restore）并再次校验；
    /// - 恢复失败自动回滚并明确报告回滚结果；回滚失败时给出保护性备份路径、当前数据状态与手工恢复步骤（绝不吞掉回滚异常）。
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

        /// <summary>测试钩子：备份临时文件写好后、校验/改名之前调用（可抛 IOException 模拟磁盘写满）。</summary>
        public Action<string> FaultDuringBackup { get; set; }
        /// <summary>测试钩子：恢复原始数据完成后调用（可抛异常模拟恢复后的校验/迁移/审计失败）。</summary>
        public Action<string> FaultAfterRestore { get; set; }
        /// <summary>测试钩子：开始回滚之前调用，参数为保护性备份路径（可破坏该文件模拟回滚失败）。</summary>
        public Action<string> FaultBeforeRollback { get; set; }
        /// <summary>测试钩子：回滚前、写入当前库之前调用（可抛 IOException 模拟恢复阶段磁盘写满）。</summary>
        public Action<string> FaultBeforeRestoreWrite { get; set; }

        public string CreateBackup(string label, User user, string sessionId)
        {
            Directory.CreateDirectory(_paths.BackupsDir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff");
            string safeLabel = SanitizeLabel(label);
            string dest = Path.Combine(_paths.BackupsDir, "fieldlog_" + stamp + "_" + safeLabel + ".db");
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
                    Path.GetFileName(dest), null, "数据备份：" + Path.GetFileName(dest), null, null, null, credit);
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
            return (bytes / 1024.0 / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " MB";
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
        /// 恢复失败时自动用保护性备份回滚。失败时抛出 InvalidOperationException，其消息包含回滚结果；
        /// 回滚失败时还包含保护性备份路径、当前数据状态与手工恢复步骤。
        /// </summary>
        public string RestoreBackup(string backupPath, User user, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                throw new FileNotFoundException("备份文件不存在：" + backupPath, backupPath);

            var result = RestoreBackupEx(backupPath, user, sessionId);
            if (result.Success) return result.ProtectiveBackupPath;
            throw new InvalidOperationException(result.UserMessage, result.Exception);
        }

        /// <summary>
        /// 恢复备份并返回结构化结果（不抛出业务失败异常，界面据此明确提示成功/失败/回滚状态）。
        /// 仅在参数为空或备份文件不存在时抛出 FileNotFoundException。
        /// </summary>
        public RestoreResult RestoreBackupEx(string backupPath, User user, string sessionId)
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                throw new FileNotFoundException("备份文件不存在：" + backupPath, backupPath);
            string backupName = Path.GetFileName(backupPath);
            var result = new RestoreResult { BackupPath = backupPath };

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
                        Path.GetFileName(backupPath), null,
                        "恢复备份：" + Path.GetFileName(backupPath) + "（恢复前保护性备份：" + Path.GetFileName(protective) + "）",
                        null, null, null, credit);
                });
                result.Success = true;
                result.CurrentStateText = "已恢复到备份时点，完整性校验通过。";
                result.UserMessage = "恢复成功：已从备份 " + backupName + " 恢复数据并通过完整性校验。\n恢复前数据已保护性备份为：" + Path.GetFileName(protective);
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
}
