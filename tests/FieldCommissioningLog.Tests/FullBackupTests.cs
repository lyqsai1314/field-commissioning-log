using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    /// <summary>§13 完整备份包（.fclbackup）与 §4 软件更新操作类型 回归测试。</summary>
    public static class FullBackupTests
    {
        private const string OnePixelPngBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";

        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("完整备份：创建 .fclbackup（数据库+附件+正式归档）→ 校验通过 → 删除/新增后完整恢复 → 文件核对与审计", FullBackup_CreateAndRestore));
            list.Add(new KeyValuePair<string, Action>("完整备份：篡改/移除附件与正式归档、替换数据库、注入文件/路径穿越均被检测并拒绝恢复", FullBackup_TamperDetection));
            list.Add(new KeyValuePair<string, Action>("完整备份：新版备份归档清单为空时恢复应清空旧归档目录", FullBackup_EmptyArchiveList_ReplacesDirectory));
            list.Add(new KeyValuePair<string, Action>("完整备份：恢复后附件核对异常必须失败并回滚到恢复前状态", FullBackup_RestoredAttachmentMismatch_RollsBack));
            list.Add(new KeyValuePair<string, Action>("完整备份：恢复中途失败（附件/归档已切换 / 数据库已写入）自动回滚数据库、附件与正式归档", FullBackup_RestoreFailure_RollsBackBoth));
            list.Add(new KeyValuePair<string, Action>("完整备份：保护性备份失败中止恢复；附件缺失时创建明确失败不生成“完整备份成功”", FullBackup_AnomaliesAndProtectiveFailure));
            list.Add(new KeyValuePair<string, Action>("旧格式 .db 恢复明确提示不含附件且不回滚附件库", LegacyDbRestore_DoesNotTouchAttachments));
            list.Add(new KeyValuePair<string, Action>("软件更新：操作类型校验、条件字段、旧数据推断与报告/归档一致", SoftwareUpdate_OperationType));
        }

        private static (User u, string sid, string taskId, List<Attachment> atts) SetupWithAttachments(TestEnv env)
        {
            var r = env.NewUserAndLogin("完整备份", "E9101");
            string taskId = TestData.CreateTask(env, r.user, r.sessionId, "FB-001", "完整备份任务", "V1",
                TestData.RowSpec("FB-1", "检查项一", "标准", "是"), TestData.RowSpec("FB-2", "检查项二", "标准", "是"));
            var items = env.S.Tasks.ListItems(taskId);
            string png = Path.Combine(env.Root, "photo.png");
            File.WriteAllBytes(png, Convert.FromBase64String(OnePixelPngBase64));
            var a1 = env.S.Attachments.AddAttachment(r.user, r.sessionId, taskId, png, items[0].TaskItemId, null, null, "现场照片");
            string log = Path.Combine(env.Root, "plc.log");
            File.WriteAllText(log, "line1\nline2");
            var a2 = env.S.Attachments.AddAttachment(r.user, r.sessionId, taskId, log, null, null, null, "运行日志");
            // 源文件删除后仍应能读取附件库副本
            File.Delete(png);
            File.Delete(log);
            return (r.user, r.sessionId, taskId, new List<Attachment> { a1, a2 });
        }

        private static void FullBackup_CreateAndRestore()
        {
            using (var env = new TestEnv())
            {
                var s = SetupWithAttachments(env);
                Directory.CreateDirectory(env.S.Paths.ArchivesDir);
                string archiveRel = "FB-001_test.fclogx";
                string archiveFull = Path.Combine(env.S.Paths.ArchivesDir, archiveRel);
                byte[] archiveBytes = Encoding.UTF8.GetBytes("formal archive payload for backup regression");
                File.WriteAllBytes(archiveFull, archiveBytes);
                env.S.Db.Write((conn, tx) => ArchiveExportRepository.Insert(conn, tx, new ArchiveExportRecord
                {
                    ArchiveId = Guid.NewGuid().ToString("N"),
                    TaskId = s.taskId,
                    FileName = archiveRel,
                    RelativePath = "Archives/" + archiveRel,
                    FileSize = archiveBytes.Length,
                    ArchiveSha256 = Sha256Helper.ComputeBytes(archiveBytes),
                    FormatVersion = "1.0",
                    ManifestSha256 = "test-manifest",
                    ReportFileName = "report.pdf",
                    IntegrityOk = true,
                    SignatureStatus = "NotProvided",
                    ExportedBy = s.u.UserId,
                    ExportedAtUtc = DateTime.UtcNow.ToString("o")
                }));
                var fbc = env.S.Backup.CreateFullBackup("manual", s.u, s.sid);
                AssertEx.True(File.Exists(fbc.FilePath), "完整备份包应生成");
                AssertEx.True(fbc.FilePath.EndsWith(BackupFormat.Extension), "扩展名应为 .fclbackup");
                AssertEx.True(fbc.Complete && fbc.AnomalyCount == 0, "完整备份应无异常");
                AssertEx.Equal(2, fbc.AttachmentCount, "应包含 2 个附件");
                AssertEx.Equal(1, fbc.ArchiveCount, "创建结果应报告正式归档数量");
                AssertEx.Equal(1, env.S.Backup.ReadFullBackupManifest(fbc.FilePath).ArchiveCount, "完整备份应包含正式归档文件");
                var archiveManifest = env.S.Backup.ReadFullBackupManifest(fbc.FilePath);
                AssertEx.Equal(1, archiveManifest.Archives.Count, "manifest 必须逐项登记正式归档");
                AssertEx.Equal(archiveRel, archiveManifest.Archives[0].RelativePath, "manifest 归档相对路径应与实际文件一致");
                AssertEx.Equal(Sha256Helper.ComputeBytes(archiveBytes), archiveManifest.Archives[0].Sha256, "manifest 应登记正式归档 SHA-256");

                var verify = FullBackupVerifier.Verify(fbc.FilePath);
                AssertEx.True(verify.Ok, "完整备份包自校验应通过：" + string.Join("；", verify.Problems));
                AssertEx.Equal(2, verify.AttachmentCount);
                AssertEx.Equal(Schema.CurrentVersion, verify.SchemaVersion);

                // 备份列表能区分完整备份与旧格式仅数据库备份
                var list = env.S.Backup.ListBackups();
                AssertEx.True(list.Any(x => x.IsFullBackup && x.FileName == fbc.FileName && x.AttachmentCount == 2 && x.ArchiveCount == 1), "列表应识别完整备份、附件数与正式归档数");
                var latest = env.S.Backup.GetLatestFullBackup();
                AssertEx.True(latest != null && latest.FileName == fbc.FileName && latest.AttachmentCount == 2,
                    "GetLatestFullBackup 应返回最新完整备份及附件数量（供附件页显示备份覆盖）");

                // 备份后继续修改：新增任务 + 新增第三个附件
                string t2 = TestData.CreateTask(env, s.u, s.sid, "FB-002", "备份后新增任务", "V1", TestData.RowSpec("FB-3", "检查项", "", "是"));
                string extra = Path.Combine(env.Root, "extra.txt");
                File.WriteAllText(extra, "post backup attachment");
                var a3 = env.S.Attachments.AddAttachment(s.u, s.sid, t2, extra, null, null, null, "备份后附件");
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count);
                AssertEx.True(File.Exists(env.S.Attachments.GetFullPath(a3)), "备份后附件应存在");

                // 模拟正式归档丢失，并新增一份备份后归档。
                Directory.Delete(env.S.Paths.ArchivesDir, true);
                Directory.CreateDirectory(env.S.Paths.ArchivesDir);
                File.WriteAllText(Path.Combine(env.S.Paths.ArchivesDir, "post-backup.fclogx"), "post backup archive");

                // 删除全部附件库文件，模拟原附件被误删
                Directory.Delete(env.S.Paths.AttachmentsDir, true);
                Directory.CreateDirectory(env.S.Paths.AttachmentsDir);
                AssertEx.False(Directory.GetFiles(env.S.Paths.AttachmentsDir, "*", SearchOption.AllDirectories).Any(), "附件库已清空");

                var res = env.S.Backup.RestoreFullBackupEx(fbc.FilePath, s.u, s.sid);
                AssertEx.True(res.Success, res.UserMessage);
                AssertEx.True(res.IsFullBackup, "应为完整备份恢复");
                AssertEx.Contains("恢复成功", res.UserMessage);
                AssertEx.Contains("完整备份", res.UserMessage);
                AssertEx.Equal(1, env.S.Tasks.ListTasks().Count, "恢复后任务应回到备份时点");
                AssertEx.Equal("FB-001", env.S.Tasks.ListTasks()[0].TaskNo);
                AssertEx.Equal(2, res.RestoredAttachmentCount);
                AssertEx.Equal(1, res.RestoredArchiveCount);
                AssertEx.Contains("长度/SHA-256", res.ArchiveCheckText);
                AssertEx.True(File.Exists(archiveFull), "正式归档文件应随完整备份恢复");
                AssertEx.True(File.ReadAllBytes(archiveFull).SequenceEqual(archiveBytes), "正式归档恢复后内容应与备份时一致");
                AssertEx.False(File.Exists(Path.Combine(env.S.Paths.ArchivesDir, "post-backup.fclogx")), "备份后新增正式归档不应残留");
                AssertEx.Contains("缺失 0，哈希不符 0，未登记文件 0", res.AttachmentCheckText);
                AssertEx.True(res.ProtectiveBackupPath != null && File.Exists(res.ProtectiveBackupPath), "应保留保护性完整备份");
                AssertEx.True(res.ProtectiveBackupPath.EndsWith(BackupFormat.Extension), "保护性备份应为完整备份包");
                AssertEx.True(FullBackupVerifier.Verify(res.ProtectiveBackupPath).Ok, "保护性完整备份自身应校验通过");

                // 附件文件实体恢复且内容一致
                foreach (var a in s.atts)
                {
                    var chk = env.S.Attachments.Check(a);
                    AssertEx.True(chk.Exists, "附件应恢复：" + a.FileName);
                    AssertEx.True(chk.ShaMatches, "附件内容应一致：" + a.FileName);
                }
                AssertEx.False(File.Exists(env.S.Attachments.GetFullPath(a3)), "备份后新增的附件不应存在（回到备份时点）");
                var report = env.S.Backup.CheckAttachmentConsistency();
                AssertEx.True(report.Clean, "恢复后附件记录与文件实体应一致：" + report.Summary);
                AssertEx.Equal(2, report.RecordCount);

                bool hasAudit = env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'BackupRestore' AND detail LIKE '%完整备份%';") == 1);
                AssertEx.True(hasAudit, "应写入完整备份恢复审计");
                AssertEx.Equal(0, Directory.GetFiles(env.S.Paths.BackupsDir, "*.tmp").Length, "不得残留临时包");
                AssertEx.False(Directory.GetDirectories(env.S.Paths.DataDir).Any(d => Path.GetFileName(d).StartsWith("Attachments.old-", StringComparison.OrdinalIgnoreCase)), "成功后应清理旧附件目录");
                AssertEx.False(Directory.GetDirectories(env.S.Paths.DataDir).Any(d => Path.GetFileName(d).StartsWith("Archives.old-", StringComparison.OrdinalIgnoreCase)), "成功后应清理旧正式归档目录");
                AssertEx.False(Directory.GetDirectories(env.S.Paths.BackupsDir).Any(d => Path.GetFileName(d).StartsWith(".restore-stage-", StringComparison.OrdinalIgnoreCase)), "成功后应清理暂存目录");
            }
        }

        private static string RewritePackage(string source, string dest, Action<ZipArchive, ZipArchive> mutate)
        {
            File.Copy(source, dest, true);
            string tmp = dest + ".work";
            File.Copy(source, tmp, true);
            using (var src = ZipFile.OpenRead(tmp))
            using (var dst = ZipFile.Open(dest, ZipArchiveMode.Update))
            {
                mutate(src, dst);
            }
            File.Delete(tmp);
            return dest;
        }

        private static byte[] ReadEntry(ZipArchive a, string path)
        {
            using (var s = a.GetEntry(path).Open())
            using (var ms = new MemoryStream())
            {
                s.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static void ReplaceEntry(ZipArchive src, ZipArchive dst, string path, byte[] bytes)
        {
            dst.GetEntry(path).Delete();
            var e = dst.CreateEntry(path);
            using (var es = e.Open()) es.Write(bytes, 0, bytes.Length);
        }

        private static void FullBackup_EmptyArchiveList_ReplacesDirectory()
        {
            using (var env = new TestEnv())
            {
                var s = SetupWithAttachments(env);
                var backup = env.S.Backup.CreateFullBackup("empty-archives", s.u, s.sid);
                AssertEx.Equal(0, backup.ArchiveCount, "该备份应明确记录 0 份正式归档");

                string stale = Path.Combine(env.S.Paths.ArchivesDir, "stale-after-backup.fclogx");
                File.WriteAllText(stale, "not part of the backup");
                var restored = env.S.Backup.RestoreFullBackupEx(backup.FilePath, s.u, s.sid);
                AssertEx.True(restored.Success, restored.UserMessage);
                AssertEx.False(File.Exists(stale), "新版备份明确记录空归档清单时，应恢复为空归档目录，不能残留备份时点之后的文件");
                AssertEx.Equal(0, restored.RestoredArchiveCount);
                AssertEx.Contains("0 份归档", restored.ArchiveCheckText);
            }
        }

        private static void FullBackup_RestoredAttachmentMismatch_RollsBack()
        {
            using (var env = new TestEnv())
            {
                var s = SetupWithAttachments(env);
                var backup = env.S.Backup.CreateFullBackup("attachment-check-rollback", s.u, s.sid);
                AssertEx.True(backup.Complete, "测试前应创建完整备份");

                // 在恢复完成数据库写入后、附件一致性核对前模拟落盘文件被破坏。
                env.S.Backup.FaultAfterRestore = p =>
                {
                    File.WriteAllText(env.S.Attachments.GetFullPath(s.atts[0]), "corrupted-after-extraction");
                };
                var restored = env.S.Backup.RestoreFullBackupEx(backup.FilePath, s.u, s.sid);
                env.S.Backup.FaultAfterRestore = null;

                AssertEx.False(restored.Success, "完整备份恢复后的附件哈希不一致不得报告成功");
                AssertEx.True(restored.RollbackAttempted && restored.RollbackSucceeded,
                    "附件核对失败后应自动回滚：" + restored.UserMessage);
                AssertEx.True(env.S.Backup.CheckAttachmentConsistency().Clean,
                    "回滚后附件记录与文件实体应恢复一致");
                AssertEx.Contains("附件核对失败", restored.ErrorMessage);
            }
        }

        private static void FullBackup_TamperDetection()
        {
            using (var env = new TestEnv())
            {
                var s = SetupWithAttachments(env);
                Directory.CreateDirectory(env.S.Paths.ArchivesDir);
                File.WriteAllText(Path.Combine(env.S.Paths.ArchivesDir, "tamper-source.fclogx"), "formal archive payload");
                var fbc = env.S.Backup.CreateFullBackup("manual", s.u, s.sid);
                string attEntry = "attachments/" + BackupService.NormalizeAttachmentRel(s.atts[1].RelativePath);
                string archiveEntry = BackupFormat.ArchivesPrefix + "tamper-source.fclogx";
                string dir = Path.Combine(env.Root, "tamper");
                Directory.CreateDirectory(dir);

                // 1) 附件内容被替换
                string p1 = RewritePackage(fbc.FilePath, Path.Combine(dir, "mod_att.fclbackup"), (src, dst) =>
                {
                    var bytes = ReadEntry(src, attEntry);
                    bytes[0] = (byte)(bytes[0] ^ 0xFF);
                    ReplaceEntry(src, dst, attEntry, bytes);
                });
                var v1 = FullBackupVerifier.Verify(p1);
                AssertEx.False(v1.Ok, "篡改附件应校验失败");
                AssertEx.True(v1.Problems.Any(x => x.Contains("哈希不符")), "应指出哈希不符：" + string.Join("；", v1.Problems));

                // 2) 移除附件
                string p2 = RewritePackage(fbc.FilePath, Path.Combine(dir, "missing_att.fclbackup"), (src, dst) => dst.GetEntry(attEntry).Delete());
                var v2 = FullBackupVerifier.Verify(p2);
                AssertEx.False(v2.Ok, "移除附件应校验失败");
                AssertEx.True(v2.Problems.Any(x => x.Contains("缺少登记文件")), "应指出缺少文件");

                // 2b) 正式归档内容被替换
                string p2b = RewritePackage(fbc.FilePath, Path.Combine(dir, "mod_archive.fclogbackup"), (src, dst) =>
                {
                    var bytes = ReadEntry(src, archiveEntry);
                    bytes[0] = (byte)(bytes[0] ^ 0xFF);
                    ReplaceEntry(src, dst, archiveEntry, bytes);
                });
                var v2b = FullBackupVerifier.Verify(p2b);
                AssertEx.False(v2b.Ok, "篡改正式归档应校验失败");
                AssertEx.True(v2b.Problems.Any(x => x.Contains("哈希不符")), "应指出正式归档哈希不符");

                // 2c) 移除正式归档
                string p2c = RewritePackage(fbc.FilePath, Path.Combine(dir, "missing_archive.fclogbackup"), (src, dst) => dst.GetEntry(archiveEntry).Delete());
                var v2c = FullBackupVerifier.Verify(p2c);
                AssertEx.False(v2c.Ok, "移除正式归档应校验失败");

                // 3) 替换数据库快照
                string p3 = RewritePackage(fbc.FilePath, Path.Combine(dir, "replace_db.fclbackup"), (src, dst) =>
                {
                    var db = ReadEntry(src, BackupFormat.DbEntryPath);
                    db[db.Length / 2] = (byte)(db[db.Length / 2] ^ 0x5A);
                    ReplaceEntry(src, dst, BackupFormat.DbEntryPath, db);
                });
                var v3 = FullBackupVerifier.Verify(p3);
                AssertEx.False(v3.Ok, "替换数据库快照应校验失败");

                // 4) 注入多余文件
                string p4 = RewritePackage(fbc.FilePath, Path.Combine(dir, "extra.fclbackup"), (src, dst) =>
                {
                    var e = dst.CreateEntry("attachments/injected.txt");
                    using (var es = e.Open()) { var b = Encoding.UTF8.GetBytes("injected"); es.Write(b, 0, b.Length); }
                });
                var v4 = FullBackupVerifier.Verify(p4);
                AssertEx.False(v4.Ok, "注入多余文件应校验失败");
                AssertEx.True(v4.Problems.Any(x => x.Contains("未登记")), "应指出未登记文件");

                // 5) 路径穿越条目
                string p5 = RewritePackage(fbc.FilePath, Path.Combine(dir, "traversal.fclbackup"), (src, dst) =>
                {
                    var e = dst.CreateEntry("../evil.txt");
                    using (var es = e.Open()) { var b = Encoding.UTF8.GetBytes("x"); es.Write(b, 0, b.Length); }
                });
                var v5 = FullBackupVerifier.Verify(p5);
                AssertEx.False(v5.Ok, "路径穿越条目应校验失败");
                AssertEx.True(v5.Problems.Any(x => x.Contains("目录穿越")), "应指出目录穿越");

                // 6) 非备份包伪装扩展名
                string p6 = Path.Combine(dir, "fake.fclbackup");
                File.WriteAllText(p6, "not a zip");
                AssertEx.False(FullBackupVerifier.Verify(p6).Ok, "非 ZIP 文件应校验失败");

                // 拒绝恢复：当前数据与附件库保持原样
                int taskCount = env.S.Tasks.ListTasks().Count;
                int backupsBefore = env.S.Backup.ListBackups().Count;
                foreach (var bad in new[] { p1, p2, p2b, p2c, p3, p4, p5, p6 })
                {
                    var res = env.S.Backup.RestoreFullBackupEx(bad, s.u, s.sid);
                    AssertEx.False(res.Success, "被篡改的备份必须拒绝恢复：" + Path.GetFileName(bad));
                    AssertEx.Contains("未受影响", res.UserMessage);
                    AssertEx.True(res.ProtectiveBackupPath == null, "校验失败时不得生成保护性备份");
                }
                AssertEx.Equal(taskCount, env.S.Tasks.ListTasks().Count, "拒绝恢复后当前数据不变");
                AssertEx.Equal(backupsBefore, env.S.Backup.ListBackups().Count, "校验失败不得新增备份");
                foreach (var a in s.atts) AssertEx.True(env.S.Attachments.Check(a).Exists && env.S.Attachments.Check(a).ShaMatches);
            }
        }

        private static void FullBackup_RestoreFailure_RollsBackBoth()
        {
            using (var env = new TestEnv())
            {
                var s = SetupWithAttachments(env);
                Directory.CreateDirectory(env.S.Paths.ArchivesDir);
                string archivePath = Path.Combine(env.S.Paths.ArchivesDir, "rollback.fclogx");
                File.WriteAllText(archivePath, "archive before backup");
                var fbc = env.S.Backup.CreateFullBackup("manual", s.u, s.sid);
                File.WriteAllText(archivePath, "archive after backup");
                string currentArchiveSha = Sha256Helper.ComputeFile(archivePath);
                File.WriteAllText(Path.Combine(env.S.Paths.ArchivesDir, "added-after.fclogx"), "new archive");

                // 备份之后新增任务与附件 → 恢复前状态
                string t2 = TestData.CreateTask(env, s.u, s.sid, "FB-201", "恢复前新增", "V1", TestData.RowSpec("FB-9", "检查项", "", "是"));
                string extra = Path.Combine(env.Root, "after.txt");
                File.WriteAllText(extra, "after backup");
                var a3 = env.S.Attachments.AddAttachment(s.u, s.sid, t2, extra, null, null, null, "备份后附件");
                string a3Full = env.S.Attachments.GetFullPath(a3);
                string a3Sha = Sha256Helper.ComputeFile(a3Full);

                // ① 附件已切换、数据库尚未写入时失败 → 附件目录与数据库都回滚
                env.S.Backup.FaultDuringFullRestore = p => { throw new InvalidOperationException("模拟完整恢复中途失败：附件切换后"); };
                var r1 = env.S.Backup.RestoreFullBackupEx(fbc.FilePath, s.u, s.sid);
                env.S.Backup.FaultDuringFullRestore = null;
                AssertEx.False(r1.Success);
                AssertEx.True(r1.RollbackAttempted && r1.RollbackSucceeded, "应自动回滚成功：" + r1.UserMessage);
                AssertEx.Contains("已自动回滚", r1.UserMessage);
                AssertEx.Contains("模拟完整恢复中途失败", r1.ErrorMessage);
                AssertEx.True(r1.ProtectiveBackupPath != null && File.Exists(r1.ProtectiveBackupPath));
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count, "回滚后数据库应保持恢复前数据");
                AssertEx.True(env.S.Tasks.ListTasks().Any(t => t.TaskNo == "FB-201"));
                AssertEx.True(File.Exists(a3Full), "回滚后恢复前附件应存在");
                AssertEx.True(File.Exists(archivePath) && Sha256Helper.ComputeFile(archivePath) == currentArchiveSha,
                    "附件切换后失败时，正式归档目录应回滚到恢复前内容");
                AssertEx.True(File.Exists(Path.Combine(env.S.Paths.ArchivesDir, "added-after.fclogx")),
                    "回滚后新增正式归档应保留");
                AssertEx.Equal(a3Sha, Sha256Helper.ComputeFile(a3Full));
                foreach (var a in s.atts) AssertEx.True(env.S.Attachments.Check(a).Exists, "回滚后原附件仍存在：" + a.FileName);
                AssertEx.True(env.S.Backup.CheckAttachmentConsistency().Clean, "回滚后附件记录与文件应一致");
                AssertEx.Equal(0, env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'BackupRestore';")), "失败不得写恢复成功审计");

                // ② 数据库已写入后失败 → 数据库与附件同时回滚
                env.S.Backup.FaultAfterRestore = p => { throw new InvalidOperationException("模拟完整恢复后校验失败"); };
                var r2 = env.S.Backup.RestoreFullBackupEx(fbc.FilePath, s.u, s.sid);
                env.S.Backup.FaultAfterRestore = null;
                AssertEx.False(r2.Success);
                AssertEx.True(r2.RollbackAttempted && r2.RollbackSucceeded, "数据库写入后失败也应回滚成功：" + r2.UserMessage);
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count, "回滚后应为恢复前数据库（含 FB-201）");
                AssertEx.True(env.S.Tasks.ListTasks().Any(t => t.TaskNo == "FB-201"));
                AssertEx.True(File.Exists(a3Full) && Sha256Helper.ComputeFile(a3Full) == a3Sha, "回滚后附件应为恢复前状态");
                AssertEx.True(File.Exists(archivePath) && Sha256Helper.ComputeFile(archivePath) == currentArchiveSha,
                    "数据库写入后失败时，正式归档目录也应回滚到恢复前状态");
                foreach (var a in s.atts) AssertEx.True(env.S.Attachments.Check(a).Exists, "回滚后附件仍存在：" + a.FileName);
                string detail;
                AssertEx.True(Schema.CheckIntegrity(env.S.Paths.DbPath, out detail), "回滚后数据库完整性失败：" + detail);

                // ③ 回滚也失败（破坏保护性备份包）：不吞异常，给出保护性备份路径与手工恢复步骤
                env.S.Backup.FaultAfterRestore = p => { throw new InvalidOperationException("模拟完整恢复后失败"); };
                env.S.Backup.FaultBeforeRollback = p => { if (p.EndsWith(BackupFormat.Extension)) File.WriteAllText(p, "corrupted protective package"); };
                var r3 = env.S.Backup.RestoreFullBackupEx(fbc.FilePath, s.u, s.sid);
                env.S.Backup.FaultAfterRestore = null;
                env.S.Backup.FaultBeforeRollback = null;
                AssertEx.False(r3.Success);
                AssertEx.True(r3.RollbackAttempted);
                AssertEx.False(r3.RollbackSucceeded, "保护性备份损坏时回滚应失败");
                AssertEx.True(!string.IsNullOrEmpty(r3.RollbackError), "回滚异常不得被吞掉");
                AssertEx.Contains("回滚也失败", r3.UserMessage);
                AssertEx.Contains("手工恢复步骤", r3.UserMessage);
                AssertEx.Contains(r3.ProtectiveBackupPath, r3.ManualRecoverySteps);
                AssertEx.Contains("database/fieldlog.db", r3.ManualRecoverySteps);
                AssertEx.Contains("attachments/", r3.ManualRecoverySteps);

                // 故障排除后仍可正常恢复
                // 先把被故意破坏的现场整理回可验证状态：直接使用新保护性备份无法恢复，改为重新从原始备份包恢复
                var r4 = env.S.Backup.RestoreFullBackupEx(fbc.FilePath, s.u, s.sid);
                AssertEx.True(r4.Success, "故障排除后应能正常恢复：" + r4.UserMessage);
                AssertEx.Equal(1, env.S.Tasks.ListTasks().Count);
                AssertEx.True(env.S.Attachments.Check(s.atts[0]).Exists && env.S.Attachments.Check(s.atts[1]).Exists);
                AssertEx.False(File.Exists(a3Full), "完整恢复后回到备份时点");
            }
        }

        private static void FullBackup_AnomaliesAndProtectiveFailure()
        {
            using (var env = new TestEnv())
            {
                var s = SetupWithAttachments(env);
                var good = env.S.Backup.CreateFullBackup("manual", s.u, s.sid);

                // 附件文件被篡改：创建一个附件副本外的修改 → 严格完整备份必须显式失败，不生成包
                string attFull = env.S.Attachments.GetFullPath(s.atts[0]);
                byte[] original = File.ReadAllBytes(attFull);
                File.WriteAllBytes(attFull, new byte[] { 1, 2, 3, 4 });
                int before = env.S.Backup.ListBackups().Count;
                var ex = AssertEx.Throws<InvalidOperationException>(() => env.S.Backup.CreateFullBackup("manual", s.u, s.sid));
                AssertEx.Contains("附件库存在", ex.Message);
                AssertEx.Contains("完整备份失败", ex.Message);
                AssertEx.Equal(before, env.S.Backup.ListBackups().Count, "失败不得生成完整备份包");
                AssertEx.Equal(0, Directory.GetFiles(env.S.Paths.BackupsDir, "*.tmp").Length);

                // 移除附件文件 → 同样显式失败
                File.Delete(attFull);
                var ex2 = AssertEx.Throws<InvalidOperationException>(() => env.S.Backup.CreateFullBackup("manual", s.u, s.sid));
                AssertEx.Contains("附件文件缺失", ex2.Message);
                File.WriteAllBytes(attFull, original);
                AssertEx.True(env.S.Backup.CheckAttachmentConsistency().Clean);

                // 附件库中存在数据库未登记的文件：严格完整备份也必须拒绝，避免生成恢复后无法通过附件核对的 Complete 包。
                string orphan = Path.Combine(env.S.Paths.AttachmentsDir, "orphan-unregistered.bin");
                File.WriteAllBytes(orphan, new byte[] { 9, 8, 7 });
                int beforeOrphan = env.S.Backup.ListBackups().Count;
                var ex3 = AssertEx.Throws<InvalidOperationException>(() => env.S.Backup.CreateFullBackup("manual", s.u, s.sid));
                AssertEx.Contains("未登记文件", ex3.Message);
                AssertEx.Equal(beforeOrphan, env.S.Backup.ListBackups().Count, "未登记附件不得生成完整备份包");
                File.Delete(orphan);
                AssertEx.True(env.S.Backup.CheckAttachmentConsistency().Clean, "移除未登记文件后附件库应恢复一致");

                // 保护性备份阶段失败（磁盘满/异常）→ 中止恢复，当前数据与附件不变，无残留保护性包
                TestData.CreateTask(env, s.u, s.sid, "FB-301", "保护性失败前新增", "V1", TestData.RowSpec("FB-31", "检查项", "", "是"));
                int backupsBefore = env.S.Backup.ListBackups().Count;
                env.S.Backup.FaultDuringFullBackup = p => { throw new IOException("磁盘空间不足（模拟完整备份写入失败）"); };
                var r = env.S.Backup.RestoreFullBackupEx(good.FilePath, s.u, s.sid);
                env.S.Backup.FaultDuringFullBackup = null;
                AssertEx.False(r.Success);
                AssertEx.True(r.ProtectiveBackupPath == null, "保护性备份失败不得开始恢复");
                AssertEx.Contains("保护性完整备份失败", r.ErrorMessage);
                AssertEx.Contains("未受影响", r.UserMessage);
                AssertEx.Equal(2, env.S.Tasks.ListTasks().Count, "当前数据保持不变");
                AssertEx.Equal(backupsBefore, env.S.Backup.ListBackups().Count, "失败的保护性备份不得残留");
                foreach (var a in s.atts) AssertEx.True(env.S.Attachments.Check(a).ShaMatches, "附件未被改动");
                AssertEx.False(Directory.GetDirectories(env.S.Paths.BackupsDir).Any(d => Path.GetFileName(d).StartsWith(".restore-stage-", StringComparison.OrdinalIgnoreCase)), "中止后应清理暂存目录");
            }
        }

        private static void LegacyDbRestore_DoesNotTouchAttachments()
        {
            using (var env = new TestEnv())
            {
                var s = SetupWithAttachments(env);
                string dbBackup = env.S.Backup.CreateBackup("manual", s.u, s.sid);
                AssertEx.True(dbBackup.EndsWith(".db"));
                var info = env.S.Backup.ListBackups().First(x => x.FilePath == dbBackup);
                AssertEx.False(info.IsFullBackup);
                AssertEx.Contains("仅数据库", info.KindText);
                AssertEx.True(env.S.Backup.GetLatestFullBackup() == null, "仅旧格式数据库备份不应被识别为完整备份");

                // 先创建完整备份（此时附件库完好），再人为删除附件
                var full = env.S.Backup.CreateFullBackup("before-legacy", s.u, s.sid);
                string attFull = env.S.Attachments.GetFullPath(s.atts[0]);
                File.Delete(attFull);
                var res = env.S.Backup.RestoreBackupEx(dbBackup, s.u, s.sid);
                AssertEx.True(res.Success, res.UserMessage);
                AssertEx.False(res.IsFullBackup, "旧格式恢复标记为仅数据库");
                AssertEx.Contains("不包含附件", res.UserMessage);
                AssertEx.False(File.Exists(attFull), "旧格式恢复不得恢复/改动附件文件");

                // 完整备份可用于恢复附件
                var res2 = env.S.Backup.RestoreFullBackupEx(full.FilePath, s.u, s.sid);
                AssertEx.True(res2.Success, res2.UserMessage);
                AssertEx.True(File.Exists(attFull), "完整备份恢复应还原附件文件");
            }
        }

        private static void SoftwareUpdate_OperationType()
        {
            using (var env = new TestEnv())
            {
                var r = env.NewUserAndLogin("更新操作", "E9102");
                string taskId = TestData.CreateTask(env, r.user, r.sessionId, "OP-001", "操作类型任务", "V1",
                    TestData.RowSpec("OP-1", "检查项", "", "是"));

                // 非法操作类型被拒绝
                AssertEx.Throws<ArgumentException>(() => env.S.Updates.Add(r.user, r.sessionId, taskId, new SoftwareUpdate
                {
                    SoftwareName = "视觉软件", OperationType = "随便改改", Result = "成功"
                }, null));

                // 配置变更：显式类型，版本字段可为空
                var u1 = env.S.Updates.Add(r.user, r.sessionId, taskId, new SoftwareUpdate
                {
                    SoftwareName = "PLC 通信配置", OperationType = SoftwareUpdateOperations.ConfigChange, UpdateContent = "修改 IP 配置", Result = "成功"
                }, null);
                // 安装：仅新版本 → 推断为安装（兼容旧调用）
                var u2 = env.S.Updates.Add(r.user, r.sessionId, taskId, new SoftwareUpdate
                {
                    SoftwareName = "视觉工具", NewVersion = "2.0", Result = "成功"
                }, null);
                // 升级：显式类型
                var u3 = env.S.Updates.Add(r.user, r.sessionId, taskId, new SoftwareUpdate
                {
                    SoftwareName = "MES 客户端", OperationType = SoftwareUpdateOperations.Upgrade, OldVersion = "1.0", NewVersion = "1.1", Result = "已回滚"
                }, null);
                // 回滚
                env.S.Updates.Add(r.user, r.sessionId, taskId, new SoftwareUpdate
                {
                    SoftwareName = "驱动包", OperationType = SoftwareUpdateOperations.Rollback, OldVersion = "2.1", NewVersion = "2.0", Result = "成功"
                }, null);

                var list = env.S.Tasks.ListUpdates(taskId);
                AssertEx.Equal(4, list.Count);
                AssertEx.Equal(SoftwareUpdateOperations.ConfigChange, list.First(x => x.UpdateId == u1.UpdateId).OperationType);
                AssertEx.Equal(SoftwareUpdateOperations.Install, list.First(x => x.UpdateId == u2.UpdateId).OperationType);
                AssertEx.Equal(SoftwareUpdateOperations.Upgrade, list.First(x => x.UpdateId == u3.UpdateId).OperationType);
                AssertEx.Equal(SoftwareUpdateOperations.Rollback, list.First(x => x.SoftwareName == "驱动包").OperationType);
                AssertEx.False(SoftwareUpdateOperations.HasVersionChange(SoftwareUpdateOperations.ConfigChange));
                AssertEx.False(SoftwareUpdateOperations.HasVersionChange(SoftwareUpdateOperations.Rollback));
                AssertEx.True(SoftwareUpdateOperations.HasVersionChange(SoftwareUpdateOperations.Install));
                AssertEx.True(SoftwareUpdateOperations.HasVersionChange(SoftwareUpdateOperations.Upgrade));
                AssertEx.True(SoftwareUpdateOperations.HasVersionChange(SoftwareUpdateOperations.Downgrade));

                // 报告中带操作类型
                var preview = env.S.Reports.BuildPreview(taskId, r.user, "OP-ARC");
                var ru = preview.Data.Updates.First(x => x.SoftwareName == "MES 客户端");
                AssertEx.Equal("升级", ru.OperationText);
                AssertEx.Equal("配置变更", preview.Data.Updates.First(x => x.SoftwareName == "PLC 通信配置").OperationText);

                // §7.6 修改操作类型也进入前后值历史
                var edit = new SoftwareUpdate
                {
                    SoftwareName = "PLC 通信配置", OperationType = SoftwareUpdateOperations.Upgrade,
                    OldVersion = "1.0", NewVersion = "1.1", UpdateContent = "修改 IP 配置", Result = "成功"
                };
                AssertEx.True(env.S.Updates.Update(r.user, r.sessionId, u1.UpdateId, edit, "操作类型录入更正", ""));
                var after = env.S.Tasks.ListUpdates(taskId).First(x => x.UpdateId == u1.UpdateId);
                AssertEx.Equal(SoftwareUpdateOperations.Upgrade, after.OperationType);
                var hist = env.S.Tasks.ListUpdateHistory(taskId).Where(h => h.UpdateId == u1.UpdateId).ToList();
                AssertEx.Equal(1, hist.Count);
                AssertEx.Contains("操作类型", hist[0].ChangedFields);

                // 存档载荷包含操作类型
                var exported = env.S.Reports.Export(taskId, r.user, "OP-ARC", r.sessionId, out string pdfPath, out ReportData data);
                var ar = env.S.Archives.Export(taskId, exported, pdfPath, data, r.user, r.sessionId);
                var v = env.S.Archives.Verify(ar.FilePath);
                AssertEx.True(v.IntegrityOk, v.IntegrityText);
                AssertEx.Contains("操作类型", v.UpdatesJson);
                AssertEx.Contains("配置变更", v.UpdatesJson);
            }
        }
    }
}
