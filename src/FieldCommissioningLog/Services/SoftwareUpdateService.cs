using System;
using System.Collections.Generic;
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
            if (!string.IsNullOrWhiteSpace(input.OperationType) && !SoftwareUpdateOperations.IsValid(input.OperationType))
                throw new ArgumentException("操作类型无效：" + input.OperationType + "（允许：安装 / 升级 / 降级 / 回滚 / 配置变更）。");
            input.OperationType = SoftwareUpdateOperations.NormalizeOrInfer(input.OperationType, input.OldVersion, input.NewVersion);
            if (!SoftwareUpdateOperations.HasVersionChange(input.OperationType))
            {
                // 回滚 / 配置变更不涉及版本字段展示，但仍保留用户可能填写的内容，不擅自清空
            }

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

        /// <summary>
        /// §7.6 修改/补充本机共享的软件更新履历：保留完整前后值、原因、操作人与时间；
        /// 原新增记录的操作人/时间（OperatedBy/OperatedAt）保持不变。任意本地账号均可修改并留痕，不按账号隐藏。
        /// </summary>
        public bool Update(User user, string sessionId, string updateId, SoftwareUpdate input, string reason, string supplement)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (input == null) throw new ArgumentNullException(nameof(input));
            string name = (input.SoftwareName ?? string.Empty).Trim();
            if (name.Length == 0) throw new ArgumentException("软件名称不能为空。");
            string sup = (supplement ?? string.Empty).Trim();
            string rs = (reason ?? string.Empty).Trim();

            return _db.Write((conn, tx) =>
            {
                var cur = SoftwareUpdateRepository.GetById(conn, tx, updateId);
                if (cur == null) throw new InvalidOperationException("软件更新记录不存在。");

                Func<SoftwareUpdate, Dictionary<string, string>> snap = u => new Dictionary<string, string>
                {
                    { "软件名称", u.SoftwareName ?? string.Empty },
                    { "操作类型", u.OperationType ?? string.Empty },
                    { "原版本", u.OldVersion ?? string.Empty },
                    { "新版本", u.NewVersion ?? string.Empty },
                    { "更新内容", u.UpdateContent ?? string.Empty },
                    { "原产品型号", u.OldProductModel ?? string.Empty },
                    { "新产品型号", u.NewProductModel ?? string.Empty },
                    { "安装路径", u.InstallPath ?? string.Empty },
                    { "备份路径", u.BackupPath ?? string.Empty },
                    { "结果", u.Result ?? string.Empty },
                    { "备注", u.Remark ?? string.Empty }
                };
                var before = snap(cur);
                if (!string.IsNullOrWhiteSpace(input.OperationType) && !SoftwareUpdateOperations.IsValid(input.OperationType))
                    throw new ArgumentException("操作类型无效：" + input.OperationType + "（允许：安装 / 升级 / 降级 / 回滚 / 配置变更）。");
                string nextOp = SoftwareUpdateOperations.IsValid(input.OperationType)
                    ? input.OperationType.Trim()
                    : SoftwareUpdateOperations.NormalizeOrInfer(cur.OperationType, input.OldVersion, input.NewVersion);
                var next = new SoftwareUpdate
                {
                    SoftwareName = name,
                    OperationType = nextOp,
                    OldVersion = (input.OldVersion ?? string.Empty).Trim(),
                    NewVersion = (input.NewVersion ?? string.Empty).Trim(),
                    UpdateContent = (input.UpdateContent ?? string.Empty).Trim(),
                    OldProductModel = (input.OldProductModel ?? string.Empty).Trim(),
                    NewProductModel = (input.NewProductModel ?? string.Empty).Trim(),
                    InstallPath = (input.InstallPath ?? string.Empty).Trim(),
                    BackupPath = (input.BackupPath ?? string.Empty).Trim(),
                    Result = string.IsNullOrWhiteSpace(input.Result) ? "成功" : input.Result.Trim(),
                    Remark = (input.Remark ?? string.Empty).Trim()
                };
                var after = snap(next);
                var oldChanged = new Dictionary<string, string>();
                var newChanged = new Dictionary<string, string>();
                var keys = new List<string>();
                foreach (var k in before.Keys)
                {
                    if (!string.Equals(before[k], after[k], StringComparison.Ordinal))
                    {
                        keys.Add(k);
                        oldChanged[k] = before[k];
                        newChanged[k] = after[k];
                    }
                }
                if (keys.Count == 0 && sup.Length == 0) return false;

                var credit = _time.CaptureForWrite(conn, tx);
                string changeType = keys.Count > 0 ? ItemChangeTypes.Revision : ItemChangeTypes.Supplement;
                cur.SoftwareName = after["软件名称"];
                cur.OperationType = after["操作类型"];
                cur.OldVersion = after["原版本"];
                cur.NewVersion = after["新版本"];
                cur.UpdateContent = after["更新内容"];
                cur.OldProductModel = after["原产品型号"];
                cur.NewProductModel = after["新产品型号"];
                cur.InstallPath = after["安装路径"];
                cur.BackupPath = after["备份路径"];
                cur.Result = after["结果"];
                cur.Remark = after["备注"];
                cur.Version = cur.Version <= 0 ? 2 : cur.Version + 1;
                cur.UpdatedBy = user.UserId;
                cur.UpdatedAtUtc = credit.UtcText;
                cur.UpdatedOffsetMin = credit.OffsetMinutes;
                SoftwareUpdateRepository.Update(conn, tx, cur);

                var parts = new List<string>();
                if (rs.Length > 0) parts.Add(rs);
                if (sup.Length > 0) parts.Add("补充：" + sup);
                string changeRemark = string.Join("；", parts);
                SoftwareUpdateHistoryRepository.Insert(conn, tx, new SoftwareUpdateHistory
                {
                    HistoryId = Guid.NewGuid().ToString("D"),
                    UpdateId = cur.UpdateId,
                    TaskId = cur.TaskId,
                    ChangeType = changeType,
                    BeforeJson = JsonHelper.Serialize(before),
                    AfterJson = JsonHelper.Serialize(after),
                    ChangedFields = string.Join("、", keys),
                    Supplement = sup,
                    Reason = rs,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    ChangedAtUtc = credit.UtcText,
                    ChangedOffsetMin = credit.OffsetMinutes,
                    VersionAfter = cur.Version,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "SoftwareUpdateEdit", "software_update", cur.UpdateId, cur.TaskId,
                    (changeType == ItemChangeTypes.Supplement ? "补充软件更新履历 v" : "修订软件更新履历 v") + cur.Version + ": "
                    + (keys.Count > 0 ? string.Join("、", keys) : "补充说明") + "（本机共享，前后值已留档）",
                    JsonHelper.Serialize(oldChanged), JsonHelper.Serialize(newChanged), changeRemark, credit);
                return true;
            });
        }
    }
}
