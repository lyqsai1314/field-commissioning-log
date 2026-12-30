using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Data
{
    public sealed class DatabaseInitResult
    {
        public bool IsNewDatabase { get; set; }
        public int PreviousVersion { get; set; }
        public int CurrentVersion { get; set; }
        public bool WalEnabled { get; set; }
        public string JournalMode { get; set; }
        public string PreMigrationBackupPath { get; set; }
    }

    /// <summary>
    /// 数据库初始化与版本迁移入口（PRAGMA user_version 管理）。
    /// 迁移前若已有数据，会先做 SQLite 一致性备份；迁移脚本在单个事务内执行。
    /// </summary>
    public static class Schema
    {
        public const int CurrentVersion = 1;
        public const string AppVersion = "1.0.0";

        public static DatabaseInitResult Initialize(Db db, string backupsDir, IClock clock, Action<string> log = null)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            bool existed = File.Exists(db.DbPath) && new FileInfo(db.DbPath).Length > 0;
            var result = new DatabaseInitResult { IsNewDatabase = !existed };

            using (var conn = db.Open())
            {
                int previous = Convert.ToInt32(Sql.Scalar(conn, null, "PRAGMA user_version;"));
                result.PreviousVersion = previous;

                if (existed && previous < CurrentVersion && previous > 0 && !string.IsNullOrEmpty(backupsDir))
                {
                    Directory.CreateDirectory(backupsDir);
                    string backupPath = Path.Combine(backupsDir,
                        "pre-migration-v" + previous + "-" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".db");
                    BackupDatabase(conn, backupPath);
                    result.PreMigrationBackupPath = backupPath;
                    if (log != null) log("迁移前备份: " + backupPath);
                }

                if (previous < CurrentVersion)
                {
                    using (var tx = conn.BeginTransaction())
                    {
                        if (previous < 1) ApplyVersion1(conn, tx, clock);
                        Sql.Exec(conn, tx, "PRAGMA user_version = " + CurrentVersion + ";");
                        tx.Commit();
                    }
                }

                // PoC 验证通过后启用 WAL（持久设置；每个连接仍然单独执行 foreign_keys=ON）
                string mode = Convert.ToString(Sql.Scalar(conn, null, "PRAGMA journal_mode=WAL;"));
                result.JournalMode = mode;
                result.WalEnabled = string.Equals(mode, "wal", StringComparison.OrdinalIgnoreCase);
                result.CurrentVersion = CurrentVersion;
                try { Sql.Exec(conn, null, "PRAGMA wal_checkpoint(TRUNCATE);"); } catch { }
            }
            return result;
        }

        /// <summary>使用 SQLite 备份 API 做一致性备份（正确处理 WAL，不盲目复制活动 db 文件）。</summary>
        public static void BackupDatabase(System.Data.SQLite.SQLiteConnection source, string destinationPath)
        {
            string dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string tempPath = destinationPath + ".tmp";
            if (File.Exists(tempPath)) File.Delete(tempPath);
            using (var dest = new System.Data.SQLite.SQLiteConnection("Data Source=" + tempPath + ";Version=3;"))
            {
                dest.Open();
                source.BackupDatabase(dest, "main", "main", -1, null, 0);
            }
            if (File.Exists(destinationPath)) File.Delete(destinationPath);
            File.Move(tempPath, destinationPath);
        }

        /// <summary>完整性校验：PRAGMA integrity_check 返回 ok 且关键表存在。</summary>
        public static bool CheckIntegrity(string dbPath, out string detail)
        {
            detail = string.Empty;
            if (!File.Exists(dbPath)) { detail = "文件不存在"; return false; }
            try
            {
                using (var conn = new System.Data.SQLite.SQLiteConnection("Data Source=" + dbPath + ";Version=3;"))
                {
                    conn.Open();
                    Sql.Exec(conn, null, "PRAGMA foreign_keys = ON;");
                    var check = Convert.ToString(Sql.Scalar(conn, null, "PRAGMA integrity_check;"));
                    if (!string.Equals(check, "ok", StringComparison.OrdinalIgnoreCase))
                    {
                        detail = "integrity_check 返回: " + check;
                        return false;
                    }
                    // 必须包含核心表
                    var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var cmd = conn.CreateCommand())
                    {
                        cmd.CommandText = "SELECT name FROM sqlite_master WHERE type='table';";
                        using (var r = cmd.ExecuteReader())
                        {
                            while (r.Read()) tables.Add(r.GetString(0));
                        }
                    }
                    foreach (var required in new[] { "schema_meta", "users", "sessions", "tasks", "import_batches", "task_items", "item_events", "item_reviews", "software_updates", "issues", "issue_logs", "attachments", "item_drafts", "audit_events", "report_exports" })
                    {
                        if (!tables.Contains(required)) { detail = "缺少核心表: " + required; return false; }
                    }
                    int version = Convert.ToInt32(Sql.Scalar(conn, null, "PRAGMA user_version;"));
                    if (version < 1 || version > CurrentVersion)
                    {
                        detail = "数据库版本不受支持: " + version;
                        return false;
                    }
                }
                detail = "ok";
                return true;
            }
            catch (Exception ex)
            {
                detail = ex.Message;
                return false;
            }
        }

        private static void ApplyVersion1(System.Data.SQLite.SQLiteConnection conn, System.Data.SQLite.SQLiteTransaction tx, IClock clock)
        {
            // 说明：task_items 不对 (task_id, check_code) 建唯一约束；主键为 UUID task_item_id。
            const string ddl = @"
CREATE TABLE IF NOT EXISTS schema_meta (
  key TEXT PRIMARY KEY,
  value TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS users (
  user_id TEXT PRIMARY KEY,
  name TEXT NOT NULL,
  employee_no TEXT NOT NULL UNIQUE,
  department TEXT NOT NULL DEFAULT '',
  position TEXT NOT NULL DEFAULT '',
  password_hash TEXT NOT NULL,
  password_salt TEXT NOT NULL,
  pbkdf2_iterations INTEGER NOT NULL,
  pbkdf2_algorithm TEXT NOT NULL,
  is_disabled INTEGER NOT NULL DEFAULT 0,
  created_at_utc TEXT NOT NULL,
  created_at_offset_min INTEGER NOT NULL,
  updated_at_utc TEXT,
  updated_at_offset_min INTEGER
);

CREATE TABLE IF NOT EXISTS sessions (
  session_id TEXT PRIMARY KEY,
  user_id TEXT NOT NULL REFERENCES users(user_id),
  login_at_utc TEXT NOT NULL,
  login_offset_min INTEGER NOT NULL,
  logout_at_utc TEXT,
  logout_offset_min INTEGER,
  lock_at_utc TEXT,
  lock_offset_min INTEGER,
  unlock_at_utc TEXT,
  unlock_offset_min INTEGER,
  end_reason TEXT
);

CREATE TABLE IF NOT EXISTS tasks (
  task_id TEXT PRIMARY KEY,
  task_no TEXT NOT NULL,
  task_name TEXT NOT NULL,
  equipment TEXT NOT NULL DEFAULT '',
  old_product_model TEXT NOT NULL DEFAULT '',
  new_product_model TEXT NOT NULL DEFAULT '',
  task_type TEXT NOT NULL DEFAULT '',
  list_version TEXT NOT NULL DEFAULT '',
  department TEXT NOT NULL DEFAULT '',
  remark TEXT NOT NULL DEFAULT '',
  created_by TEXT NOT NULL REFERENCES users(user_id),
  created_at_utc TEXT NOT NULL,
  created_at_offset_min INTEGER NOT NULL,
  updated_at_utc TEXT,
  updated_at_offset_min INTEGER,
  archive_no TEXT NOT NULL DEFAULT '',
  archived_at_utc TEXT,
  is_archived INTEGER NOT NULL DEFAULT 0
);

CREATE TABLE IF NOT EXISTS import_batches (
  batch_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  mode TEXT NOT NULL,
  source_file_name TEXT NOT NULL DEFAULT '',
  source_file_size INTEGER NOT NULL DEFAULT 0,
  source_file_sha256 TEXT NOT NULL DEFAULT '',
  operator_user_id TEXT NOT NULL REFERENCES users(user_id),
  session_id TEXT,
  created_at_utc TEXT NOT NULL,
  created_at_offset_min INTEGER NOT NULL,
  summary TEXT NOT NULL DEFAULT '',
  note TEXT NOT NULL DEFAULT '',
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_import_batches_task ON import_batches(task_id, created_at_utc);

CREATE TABLE IF NOT EXISTS task_items (
  task_item_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  check_code TEXT NOT NULL,
  post TEXT NOT NULL DEFAULT '',
  category TEXT NOT NULL DEFAULT '',
  item_name TEXT NOT NULL,
  check_standard TEXT NOT NULL DEFAULT '',
  is_required INTEGER NOT NULL DEFAULT 1,
  sort_order INTEGER NOT NULL DEFAULT 0,
  default_remark TEXT NOT NULL DEFAULT '',
  source TEXT NOT NULL DEFAULT 'Excel',
  is_active INTEGER NOT NULL DEFAULT 1,
  version INTEGER NOT NULL DEFAULT 1,
  current_status TEXT,
  last_remark TEXT NOT NULL DEFAULT '',
  last_operator_user_id TEXT,
  last_status_at_utc TEXT,
  last_status_offset_min INTEGER,
  created_by TEXT NOT NULL REFERENCES users(user_id),
  created_at_utc TEXT NOT NULL,
  created_at_offset_min INTEGER NOT NULL,
  updated_by TEXT,
  updated_at_utc TEXT,
  updated_at_offset_min INTEGER,
  import_batch_id TEXT REFERENCES import_batches(batch_id),
  voided_at_utc TEXT,
  voided_offset_min INTEGER,
  voided_by TEXT,
  void_reason TEXT NOT NULL DEFAULT ''
);
CREATE INDEX IF NOT EXISTS ix_task_items_task_active ON task_items(task_id, is_active);
CREATE INDEX IF NOT EXISTS ix_task_items_task_code ON task_items(task_id, check_code);

CREATE TABLE IF NOT EXISTS item_events (
  event_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  task_item_id TEXT NOT NULL REFERENCES task_items(task_item_id),
  event_type TEXT NOT NULL,
  old_status TEXT,
  new_status TEXT,
  old_value TEXT,
  new_value TEXT,
  remark TEXT NOT NULL DEFAULT '',
  operator_user_id TEXT NOT NULL REFERENCES users(user_id),
  session_id TEXT,
  event_at_utc TEXT NOT NULL,
  event_offset_min INTEGER NOT NULL,
  is_backfill INTEGER NOT NULL DEFAULT 0,
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_item_events_task ON item_events(task_id, event_at_utc);
CREATE INDEX IF NOT EXISTS ix_item_events_item ON item_events(task_item_id);

CREATE TABLE IF NOT EXISTS item_reviews (
  review_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  task_item_id TEXT NOT NULL REFERENCES task_items(task_item_id),
  review_result TEXT NOT NULL,
  review_remark TEXT NOT NULL DEFAULT '',
  reviewer_user_id TEXT NOT NULL REFERENCES users(user_id),
  reviewed_at_utc TEXT NOT NULL,
  reviewed_offset_min INTEGER NOT NULL,
  session_id TEXT,
  is_backfill INTEGER NOT NULL DEFAULT 0,
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_item_reviews_task ON item_reviews(task_id);
CREATE INDEX IF NOT EXISTS ix_item_reviews_item ON item_reviews(task_item_id);

CREATE TABLE IF NOT EXISTS software_updates (
  update_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  software_name TEXT NOT NULL,
  old_version TEXT NOT NULL DEFAULT '',
  new_version TEXT NOT NULL DEFAULT '',
  update_content TEXT NOT NULL DEFAULT '',
  old_product_model TEXT NOT NULL DEFAULT '',
  new_product_model TEXT NOT NULL DEFAULT '',
  install_path TEXT NOT NULL DEFAULT '',
  backup_path TEXT NOT NULL DEFAULT '',
  source_file_path TEXT NOT NULL DEFAULT '',
  source_file_name TEXT NOT NULL DEFAULT '',
  source_file_size INTEGER NOT NULL DEFAULT 0,
  source_file_sha256 TEXT NOT NULL DEFAULT '',
  operator_user_id TEXT NOT NULL REFERENCES users(user_id),
  operated_at_utc TEXT NOT NULL,
  operated_offset_min INTEGER NOT NULL,
  result TEXT NOT NULL DEFAULT '',
  remark TEXT NOT NULL DEFAULT '',
  session_id TEXT,
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_software_updates_task ON software_updates(task_id);

CREATE TABLE IF NOT EXISTS issues (
  issue_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  task_item_id TEXT REFERENCES task_items(task_item_id),
  title TEXT NOT NULL,
  description TEXT NOT NULL DEFAULT '',
  found_by TEXT NOT NULL DEFAULT '',
  found_at_utc TEXT,
  found_offset_min INTEGER,
  owner TEXT NOT NULL DEFAULT '',
  process TEXT NOT NULL DEFAULT '',
  retest_by TEXT NOT NULL DEFAULT '',
  retest_at_utc TEXT,
  retest_offset_min INTEGER,
  retest_result TEXT NOT NULL DEFAULT '',
  is_closed INTEGER NOT NULL DEFAULT 0,
  closed_at_utc TEXT,
  closed_offset_min INTEGER,
  created_by TEXT NOT NULL REFERENCES users(user_id),
  created_at_utc TEXT NOT NULL,
  created_at_offset_min INTEGER NOT NULL,
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_issues_task ON issues(task_id);

CREATE TABLE IF NOT EXISTS issue_logs (
  log_id TEXT PRIMARY KEY,
  issue_id TEXT NOT NULL REFERENCES issues(issue_id),
  action TEXT NOT NULL,
  detail TEXT NOT NULL DEFAULT '',
  operator_user_id TEXT NOT NULL REFERENCES users(user_id),
  session_id TEXT,
  at_utc TEXT NOT NULL,
  at_offset_min INTEGER NOT NULL,
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_issue_logs_issue ON issue_logs(issue_id, at_utc);

CREATE TABLE IF NOT EXISTS attachments (
  attachment_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  task_item_id TEXT REFERENCES task_items(task_item_id),
  update_id TEXT REFERENCES software_updates(update_id),
  issue_id TEXT REFERENCES issues(issue_id),
  file_name TEXT NOT NULL,
  relative_path TEXT NOT NULL,
  file_size INTEGER NOT NULL,
  file_ext TEXT NOT NULL DEFAULT '',
  sha256 TEXT NOT NULL,
  note TEXT NOT NULL DEFAULT '',
  added_by TEXT NOT NULL REFERENCES users(user_id),
  added_at_utc TEXT NOT NULL,
  added_at_offset_min INTEGER NOT NULL,
  session_id TEXT,
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_attachments_task ON attachments(task_id);

CREATE TABLE IF NOT EXISTS item_drafts (
  draft_id TEXT PRIMARY KEY,
  user_id TEXT NOT NULL REFERENCES users(user_id),
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  task_item_id TEXT,
  context TEXT NOT NULL,
  payload TEXT NOT NULL,
  updated_at_utc TEXT NOT NULL,
  updated_at_offset_min INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_item_drafts_user_task ON item_drafts(user_id, task_id);

CREATE TABLE IF NOT EXISTS audit_events (
  audit_id TEXT PRIMARY KEY,
  user_id TEXT,
  session_id TEXT,
  action TEXT NOT NULL,
  entity_type TEXT NOT NULL DEFAULT '',
  entity_id TEXT NOT NULL DEFAULT '',
  task_id TEXT,
  detail TEXT NOT NULL DEFAULT '',
  old_value TEXT,
  new_value TEXT,
  reason TEXT,
  occurred_at_utc TEXT NOT NULL,
  occurred_at_offset_min INTEGER NOT NULL,
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_audit_events_time ON audit_events(occurred_at_utc);

CREATE TABLE IF NOT EXISTS report_exports (
  export_id TEXT PRIMARY KEY,
  task_id TEXT NOT NULL REFERENCES tasks(task_id),
  archive_no TEXT NOT NULL DEFAULT '',
  file_name TEXT NOT NULL,
  relative_path TEXT NOT NULL,
  file_size INTEGER NOT NULL,
  pdf_sha256 TEXT NOT NULL,
  content_sha256 TEXT NOT NULL,
  exported_by TEXT NOT NULL REFERENCES users(user_id),
  exported_at_utc TEXT NOT NULL,
  exported_at_offset_min INTEGER NOT NULL,
  is_time_anomaly INTEGER NOT NULL DEFAULT 0
);
CREATE INDEX IF NOT EXISTS ix_report_exports_task ON report_exports(task_id);
";
            Sql.Exec(conn, tx, ddl);

            var now = clock.UtcNow;
            MetaStore.Set(conn, tx, "schema_version", CurrentVersion.ToString(CultureInfo.InvariantCulture));
            MetaStore.Set(conn, tx, "app_version", AppVersion);
            MetaStore.Set(conn, tx, "created_at_utc", TimeText.ToUtcText(now));
            MetaStore.Set(conn, tx, "last_event_utc", TimeText.ToUtcText(now));
        }
    }
}
