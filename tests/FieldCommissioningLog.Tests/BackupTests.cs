using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    public static class BackupTests
    {
        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("备份/恢复：一致性备份（含 WAL 已提交数据）→ 校验 → 恢复 → 恢复前保护性备份", Backup_RestoreFlow));
            list.Add(new KeyValuePair<string, Action>("备份/恢复：非法备份文件被拒绝且不影响当前数据", Backup_InvalidFileRejected));
            list.Add(new KeyValuePair<string, Action>("导入事务：中途失败时任务/批次/条目/审计全部回滚", Import_TransactionRollback));
        }

        private static void Backup_RestoreFlow()
        {
            using (var env = new TestEnv())
            {
                var (u, sid) = env.NewUserAndLogin("备份测试", "E7001");
                string t1 = TestData.CreateTask(env, u, sid, "BK-001", "备份前任务", "V1", TestData.RowSpec("BK-1", "检查项", "", "是"));

                string backup = env.S.Backup.CreateBackup("manual", u, sid);
                AssertEx.True(File.Exists(backup), "备份文件应生成");
                AssertEx.True(backup.StartsWith(env.S.Paths.BackupsDir));
                string detail;
                AssertEx.True(Schema.CheckIntegrity(backup, out detail), "备份完整性校验失败: " + detail);

                // 备份中包含 WAL 中已提交的数据（不是复制主 db 文件）
                var backupDb = new Db(backup);
                var backupTasks = backupDb.Read(c => TaskRepository.ListAll(c, null));
                AssertEx.Equal(1, backupTasks.Count, "备份应包含 WAL 中已提交的数据");
                AssertEx.Equal("BK-001", backupTasks[0].TaskNo);

                // 备份之后新增数据
                string t2 = TestData.CreateTask(env, u, sid, "BK-002", "备份后任务", "V1", TestData.RowSpec("BK-2", "检查项", "", "是"));
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count);

                // 恢复（恢复前自动做保护性备份）
                string protective = env.S.Backup.RestoreBackup(backup, u, sid);
                AssertEx.True(File.Exists(protective), "恢复前应生成保护性备份");
                AssertEx.Contains("pre-restore", protective);
                AssertEx.Equal(1, env.S.Tasks.ListTasks().Count, "恢复后应回到备份时点");
                AssertEx.Equal("BK-001", env.S.Tasks.ListTasks()[0].TaskNo);
                AssertEx.True(Schema.CheckIntegrity(env.S.Paths.DbPath, out detail), "恢复后数据库完整性: " + detail);

                bool hasAudit = env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'BackupRestore';") == 1);
                AssertEx.True(hasAudit, "恢复后应写入 BackupRestore 审计");

                var backups = env.S.Backup.ListBackups();
                AssertEx.True(backups.Count >= 2, "备份列表应包含原备份与保护性备份");

                // 恢复后仍可正常继续写入
                string t3 = TestData.CreateTask(env, u, sid, "BK-003", "恢复后新任务", "V1", TestData.RowSpec("BK-3", "检查项", "", "是"));
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count);
                AssertEx.True(env.S.Tasks.ListTasks().Any(t => t.TaskNo == "BK-003"));
            }
        }

        private static void Backup_InvalidFileRejected()
        {
            using (var env = new TestEnv())
            {
                var (u, sid) = env.NewUserAndLogin("非法备份", "E7002");
                TestData.CreateTask(env, u, sid, "BK-101", "保留任务", "V1", TestData.RowSpec("BK-1", "检查项", "", "是"));

                string bad = Path.Combine(env.Root, "bad_backup.db");
                File.WriteAllText(bad, "this is not a sqlite database");
                AssertEx.Throws<InvalidOperationException>(() => env.S.Backup.RestoreBackup(bad, u, sid));

                AssertEx.Equal(1, env.S.Tasks.ListTasks().Count, "非法备份不得影响当前数据");
                AssertEx.Equal("BK-101", env.S.Tasks.ListTasks()[0].TaskNo);
                AssertEx.Throws<FileNotFoundException>(() => env.S.Backup.RestoreBackup(Path.Combine(env.Root, "no_such.db"), u, sid));
            }
        }

        private static void Import_TransactionRollback()
        {
            using (var env = new TestEnv())
            {
                var (u, sid) = env.NewUserAndLogin("导入回滚", "E7003");
                string xlsx = Path.Combine(env.Root, "rollback.xlsx");
                TestExcelFactory.WriteStandardTemplate(xlsx, "RB-001", "回滚测试", "V1", new[]
                {
                    new[] { "RB-1", "", "", "正常条目", "", "是", "1", "" },
                    new[] { "RB-2", "", "", "将触发失败", "", "是", "2", "" }
                });
                var preview = env.S.ExcelImport.ParseFile(xlsx);
                AssertEx.False(preview.HasBlockingErrors);
                // 人为破坏第二行：设置 null 检查编号触发 NOT NULL 约束失败（位于同一事务中）
                preview.Rows[1].CheckCode = null;

                AssertEx.Throws<Exception>(() => env.S.Import.Commit(preview, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = preview.TaskInfo }, u, sid, null));

                AssertEx.Equal(0, env.S.Tasks.ListTasks().Count, "导入失败后不得留下任务");
                AssertEx.Equal(0, env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM import_batches;")), "导入失败后不得留下导入批次");
                AssertEx.Equal(0, env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM task_items;")), "导入失败后不得留下条目");
                AssertEx.Equal(0, env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'ImportCommit';")), "导入失败后不得留下审计事件");
            }
        }
    }
}
