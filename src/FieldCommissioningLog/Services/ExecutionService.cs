using System;
using System.Collections.Generic;
using System.Data.SQLite;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    public sealed class ItemEditFields
    {
        public string CheckCode { get; set; }
        public string Post { get; set; }
        public string Category { get; set; }
        public string ItemName { get; set; }
        public string CheckStandard { get; set; }
        public bool IsRequired { get; set; }
        public int SortOrder { get; set; }
        public string DefaultRemark { get; set; }
        /// <summary>§7.5 个人补充说明（可单独提交，不修改原字段）。</summary>
        public string Supplement { get; set; }
    }

    /// <summary>
    /// 现场执行：四态记录（完成/未完成/异常/不适用）、手动新增条目、条目编辑（版本化，不覆盖历史）、
    /// 撤销（不物理删除）、补做（新事件）、复核（与执行完成分离）。所有写操作与审计同事务。
    /// </summary>
    public sealed class ExecutionService
    {
        private readonly Db _db;
        private readonly TimeService _time;

        public ExecutionService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        /// <summary>记录状态（四态自由记录）。补做/重新执行一律产生新事件，不覆盖旧状态记录。</summary>
        public string SetStatus(User user, string sessionId, string taskItemId, string status, string remark, bool isBackfill)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (!ItemStatus.IsValid(status)) throw new ArgumentException("无效的检查状态: " + status);
            string rm = remark ?? string.Empty;

            return _db.Write((conn, tx) =>
            {
                var item = ItemRepository.GetById(conn, tx, taskItemId);
                if (item == null) throw new InvalidOperationException("检查条目不存在。");
                if (!item.IsActive) throw new InvalidOperationException("该条目已撤销，不能继续记录状态。");

                var credit = _time.CaptureForWrite(conn, tx);
                string oldStatus = item.CurrentStatus;
                ItemRepository.UpdateStatus(conn, tx, taskItemId, status, rm, user.UserId, credit.UtcText, credit.OffsetMinutes);

                string eventId = Guid.NewGuid().ToString("D");
                EventRepository.Insert(conn, tx, new ItemEvent
                {
                    EventId = eventId,
                    TaskId = item.TaskId,
                    TaskItemId = taskItemId,
                    EventType = ItemEventTypes.StatusChange,
                    OldStatus = oldStatus,
                    NewStatus = status,
                    Remark = rm,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    EventAtUtc = credit.UtcText,
                    EventOffsetMin = credit.OffsetMinutes,
                    IsBackfill = isBackfill,
                    IsTimeAnomaly = credit.IsAnomaly
                });

                string oldDisplay = oldStatus == null ? "未记录" : ItemStatus.Display(oldStatus);
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "StatusChange", "task_item", taskItemId, item.TaskId,
                    "状态: " + oldDisplay + " → " + ItemStatus.Display(status) + "（" + item.CheckCode + "）",
                    oldStatus, status, rm, credit);
                return eventId;
            });
        }

        /// <summary>现场手动新增临时检查项（与 Excel 条目同一数据模型、状态模型、事件和 PDF 输出规则）。</summary>
        public TaskItem AddManualItem(User user, string sessionId, string taskId, string itemName, string category, string post,
            string checkStandard, bool isRequired, string defaultRemark, string remarkNote)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            itemName = (itemName ?? string.Empty).Trim();
            if (itemName.Length == 0) throw new ArgumentException("检查项目名称不能为空。");

            return _db.Write((conn, tx) =>
            {
                var task = TaskRepository.GetById(conn, tx, taskId);
                if (task == null) throw new InvalidOperationException("任务不存在。");
                var credit = _time.CaptureForWrite(conn, tx);

                string code = NextManualCode(conn, tx, taskId);
                var item = new TaskItem
                {
                    TaskItemId = Guid.NewGuid().ToString("D"),
                    TaskId = taskId,
                    CheckCode = code,
                    Post = (post ?? string.Empty).Trim(),
                    Category = (category ?? string.Empty).Trim(),
                    ItemName = itemName,
                    CheckStandard = (checkStandard ?? string.Empty).Trim(),
                    IsRequired = isRequired,
                    SortOrder = ItemRepository.NextSortOrder(conn, tx, taskId),
                    DefaultRemark = (defaultRemark ?? string.Empty).Trim(),
                    Source = ItemSources.Manual,
                    IsActive = true,
                    Version = 1,
                    CreatedBy = user.UserId,
                    CreatedAtUtc = credit.UtcText,
                    CreatedAtOffsetMin = credit.OffsetMinutes
                };
                item.OriginJson = ItemOrigin.FromManual(user, credit, item).ToJson();
                ItemRepository.Insert(conn, tx, item);
                EventRepository.Insert(conn, tx, new ItemEvent
                {
                    EventId = Guid.NewGuid().ToString("D"),
                    TaskId = taskId,
                    TaskItemId = item.TaskItemId,
                    EventType = ItemEventTypes.ManualAdd,
                    NewValue = item.ItemName,
                    Remark = remarkNote ?? string.Empty,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    EventAtUtc = credit.UtcText,
                    EventOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "ItemManualAdd", "task_item", item.TaskItemId, taskId,
                    "现场手动新增条目: " + item.CheckCode + " " + item.ItemName, null, item.CheckCode, null, credit);
                return item;
            });
        }

        /// <summary>
        /// 编辑条目内容（两层模型）。
        /// 手动新增条目：仅创建者本人可编辑，直接更新本人条目并推进版本。
        /// Excel 导入条目：来源层（task_items + origin_json）永久只读，任何账号的修订都只写入个人修订记录
        /// （item_changes），仅影响本人看到的“当前生效内容”；他人修订以独立记录展示，不进入本人生效视图。
        /// 无变化且无补充时不产生记录。所有写操作与审计同事务。
        /// </summary>
        public bool UpdateItem(User user, string sessionId, string taskItemId, ItemEditFields fields, string reason)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (fields == null) throw new ArgumentNullException(nameof(fields));
            string newName = (fields.ItemName ?? string.Empty).Trim();
            string newCode = (fields.CheckCode ?? string.Empty).Trim();
            string supplement = (fields.Supplement ?? string.Empty).Trim();
            if (newName.Length == 0) throw new ArgumentException("检查项目名称不能为空。");
            if (newCode.Length == 0) throw new ArgumentException("检查编号不能为空。");

            return _db.Write((conn, tx) =>
            {
                var item = ItemRepository.GetById(conn, tx, taskItemId);
                if (item == null) throw new InvalidOperationException("检查条目不存在。");
                if (!item.IsActive) throw new InvalidOperationException("该条目已撤销，不能修改。");
                EnsureCanModifyPersonalItem(item, user);
                bool isManual = item.Source == ItemSources.Manual;

                // 比较基准：手动条目为条目当前值；导入条目为“该账号当前看到的有效内容”（来源 + 本人最新修订）
                var baseItem = isManual
                    ? item
                    : ItemContentResolver.Effective(item, ItemChangeRepository.ListByItem(conn, tx, taskItemId), user.UserId);

                var oldMap = new Dictionary<string, string>
                {
                    { "检查编号", baseItem.CheckCode },
                    { "检查项目", baseItem.ItemName },
                    { "分类", baseItem.Category ?? string.Empty },
                    { "岗位", baseItem.Post ?? string.Empty },
                    { "检查标准", baseItem.CheckStandard ?? string.Empty },
                    { "是否必做", baseItem.IsRequired ? "是" : "否" },
                    { "排序", baseItem.SortOrder.ToString() },
                    { "默认备注", baseItem.DefaultRemark ?? string.Empty }
                };
                var newMap = new Dictionary<string, string>
                {
                    { "检查编号", newCode },
                    { "检查项目", newName },
                    { "分类", (fields.Category ?? string.Empty).Trim() },
                    { "岗位", (fields.Post ?? string.Empty).Trim() },
                    { "检查标准", (fields.CheckStandard ?? string.Empty).Trim() },
                    { "是否必做", fields.IsRequired ? "是" : "否" },
                    { "排序", fields.SortOrder.ToString() },
                    { "默认备注", (fields.DefaultRemark ?? string.Empty).Trim() }
                };
                var changed = new Dictionary<string, string>();
                var oldChanged = new Dictionary<string, string>();
                var newChanged = new Dictionary<string, string>();
                foreach (var k in oldMap.Keys)
                {
                    if (!string.Equals(oldMap[k], newMap[k], StringComparison.Ordinal))
                    {
                        changed[k] = "1";
                        oldChanged[k] = oldMap[k];
                        newChanged[k] = newMap[k];
                    }
                }
                if (changed.Count == 0 && supplement.Length == 0) return false;

                var credit = _time.CaptureForWrite(conn, tx);
                string changeType = changed.Count > 0 ? ItemChangeTypes.Revision : ItemChangeTypes.Supplement;
                string beforeJson = JsonHelper.Serialize(oldMap);
                string afterJson = JsonHelper.Serialize(newMap);
                string scopeNote;
                if (isManual)
                {
                    // 个人新增条目：创建者本人的个人内容，直接更新并推进条目版本
                    item.CheckCode = newCode;
                    item.ItemName = newName;
                    item.Category = newMap["分类"];
                    item.Post = newMap["岗位"];
                    item.CheckStandard = newMap["检查标准"];
                    item.IsRequired = fields.IsRequired;
                    item.SortOrder = fields.SortOrder;
                    item.DefaultRemark = newMap["默认备注"];
                    item.Version = item.Version + 1;
                    item.UpdatedBy = user.UserId;
                    item.UpdatedAtUtc = credit.UtcText;
                    item.UpdatedAtOffsetMin = credit.OffsetMinutes;
                    ItemRepository.UpdateFields(conn, tx, item);
                    scopeNote = "个人新增内容";
                }
                else
                {
                    // 导入条目：来源层（task_items / origin_json）保持只读，只追加个人修订记录
                    scopeNote = "导入来源保持只读，仅本人生效";
                }
                int versionAfter = isManual
                    ? item.Version
                    : Math.Max(ItemChangeRepository.MaxVersionAfter(conn, tx, taskItemId), item.Version) + 1;

                // §7.5 个人变更/补充记录：完整前后快照 + 原因 + 当前账号 + 时间；origin_json 与旧批次保持不变
                ItemChangeRepository.Insert(conn, tx, new ItemChangeRecord
                {
                    ChangeId = Guid.NewGuid().ToString("D"),
                    TaskId = item.TaskId,
                    TaskItemId = taskItemId,
                    ChangeType = changeType,
                    BeforeJson = beforeJson,
                    AfterJson = afterJson,
                    ChangedFields = string.Join("、", changed.Keys),
                    Supplement = supplement,
                    Reason = reason ?? string.Empty,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    ChangedAtUtc = credit.UtcText,
                    ChangedOffsetMin = credit.OffsetMinutes,
                    VersionAfter = versionAfter,
                    IsTimeAnomaly = credit.IsAnomaly
                });

                string eventRemark = ComposeRemark(reason, supplement);
                EventRepository.Insert(conn, tx, new ItemEvent
                {
                    EventId = Guid.NewGuid().ToString("D"),
                    TaskId = item.TaskId,
                    TaskItemId = taskItemId,
                    EventType = ItemEventTypes.Edit,
                    OldValue = changed.Count > 0 ? JsonHelper.Serialize(oldChanged) : string.Empty,
                    NewValue = changed.Count > 0 ? JsonHelper.Serialize(newChanged) : string.Empty,
                    Remark = eventRemark,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    EventAtUtc = credit.UtcText,
                    EventOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "ItemEdit", "task_item", taskItemId, item.TaskId,
                    (changeType == ItemChangeTypes.Supplement ? "个人补充条目 v" : "个人修订条目 v") + versionAfter + ": "
                    + (changed.Count > 0 ? string.Join("、", changed.Keys) : "补充说明") + "（" + scopeNote + "）",
                    changed.Count > 0 ? JsonHelper.Serialize(oldChanged) : null,
                    changed.Count > 0 ? JsonHelper.Serialize(newChanged) : null, eventRemark, credit);
                return true;
            });
        }

        /// <summary>撤销条目（软撤销：is_active=0 并记事件，不物理删除）。</summary>
        public bool VoidItem(User user, string sessionId, string taskItemId, string reason)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            return _db.Write((conn, tx) =>
            {
                var item = ItemRepository.GetById(conn, tx, taskItemId);
                if (item == null) throw new InvalidOperationException("检查条目不存在。");
                if (!item.IsActive) return false;
                EnsureCanModifyPersonalItem(item, user);
                var credit = _time.CaptureForWrite(conn, tx);
                string rm = string.IsNullOrWhiteSpace(reason) ? "撤销条目" : reason.Trim();
                ItemRepository.Void(conn, tx, taskItemId, user.UserId, rm, credit.UtcText, credit.OffsetMinutes);
                EventRepository.Insert(conn, tx, new ItemEvent
                {
                    EventId = Guid.NewGuid().ToString("D"),
                    TaskId = item.TaskId,
                    TaskItemId = taskItemId,
                    EventType = ItemEventTypes.Void,
                    Remark = rm,
                    OperatorUserId = user.UserId,
                    SessionId = sessionId,
                    EventAtUtc = credit.UtcText,
                    EventOffsetMin = credit.OffsetMinutes,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "ItemVoid", "task_item", taskItemId, item.TaskId,
                    "逻辑撤销条目（原始内容与来源基线保留，不物理删除）: " + item.CheckCode + " " + item.ItemName, "1", "0", rm, credit);
                return true;
            });
        }

        /// <summary>§7.5 个人新增条目仅创建者本人账号可修改/撤销；导入条目由任意登录账号以个人变更记录修订。</summary>
        private static void EnsureCanModifyPersonalItem(TaskItem item, User user)
        {
            if (item.Source == ItemSources.Manual && !string.Equals(item.CreatedBy, user.UserId, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("该条目为他人个人新增内容，仅创建者本人账号可修改或撤销；当前操作已拒绝。");
            }
        }

        private static string ComposeRemark(string reason, string supplement)
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(reason)) parts.Add(reason.Trim());
            if (!string.IsNullOrWhiteSpace(supplement)) parts.Add("补充：" + supplement.Trim());
            return string.Join("；", parts);
        }

        /// <summary>独立复核记录（执行完成与验收/复核分离，不设二次输密）。</summary>
        public string AddReview(User user, string sessionId, string taskItemId, string result, string remark, bool isBackfill)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            if (result != ReviewResults.Pass && result != ReviewResults.Fail) throw new ArgumentException("无效的复核结果。");
            return _db.Write((conn, tx) =>
            {
                var item = ItemRepository.GetById(conn, tx, taskItemId);
                if (item == null) throw new InvalidOperationException("检查条目不存在。");
                var credit = _time.CaptureForWrite(conn, tx);
                string reviewId = Guid.NewGuid().ToString("D");
                ReviewRepository.Insert(conn, tx, new ItemReview
                {
                    ReviewId = reviewId,
                    TaskId = item.TaskId,
                    TaskItemId = taskItemId,
                    ReviewResult = result,
                    ReviewRemark = remark ?? string.Empty,
                    ReviewerUserId = user.UserId,
                    ReviewedAtUtc = credit.UtcText,
                    ReviewedOffsetMin = credit.OffsetMinutes,
                    SessionId = sessionId,
                    IsBackfill = isBackfill,
                    IsTimeAnomaly = credit.IsAnomaly
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "ItemReview", "task_item", taskItemId, item.TaskId,
                    "复核: " + ReviewResults.Display(result) + "（" + item.CheckCode + "）", null, result, remark, credit);
                return reviewId;
            });
        }

        private static string NextManualCode(SQLiteConnection conn, SQLiteTransaction tx, string taskId)
        {
            var codes = new HashSet<string>(ItemRepository.ListAllCheckCodes(conn, tx, taskId), StringComparer.OrdinalIgnoreCase);
            int n = 1;
            while (true)
            {
                string candidate = "MAN-" + n.ToString("000");
                if (!codes.Contains(candidate)) return candidate;
                n++;
            }
        }
    }
}
