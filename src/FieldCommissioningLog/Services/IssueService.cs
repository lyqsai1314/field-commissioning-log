using System;
using System.Collections.Generic;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// 问题整改闭环：发现 → 处理 → 附件 → 复测 → 关闭。
    /// 每一步写入 issue_logs（时间/操作人/会话/时间异常标记）与 audit_events。
    /// </summary>
    public sealed class IssueService
    {
        private readonly Db _db;
        private readonly TimeService _time;

        public IssueService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        public IssueRecord CreateIssue(User user, string sessionId, string taskId, string taskItemId, string title, string description, string owner)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            title = (title ?? string.Empty).Trim();
            if (title.Length == 0) throw new ArgumentException("问题标题不能为空。");

            return _db.Write((conn, tx) =>
            {
                var task = TaskRepository.GetById(conn, tx, taskId);
                if (task == null) throw new InvalidOperationException("任务不存在。");
                if (!string.IsNullOrEmpty(taskItemId))
                {
                    var item = ItemRepository.GetById(conn, tx, taskItemId);
                    if (item == null || !string.Equals(item.TaskId, taskId, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("关联的检查条目不存在于当前任务。");
                }
                var credit = _time.CaptureForWrite(conn, tx);
                var issue = new IssueRecord
                {
                    IssueId = Guid.NewGuid().ToString("D"),
                    TaskId = taskId,
                    TaskItemId = string.IsNullOrEmpty(taskItemId) ? null : taskItemId,
                    Title = title,
                    Description = (description ?? string.Empty).Trim(),
                    FoundBy = user.Name,
                    FoundAtUtc = credit.UtcText,
                    FoundOffsetMin = credit.OffsetMinutes,
                    Owner = (owner ?? string.Empty).Trim(),
                    Process = string.Empty,
                    RetestBy = string.Empty,
                    RetestResult = string.Empty,
                    IsClosed = false,
                    CreatedBy = user.UserId,
                    CreatedAtUtc = credit.UtcText,
                    CreatedAtOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                };
                IssueRepository.Insert(conn, tx, issue);
                IssueLogRepository.Insert(conn, tx, new IssueLog
                {
                    LogId = Guid.NewGuid().ToString("D"),
                    IssueId = issue.IssueId,
                    Action = IssueActions.Found,
                    Detail = issue.Description.Length > 0 ? issue.Description : issue.Title,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    AtUtc = credit.UtcText,
                    AtOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "IssueCreate", "issue", issue.IssueId, taskId,
                    "登记问题: " + issue.Title, null, null, null, credit);
                return issue;
            });
        }

        public void AddProcess(User user, string sessionId, string issueId, string detail)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            detail = (detail ?? string.Empty).Trim();
            if (detail.Length == 0) throw new ArgumentException("请填写处理过程说明。");
            _db.Write((conn, tx) =>
            {
                var issue = IssueRepository.GetById(conn, tx, issueId);
                if (issue == null) throw new InvalidOperationException("问题不存在。");
                if (issue.IsClosed) throw new InvalidOperationException("问题已关闭，不能继续记录处理。");
                var credit = _time.CaptureForWrite(conn, tx);
                string newProcess = issue.Process.Length == 0 ? detail : issue.Process + Environment.NewLine + detail;
                IssueRepository.UpdateProcess(conn, tx, issueId, newProcess);
                IssueLogRepository.Insert(conn, tx, new IssueLog
                {
                    LogId = Guid.NewGuid().ToString("D"),
                    IssueId = issueId,
                    Action = IssueActions.Process,
                    Detail = detail,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    AtUtc = credit.UtcText,
                    AtOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "IssueProcess", "issue", issueId, issue.TaskId,
                    "问题处理: " + detail, null, null, null, credit);
            });
        }

        public void AddRetest(User user, string sessionId, string issueId, string retestBy, string result, string detail)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            result = (result ?? string.Empty).Trim();
            if (result.Length == 0) throw new ArgumentException("请填写复测结果。");
            retestBy = string.IsNullOrWhiteSpace(retestBy) ? user.Name : retestBy.Trim();

            _db.Write((conn, tx) =>
            {
                var issue = IssueRepository.GetById(conn, tx, issueId);
                if (issue == null) throw new InvalidOperationException("问题不存在。");
                if (issue.IsClosed) throw new InvalidOperationException("问题已关闭，不能继续复测。");
                var credit = _time.CaptureForWrite(conn, tx);
                IssueRepository.UpdateRetest(conn, tx, issueId, retestBy, credit.UtcText, credit.OffsetMinutes, result);
                IssueLogRepository.Insert(conn, tx, new IssueLog
                {
                    LogId = Guid.NewGuid().ToString("D"),
                    IssueId = issueId,
                    Action = IssueActions.Retest,
                    Detail = "复测人: " + retestBy + "；复测结果: " + result + (string.IsNullOrWhiteSpace(detail) ? "" : "；" + detail.Trim()),
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    AtUtc = credit.UtcText,
                    AtOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "IssueRetest", "issue", issueId, issue.TaskId,
                    "问题复测: " + result, null, result, null, credit);
            });
        }

        public void CloseIssue(User user, string sessionId, string issueId, string detail)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            _db.Write((conn, tx) =>
            {
                var issue = IssueRepository.GetById(conn, tx, issueId);
                if (issue == null) throw new InvalidOperationException("问题不存在。");
                if (issue.IsClosed) throw new InvalidOperationException("问题已经关闭。");
                var credit = _time.CaptureForWrite(conn, tx);
                IssueRepository.Close(conn, tx, issueId, credit.UtcText, credit.OffsetMinutes);
                IssueLogRepository.Insert(conn, tx, new IssueLog
                {
                    LogId = Guid.NewGuid().ToString("D"),
                    IssueId = issueId,
                    Action = IssueActions.Close,
                    Detail = string.IsNullOrWhiteSpace(detail) ? "问题关闭" : detail.Trim(),
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    AtUtc = credit.UtcText,
                    AtOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "IssueClose", "issue", issueId, issue.TaskId,
                    "问题关闭: " + issue.Title, null, null, detail, credit);
            });
        }

        public List<IssueLog> ListLogs(string issueId)
        {
            return _db.Read(c => IssueLogRepository.ListByIssue(c, null, issueId));
        }
    }
}
