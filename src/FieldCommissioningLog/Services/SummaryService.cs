using System;
using System.Collections.Generic;
using System.Linq;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>单个“检测大类”的执行汇总行。</summary>
    public sealed class CategorySummaryRow
    {
        public string Category { get; set; }
        public int Total { get; set; }
        public int DefaultCheck { get; set; }
        public int DefaultRequired { get; set; }
        public int Completed { get; set; }
        public int NotCompleted { get; set; }
        public int Abnormal { get; set; }
        public int NotApplicable { get; set; }
        public int Unrecorded { get; set; }
    }

    /// <summary>
    /// 现场执行汇总（任务概览 + 按检测大类统计）。
    /// 清单/标准/默认规则是任务共享内容；状态与备注按账号独立，汇总只统计指定账号本人的执行记录。
    /// 界面与 XLSX 共用同一份计算结果，口径一致。
    /// </summary>
    public sealed class ExecutionSummary
    {
        public CommissioningTask Task { get; set; }
        public string ScopeUserId { get; set; }
        public int ActiveCount { get; set; }
        public int VoidedCount { get; set; }
        public int DefaultCheckCount { get; set; }
        public int DefaultRequiredCount { get; set; }
        public int Completed { get; set; }
        public int NotCompleted { get; set; }
        public int Abnormal { get; set; }
        public int NotApplicable { get; set; }
        public int Unrecorded { get; set; }
        public int IssueTotal { get; set; }
        public int IssueOpen { get; set; }
        public int UpdateCount { get; set; }
        public int AttachmentCount { get; set; }
        public List<CategorySummaryRow> Categories { get; set; }
        public DateTime GeneratedAtUtc { get; set; }

        public ExecutionSummary()
        {
            Categories = new List<CategorySummaryRow>();
        }
    }

    /// <summary>
    /// 统一统计口径：检查项数量按当前任务有效条目；完成/未完成/异常/不适用/未记录按 userId 本人的执行记录统计；
    /// 已撤销条目不计入当前执行统计（单独计数提示）；“未记录”“不适用”单独计数，不输出无分母说明的单一完成率。
    /// </summary>
    public static class SummaryCalculator
    {
        public const string Uncategorized = "未分类";

        public static ExecutionSummary Build(Db db, string taskId, string userId, DateTime generatedAtUtc)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            return db.Read(conn =>
            {
                var task = TaskRepository.GetById(conn, null, taskId);
                if (task == null) throw new InvalidOperationException("任务不存在。");
                var items = ItemRepository.ListByTask(conn, null, taskId);
                var events = EventRepository.ListByTask(conn, null, taskId);
                var issues = IssueRepository.ListByTask(conn, null, taskId);
                var updates = SoftwareUpdateRepository.ListByTask(conn, null, taskId);
                var attachments = AttachmentRepository.ListByTask(conn, null, taskId);
                var itemChanges = ItemChangeRepository.ListByTask(conn, null, taskId);
                // 内容两层模型：统计分组（检测大类等）按该账号的有效内容（来源 + 本人修订），执行状态仍按本人记录
                var effectiveItems = ItemContentResolver.ResolveAll(items, itemChanges, userId);
                items = items.Select(i => effectiveItems[i.TaskItemId]).ToList();

                // 只取当前账号本人的执行记录：任何人的提交都不会影响他人的状态与备注
                var myStatuses = UserStatusResolver.Latest(events, userId, items);
                Func<TaskItem, string> myStatus = it =>
                {
                    UserItemStatus st;
                    return myStatuses.TryGetValue(it.TaskItemId, out st) ? st.Status : null;
                };

                var active = items.Where(i => i.IsActive).ToList();
                var s = new ExecutionSummary
                {
                    Task = task,
                    ScopeUserId = userId,
                    GeneratedAtUtc = generatedAtUtc,
                    ActiveCount = active.Count,
                    VoidedCount = items.Count - active.Count,
                    DefaultCheckCount = active.Count(i => i.DefaultCheck == true),
                    DefaultRequiredCount = active.Count(i => i.DefaultRequired == true),
                    Completed = active.Count(i => myStatus(i) == ItemStatus.Completed),
                    NotCompleted = active.Count(i => myStatus(i) == ItemStatus.NotCompleted),
                    Abnormal = active.Count(i => myStatus(i) == ItemStatus.Abnormal),
                    NotApplicable = active.Count(i => myStatus(i) == ItemStatus.NotApplicable),
                    Unrecorded = active.Count(i => string.IsNullOrEmpty(myStatus(i))),
                    IssueTotal = issues.Count,
                    IssueOpen = issues.Count(i => !i.IsClosed),
                    UpdateCount = updates.Count,
                    AttachmentCount = attachments.Count
                };

                var groups = new Dictionary<string, CategorySummaryRow>(StringComparer.OrdinalIgnoreCase);
                var order = new List<string>();
                foreach (var it in active)
                {
                    string cat = string.IsNullOrWhiteSpace(it.Category) ? Uncategorized : it.Category.Trim();
                    CategorySummaryRow row;
                    if (!groups.TryGetValue(cat, out row))
                    {
                        row = new CategorySummaryRow { Category = cat };
                        groups[cat] = row;
                        order.Add(cat);
                    }
                    row.Total++;
                    if (it.DefaultCheck == true) row.DefaultCheck++;
                    if (it.DefaultRequired == true) row.DefaultRequired++;
                    string st = myStatus(it);
                    if (st == ItemStatus.Completed) row.Completed++;
                    else if (st == ItemStatus.NotCompleted) row.NotCompleted++;
                    else if (st == ItemStatus.Abnormal) row.Abnormal++;
                    else if (st == ItemStatus.NotApplicable) row.NotApplicable++;
                    else row.Unrecorded++;
                }
                // 未分类固定排最后，其余按首次出现顺序（即清单顺序）
                s.Categories = order.OrderBy(c => c == Uncategorized ? 1 : 0).Select(c => groups[c]).ToList();
                return s;
            });
        }
    }

    public sealed class SummaryService
    {
        private readonly Db _db;
        private readonly TimeService _time;

        public SummaryService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        /// <summary>指定账号本人的现场执行汇总（清单为共享内容，状态/备注按账号隔离）。</summary>
        public ExecutionSummary Build(string taskId, string userId)
        {
            return SummaryCalculator.Build(_db, taskId, userId, _time.UtcNow);
        }
    }
}
