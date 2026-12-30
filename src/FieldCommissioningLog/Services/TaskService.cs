using System;
using System.Collections.Generic;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>任务与关联数据的只读查询入口。</summary>
    public sealed class TaskService
    {
        private readonly Db _db;

        public TaskService(Db db)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
        }

        public List<CommissioningTask> ListTasks()
        {
            return _db.Read(c => TaskRepository.ListAll(c, null));
        }

        public CommissioningTask GetTask(string taskId)
        {
            return _db.Read(c => TaskRepository.GetById(c, null, taskId));
        }

        public List<TaskItem> ListItems(string taskId)
        {
            return _db.Read(c => ItemRepository.ListByTask(c, null, taskId));
        }

        public List<ItemEvent> ListEvents(string taskId)
        {
            return _db.Read(c => EventRepository.ListByTask(c, null, taskId));
        }

        public List<ItemEvent> ListItemEvents(string taskItemId)
        {
            return _db.Read(c => EventRepository.ListByItem(c, null, taskItemId));
        }

        /// <summary>当前任务中指定账号本人的执行记录（按检查项索引，互不覆盖他人记录）。</summary>
        public Dictionary<string, UserItemStatus> GetUserItemStatuses(string taskId, string userId)
        {
            return _db.Read(c =>
            {
                var items = ItemRepository.ListByTask(c, null, taskId);
                var events = EventRepository.ListByTask(c, null, taskId);
                return UserStatusResolver.Latest(events, userId, items);
            });
        }

        public List<ItemChangeRecord> ListItemChanges(string taskId)
        {
            return _db.Read(c => ItemChangeRepository.ListByTask(c, null, taskId));
        }

        public List<ItemChangeRecord> ListChangesByItem(string taskItemId)
        {
            return _db.Read(c => ItemChangeRepository.ListByItem(c, null, taskItemId));
        }

        public List<ItemReview> ListReviews(string taskId)
        {
            return _db.Read(c => ReviewRepository.ListByTask(c, null, taskId));
        }

        public List<ImportBatch> ListBatches(string taskId)
        {
            return _db.Read(c => ImportBatchRepository.ListByTask(c, null, taskId));
        }

        public List<SoftwareUpdate> ListUpdates(string taskId)
        {
            return _db.Read(c => SoftwareUpdateRepository.ListByTask(c, null, taskId));
        }

        public List<SoftwareUpdateHistory> ListUpdateHistory(string taskId)
        {
            return _db.Read(c => SoftwareUpdateHistoryRepository.ListByTask(c, null, taskId));
        }

        public List<IssueRecord> ListIssues(string taskId)
        {
            return _db.Read(c => IssueRepository.ListByTask(c, null, taskId));
        }

        public List<IssueLog> ListIssueLogs(string taskId)
        {
            return _db.Read(c => IssueLogRepository.ListByTask(c, null, taskId));
        }

        public List<IssueLog> ListIssueLogsByIssue(string issueId)
        {
            return _db.Read(c => IssueLogRepository.ListByIssue(c, null, issueId));
        }

        public List<Attachment> ListAttachments(string taskId)
        {
            return _db.Read(c => AttachmentRepository.ListByTask(c, null, taskId));
        }

        public List<ReportExport> ListExports(string taskId)
        {
            return _db.Read(c => ReportExportRepository.ListByTask(c, null, taskId));
        }

        public List<ReportSignature> ListSignatures(string taskId)
        {
            return _db.Read(c => ReportSignatureRepository.ListByTask(c, null, taskId));
        }

        public List<User> ListUsers()
        {
            return _db.Read(c => UserRepository.ListAll(c, null));
        }

        public Dictionary<string, User> UserMap()
        {
            var map = new Dictionary<string, User>(StringComparer.OrdinalIgnoreCase);
            foreach (var u in ListUsers()) map[u.UserId] = u;
            return map;
        }
    }
}
