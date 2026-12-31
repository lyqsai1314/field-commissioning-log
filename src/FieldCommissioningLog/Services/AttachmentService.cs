using System;
using System.IO;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    public sealed class AttachmentCheckResult
    {
        public bool Exists { get; set; }
        public bool ShaMatches { get; set; }
        public string ActualSha256 { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// 附件：JPG/PNG/TXT/LOG/CSV 拷入数据目录 Attachments/，数据库保存相对路径、文件名、大小、类型和 SHA-256。
    /// 文件缺失时返回缺失结果（不崩溃），原始记录保留。
    /// </summary>
    public sealed class AttachmentService
    {
        public static readonly string[] AllowedExtensions = { ".jpg", ".jpeg", ".png", ".txt", ".log", ".csv" };

        private readonly Db _db;
        private readonly TimeService _time;
        private readonly AppPaths _paths;

        public AttachmentService(Db db, TimeService time, AppPaths paths)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            _db = db;
            _time = time ?? new TimeService(db);
            _paths = paths;
        }

        public static bool IsAllowedExtension(string ext)
        {
            if (string.IsNullOrEmpty(ext)) return false;
            return Array.IndexOf(AllowedExtensions, ext.ToLowerInvariant()) >= 0;
        }

        public Attachment AddAttachment(User user, string sessionId, string taskId, string sourceFilePath,
            string taskItemId, string updateId, string issueId, string note)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (string.IsNullOrWhiteSpace(sourceFilePath)) throw new ArgumentException("未选择附件文件。");
            if (!File.Exists(sourceFilePath)) throw new FileNotFoundException("附件文件不存在：" + sourceFilePath, sourceFilePath);
            string ext = Path.GetExtension(sourceFilePath).ToLowerInvariant();
            if (!IsAllowedExtension(ext))
                throw new InvalidOperationException("仅支持 JPG/PNG/TXT/LOG/CSV 附件，当前文件类型：" + (ext.Length == 0 ? "(无扩展名)" : ext));

            // 与完整备份/恢复快照共用协调锁：保证数据库附件记录与附件库文件集合在快照时点一致
            lock (BackupService.AttachmentLibraryLock)
            {
                string id = Guid.NewGuid().ToString("D");
                string rel = "Attachments/" + DateTime.Now.ToString("yyyyMM") + "/" + id + "_" + SanitizeFileName(Path.GetFileName(sourceFilePath));
                string full = GetFullPath(rel);

                // 1) 计算源文件 SHA-256 并拷入集中附件库（不移动/不删除用户原文件；失败不写任何业务记录）
                string srcSha;
                try
                {
                    srcSha = Sha256Helper.ComputeFile(sourceFilePath);
                }
                catch (Exception ex)
                {
                    throw new IOException("读取附件源文件失败：" + ex.Message, ex);
                }
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(full));
                    File.Copy(sourceFilePath, full, false);
                }
                catch (Exception ex)
                {
                    throw new IOException("附件复制失败：" + ex.Message, ex);
                }

                // 2) 复制后再次计算目标副本 SHA-256 并与源文件比较；不一致拒绝登记并清理副本
                //    再写数据库（同一事务写附件记录 + 审计 + 问题日志）；失败清理已拷入文件，不留下虚假成功记录
                try
                {
                    string sha = Sha256Helper.ComputeFile(full);
                    if (!string.Equals(sha, srcSha, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("附件复制后校验失败：附件库副本与源文件 SHA-256 不一致，已拒绝登记。");
                    long size = new FileInfo(full).Length;
                    return _db.Write((conn, tx) =>
                    {
                    var credit = _time.CaptureForWrite(conn, tx);
                    var a = new Attachment
                    {
                        AttachmentId = id,
                        TaskId = taskId,
                        TaskItemId = string.IsNullOrEmpty(taskItemId) ? null : taskItemId,
                        UpdateId = string.IsNullOrEmpty(updateId) ? null : updateId,
                        IssueId = string.IsNullOrEmpty(issueId) ? null : issueId,
                        FileName = Path.GetFileName(sourceFilePath),
                        RelativePath = rel,
                        FileSize = size,
                        FileExt = ext,
                        Sha256 = sha,
                        Note = (note ?? string.Empty).Trim(),
                        AddedBy = user.UserId,
                        AddedAtUtc = credit.UtcText,
                        AddedAtOffsetMin = credit.OffsetMinutes,
                        SessionId = sessionId,
                        IsTimeAnomaly = credit.IsAnomaly
                    };
                    AttachmentRepository.Insert(conn, tx, a);

                    if (a.IssueId != null)
                    {
                        IssueLogRepository.Insert(conn, tx, new IssueLog
                        {
                            LogId = Guid.NewGuid().ToString("D"),
                            IssueId = a.IssueId,
                            Action = IssueActions.Attachment,
                            Detail = "添加附件：" + a.FileName,
                            OperatorUserId = user.UserId,
                            SessionId = sessionId,
                            AtUtc = credit.UtcText,
                            AtOffsetMin = credit.OffsetMinutes,
                            IsTimeAnomaly = credit.IsAnomaly
                        });
                    }

                    AuditRepository.Add(conn, tx, user.UserId, sessionId, "AttachmentAdd", "attachment", a.AttachmentId, taskId,
                        "添加附件：" + a.FileName + "（" + a.RelativePath + "）", null, a.Sha256, a.Note, credit);
                    return a;
                });
                }
                catch
                {
                    try { if (File.Exists(full)) File.Delete(full); } catch { }
                    throw;
                }
            }
        }

        public string GetFullPath(Attachment attachment)
        {
            if (attachment == null) return null;
            return GetFullPath(attachment.RelativePath);
        }

        public string GetFullPath(string relativePath)
        {
            string rel = (relativePath ?? string.Empty).Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(_paths.DataDir, rel);
        }

        /// <summary>检查附件是否仍存在、内容是否与记录 SHA-256 一致；缺失不抛异常。</summary>
        public AttachmentCheckResult Check(Attachment attachment)
        {
            var result = new AttachmentCheckResult();
            try
            {
                string full = GetFullPath(attachment);
                if (string.IsNullOrEmpty(full) || !File.Exists(full))
                {
                    result.Exists = false;
                    result.Error = "附件文件缺失";
                    return result;
                }
                result.Exists = true;
                result.ActualSha256 = Sha256Helper.ComputeFile(full);
                result.ShaMatches = string.Equals(result.ActualSha256, attachment.Sha256, StringComparison.OrdinalIgnoreCase);
                if (!result.ShaMatches) result.Error = "文件内容与记录的 SHA-256 不一致";
                return result;
            }
            catch (Exception ex)
            {
                result.Exists = false;
                result.Error = ex.Message;
                return result;
            }
        }

        private static string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "file";
            var invalid = Path.GetInvalidFileNameChars();
            foreach (var ch in invalid) name = name.Replace(ch, '_');
            name = name.Trim();
            if (name.Length == 0) return "file";
            if (name.Length > 80)
            {
                string ext = Path.GetExtension(name);
                name = name.Substring(0, 80 - ext.Length) + ext;
            }
            return name;
        }
    }
}
