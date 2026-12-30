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
            list.Add(new KeyValuePair<string, Action>("备份/恢复：非法备份变体（空库/缺核心表/版本过高）均被拒绝，不生成保护性备份", Backup_InvalidBackupVariants));
            list.Add(new KeyValuePair<string, Action>("备份/恢复：恢复中途失败自动回滚到恢复前数据并明确反馈", Backup_RestoreFailure_RollsBack));
            list.Add(new KeyValuePair<string, Action>("备份/恢复：回滚也失败时不吞异常，给出保护性备份路径、当前数据状态与手工恢复步骤", Backup_RollbackFailure_ReportsManualSteps));
            list.Add(new KeyValuePair<string, Action>("备份/恢复：磁盘写满（备份阶段/保护性备份阶段/恢复写入阶段）均不破坏当前数据", Backup_DiskFull_Simulated));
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

        private static void Backup_InvalidBackupVariants()
        {
            using (var env = new TestEnv())
            {
                var (u, sid) = env.NewUserAndLogin("非法变体", "E7004");
                TestData.CreateTask(env, u, sid, "BK-111", "保留任务", "V1", TestData.RowSpec("BK-1", "检查项", "", "是"));
                int backupsBefore = env.S.Backup.ListBackups().Count;

                // 1) 合法 SQLite 但缺少核心表
                string empty = Path.Combine(env.Root, "empty_valid.db");
                using (var c = new System.Data.SQLite.SQLiteConnection("Data Source=" + empty + ";Version=3;"))
                {
                    c.Open();
                    using (var cmd = c.CreateCommand()) { cmd.CommandText = "CREATE TABLE t(x INTEGER); PRAGMA user_version = 1;"; cmd.ExecuteNonQuery(); }
                }
                // 2) 版本高于当前程序支持
                string good = env.S.Backup.CreateBackup("variant-source", u, sid);
                string future = Path.Combine(env.Root, "future_version.db");
                File.Copy(good, future, true);
                using (var c = new System.Data.SQLite.SQLiteConnection("Data Source=" + future + ";Version=3;"))
                {
                    c.Open();
                    using (var cmd = c.CreateCommand()) { cmd.CommandText = "PRAGMA user_version = 99;"; cmd.ExecuteNonQuery(); }
                }
                int backupsNow = env.S.Backup.ListBackups().Count;

                foreach (var bad in new[] { empty, future })
                {
                    var res = env.S.Backup.RestoreBackupEx(bad, u, sid);
                    AssertEx.False(res.Success, "非法备份应失败：" + Path.GetFileName(bad));
                    AssertEx.True(res.ErrorMessage != null && res.ErrorMessage.Contains("校验失败"), res.ErrorMessage);
                    AssertEx.True(res.ProtectiveBackupPath == null, "校验失败时不得生成保护性备份");
                    AssertEx.Contains("未受影响", res.UserMessage);
                    AssertEx.Throws<InvalidOperationException>(() => env.S.Backup.RestoreBackup(bad, u, sid));
                }
                AssertEx.Equal(backupsNow, env.S.Backup.ListBackups().Count, "校验失败不得新增备份文件");
                AssertEx.Equal(backupsBefore + 1, backupsNow, "仅 variant-source 备份一份");
                AssertEx.Equal(1, env.S.Tasks.ListTasks().Count, "当前数据不得受影响");
                AssertEx.Equal("BK-111", env.S.Tasks.ListTasks()[0].TaskNo);
            }
        }

        private static void Backup_RestoreFailure_RollsBack()
        {
            using (var env = new TestEnv())
            {
                var (u, sid) = env.NewUserAndLogin("恢复失败", "E7005");
                TestData.CreateTask(env, u, sid, "BK-201", "备份前任务", "V1", TestData.RowSpec("BK-1", "检查项", "", "是"));
                string backup = env.S.Backup.CreateBackup("manual", u, sid);
                TestData.CreateTask(env, u, sid, "BK-202", "备份后任务", "V1", TestData.RowSpec("BK-2", "检查项", "", "是"));
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count);

                env.S.Backup.FaultAfterRestore = p => { throw new InvalidOperationException("模拟恢复中途失败：校验/迁移阶段异常"); };
                var res = env.S.Backup.RestoreBackupEx(backup, u, sid);
                env.S.Backup.FaultAfterRestore = null;
                AssertEx.False(res.Success, "恢复应失败");
                AssertEx.True(res.RollbackAttempted, "应尝试回滚");
                AssertEx.True(res.RollbackSucceeded, "回滚应成功");
                AssertEx.True(res.ProtectiveBackupPath != null && File.Exists(res.ProtectiveBackupPath), "应保留保护性备份");
                AssertEx.Contains("模拟恢复中途失败", res.ErrorMessage);
                AssertEx.Contains("恢复失败", res.UserMessage);
                AssertEx.Contains("已自动回滚", res.UserMessage);
                AssertEx.Contains(Path.GetFileName(res.ProtectiveBackupPath), res.UserMessage);
                AssertEx.Contains("回滚", res.CurrentStateText);

                // 回滚后数据 = 恢复前数据（BK-201 + BK-202），且完整性通过
                var tasks = env.S.Tasks.ListTasks();
                AssertEx.Equal(2, tasks.Count, "回滚后应回到恢复前数据");
                AssertEx.True(tasks.Any(t => t.TaskNo == "BK-201") && tasks.Any(t => t.TaskNo == "BK-202"));
                string detail;
                AssertEx.True(Schema.CheckIntegrity(env.S.Paths.DbPath, out detail), "回滚后完整性校验: " + detail);
                AssertEx.Equal(0, env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'BackupRestore';")), "失败不得写恢复成功审计");

                // 旧接口同样以异常形式明确报告失败与回滚信息
                env.S.Backup.FaultAfterRestore = p => { throw new InvalidOperationException("模拟第二次失败"); };
                bool threw = false;
                try { env.S.Backup.RestoreBackup(backup, u, sid); }
                catch (InvalidOperationException ex) { threw = ex.Message.Contains("恢复失败") && ex.Message.Contains("已自动回滚"); }
                env.S.Backup.FaultAfterRestore = null;
                AssertEx.True(threw, "RestoreBackup 失败时应抛出包含回滚结果的异常");
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count, "第二次失败同样回滚");

                // 故障排除后可正常恢复
                var ok = env.S.Backup.RestoreBackupEx(backup, u, sid);
                AssertEx.True(ok.Success, ok.UserMessage);
                AssertEx.Contains("恢复成功", ok.UserMessage);
                AssertEx.Equal(1, env.S.Tasks.ListTasks().Count);
                AssertEx.Equal("BK-201", env.S.Tasks.ListTasks()[0].TaskNo);
            }
        }

        private static void Backup_RollbackFailure_ReportsManualSteps()
        {
            using (var env = new TestEnv())
            {
                var (u, sid) = env.NewUserAndLogin("回滚失败", "E7006");
                TestData.CreateTask(env, u, sid, "BK-301", "备份前任务", "V1", TestData.RowSpec("BK-1", "检查项", "", "是"));
                string backup = env.S.Backup.CreateBackup("manual", u, sid);
                TestData.CreateTask(env, u, sid, "BK-302", "备份后任务", "V1", TestData.RowSpec("BK-2", "检查项", "", "是"));

                string protective = null;
                env.S.Backup.FaultAfterRestore = p => { throw new InvalidOperationException("模拟恢复中途失败"); };
                // 在回滚开始前破坏保护性备份文件 → 回滚真实失败（打开损坏数据库异常），而不是被吞掉
                env.S.Backup.FaultBeforeRollback = p =>
                {
                    protective = p;
                    File.WriteAllText(p, "corrupted protective backup");
                };
                var res = env.S.Backup.RestoreBackupEx(backup, u, sid);
                env.S.Backup.FaultAfterRestore = null;
                env.S.Backup.FaultBeforeRollback = null;

                AssertEx.False(res.Success);
                AssertEx.True(res.RollbackAttempted);
                AssertEx.False(res.RollbackSucceeded, "保护性备份损坏时回滚应失败");
                AssertEx.True(res.ProtectiveBackupPath != null && res.ProtectiveBackupPath == protective);
                AssertEx.True(!string.IsNullOrEmpty(res.RollbackError), "回滚异常信息不得被吞掉");
                AssertEx.Contains("回滚失败原因", res.UserMessage);
                AssertEx.Contains(res.RollbackError, res.UserMessage);
                AssertEx.Contains(res.ProtectiveBackupPath, res.UserMessage);
                AssertEx.Contains("回滚未完成", res.CurrentStateText);
                AssertEx.Contains("当前数据状态", res.UserMessage);
                AssertEx.Contains("手工恢复步骤", res.UserMessage);
                AssertEx.Contains("fieldlog.db", res.ManualRecoverySteps);
                AssertEx.Contains(res.ProtectiveBackupPath, res.ManualRecoverySteps);
                AssertEx.Contains(backup, res.ManualRecoverySteps);
                AssertEx.True(res.Exception is InvalidOperationException, "原始失败异常应保留");

                // 旧接口抛出的异常同样包含保护性备份路径、当前数据状态与手工恢复步骤
                env.S.Backup.FaultAfterRestore = p => { throw new InvalidOperationException("模拟恢复中途失败 2"); };
                env.S.Backup.FaultBeforeRollback = p => File.WriteAllText(p, "corrupted protective backup");
                string thrown = null;
                try { env.S.Backup.RestoreBackup(backup, u, sid); }
                catch (InvalidOperationException ex) { thrown = ex.Message; }
                env.S.Backup.FaultAfterRestore = null;
                env.S.Backup.FaultBeforeRollback = null;
                AssertEx.True(thrown != null, "回滚失败必须抛出异常");
                AssertEx.Contains("回滚也失败", thrown);
                AssertEx.Contains("手工恢复步骤", thrown);
                AssertEx.Contains("保护性备份", thrown);
            }
        }

        private static void Backup_DiskFull_Simulated()
        {
            using (var env = new TestEnv())
            {
                var (u, sid) = env.NewUserAndLogin("磁盘满", "E7007");
                TestData.CreateTask(env, u, sid, "BK-401", "保留任务", "V1", TestData.RowSpec("BK-1", "检查项", "", "是"));
                string backup = env.S.Backup.CreateBackup("manual", u, sid);
                TestData.CreateTask(env, u, sid, "BK-402", "备份后任务", "V1", TestData.RowSpec("BK-2", "检查项", "", "是"));

                // ① 手动备份阶段写满：清理临时文件，不写入审计，现有数据不受影响
                env.S.Backup.FaultDuringBackup = p => { throw new IOException("磁盘空间不足（模拟 ERROR_DISK_FULL）", unchecked((int)0x80070070)); };
                AssertEx.Throws<IOException>(() => env.S.Backup.CreateBackup("diskfull", u, sid));
                env.S.Backup.FaultDuringBackup = null;
                AssertEx.Equal(0, Directory.GetFiles(env.S.Paths.BackupsDir, "*.tmp").Length, "失败后不得残留 .tmp 备份");
                AssertEx.Equal(1, env.S.Backup.ListBackups().Count, "失败不得生成备份文件");
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count);
                AssertEx.Equal(0, env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'BackupCreate' AND detail LIKE '%diskfull%';")), "失败不得写备份审计");

                // ② 恢复前保护性备份阶段写满：中止恢复，当前数据不变，不产生保护性备份
                env.S.Backup.FaultDuringBackup = p => { throw new IOException("磁盘空间不足（模拟 ERROR_DISK_FULL）", unchecked((int)0x80070070)); };
                var r2 = env.S.Backup.RestoreBackupEx(backup, u, sid);
                env.S.Backup.FaultDuringBackup = null;
                AssertEx.False(r2.Success);
                AssertEx.True(r2.ProtectiveBackupPath == null, "保护性备份失败时不得开始恢复");
                AssertEx.Contains("保护性备份失败", r2.ErrorMessage);
                AssertEx.Contains("未受影响", r2.UserMessage);
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count, "中止恢复后当前数据保持不变");
                AssertEx.Equal(1, env.S.Backup.ListBackups().Count, "失败的保护性备份不得残留文件");
                AssertEx.Equal(0, Directory.GetFiles(env.S.Paths.BackupsDir, "*.tmp").Length);

                // ③ 恢复写入阶段磁盘满：自动回滚到恢复前数据
                env.S.Backup.FaultBeforeRestoreWrite = p => { throw new IOException("磁盘空间不足（模拟 ERROR_DISK_FULL）", unchecked((int)0x80070070)); };
                var r3 = env.S.Backup.RestoreBackupEx(backup, u, sid);
                env.S.Backup.FaultBeforeRestoreWrite = null;
                AssertEx.False(r3.Success);
                AssertEx.True(r3.RollbackAttempted && r3.RollbackSucceeded, "恢复写入失败后应回滚成功");
                AssertEx.Contains("已自动回滚", r3.UserMessage);
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count, "回滚后应为恢复前数据（BK-401 + BK-402）");
                string detail;
                AssertEx.True(Schema.CheckIntegrity(env.S.Paths.DbPath, out detail), "回滚后完整性: " + detail);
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
