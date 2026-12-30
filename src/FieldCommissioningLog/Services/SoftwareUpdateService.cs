using System;
using System.IO;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>软件安装/更新/回滚履历：版本、原/新型号、安装/备份路径、操作人、结果、文件 SHA-256。</summary>
    public sealed class SoftwareUpdateService
    {
        private readonly Db _db;
        private readonly TimeService _time;

        public SoftwareUpdateService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        public SoftwareUpdate Add(User user, string sessionId, string taskId, SoftwareUpdate input, string sourceFilePath)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (input == null) throw new ArgumentNullException(nameof(input));
            input.SoftwareName = (input.SoftwareName ?? string.Empty).Trim();
            if (input.SoftwareName.Length == 0) throw new ArgumentException("软件名称不能为空。");

            // 选择/拖入的文件：自动计算文件名、大小、SHA-256；路径失效时保留原始路径记录
            string path = (sourceFilePath ?? input.SourceFilePath ?? string.Empty).Trim();
            input.SourceFilePath = path;
            if (path.Length > 0)
            {
                if (File.Exists(path))
                {
                    var fi = new FileInfo(path);
                    input.SourceFileName = fi.Name;
                    input.SourceFileSize = fi.Length;
                    input.SourceFileSha256 = Sha256Helper.ComputeFile(path);
                }
                else
                {
                    input.SourceFileName = string.IsNullOrEmpty(input.SourceFileName) ? Path.GetFileName(path) : input.SourceFileName;
                }
            }

            return _db.Write((conn, tx) =>
            {
                var task = TaskRepository.GetById(conn, tx, taskId);
                if (task == null) throw new InvalidOperationException("任务不存在。");
                var credit = _time.CaptureForWrite(conn, tx);

                input.UpdateId = Guid.NewGuid().ToString("D");
                input.TaskId = taskId;
                input.OperatorUserId = user.UserId;
                input.OperatedAtUtc = credit.UtcText;
                input.OperatedOffsetMin = credit.OffsetMinutes;
                input.SessionId = sessionId;
                input.IsTimeAnomaly = credit.IsAnomaly;
                SoftwareUpdateRepository.Insert(conn, tx, input);

                AuditRepository.Add(conn, tx, user.UserId, sessionId, "SoftwareUpdateAdd", "software_update", input.UpdateId, taskId,
                    "软件更新记录: " + input.SoftwareName + " " + (input.OldVersion ?? "") + " → " + (input.NewVersion ?? ""),
                    null, input.NewVersion, null, credit);
                return input;
            });
        }
    }
}
