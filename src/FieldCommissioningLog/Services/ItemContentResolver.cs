using System;
using System.Collections.Generic;
using System.Linq;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// 导入内容两层模型的展示解析器：
    /// 来源层（task_items + origin_json）永久只读；个人修订层（item_changes 中 ChangeType=Revision 的记录）按账号叠加。
    /// 每个账号看到的"当前生效内容" = 来源内容 + 本人最新一次修订的字段覆盖；他人的修订只作为独立记录展示，不进入本人生效视图。
    /// </summary>
    public static class ItemContentResolver
    {
        /// <summary>个人修订可覆盖的字段键（与 ExecutionService.UpdateItem 的前后快照键保持一致）。</summary>
        public static readonly string[] FieldKeys = { "检查编号", "检查项目", "分类", "岗位", "检查标准", "是否必做", "排序", "默认备注" };

        /// <summary>某账号对该条目的最新一次内容修订（不含纯补充说明）；无则返回 null。</summary>
        public static ItemChangeRecord LatestRevision(IList<ItemChangeRecord> changes, string userId)
        {
            if (changes == null || changes.Count == 0 || string.IsNullOrEmpty(userId)) return null;
            ItemChangeRecord best = null;
            foreach (var c in changes)
            {
                if (c.ChangeType != ItemChangeTypes.Revision) continue;
                if (!string.Equals(c.OperatorUserId, userId, StringComparison.OrdinalIgnoreCase)) continue;
                if (best == null || c.VersionAfter > best.VersionAfter) best = c;
            }
            return best;
        }

        /// <summary>来源条目 + 该账号修订 → 该账号看到的有效条目（克隆，不改来源）；无修订时原样返回。</summary>
        public static TaskItem Effective(TaskItem source, IList<ItemChangeRecord> changes, string userId)
        {
            var rev = LatestRevision(changes, userId);
            return rev == null ? source : Apply(source, rev);
        }

        /// <summary>批量解析：返回 taskItemId → 该账号有效条目。</summary>
        public static Dictionary<string, TaskItem> ResolveAll(IEnumerable<TaskItem> items, IList<ItemChangeRecord> changes, string userId)
        {
            var byItem = new Dictionary<string, List<ItemChangeRecord>>(StringComparer.OrdinalIgnoreCase);
            if (changes != null)
            {
                foreach (var c in changes)
                {
                    List<ItemChangeRecord> list;
                    if (!byItem.TryGetValue(c.TaskItemId, out list)) { list = new List<ItemChangeRecord>(); byItem[c.TaskItemId] = list; }
                    list.Add(c);
                }
            }
            var map = new Dictionary<string, TaskItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var it in items)
            {
                List<ItemChangeRecord> list;
                map[it.TaskItemId] = byItem.TryGetValue(it.TaskItemId, out list) ? Effective(it, list, userId) : it;
            }
            return map;
        }

        /// <summary>把修订记录的 AfterJson 字段覆盖到来源条目的克隆上。</summary>
        public static TaskItem Apply(TaskItem source, ItemChangeRecord rev)
        {
            if (source == null || rev == null) return source;
            var clone = Clone(source);
            Dictionary<string, object> afterRaw;
            try
            {
                afterRaw = JsonHelper.DeserializeDict(rev.AfterJson);
            }
            catch (Exception ex)
            {
                // 修订 JSON 损坏时退回来源内容（保证展示/导出不中断），
                // 但必须写入 Logs 日志留痕，避免损坏的修订记录被静默忽略、用户误以为修订不存在。
                LogService.Warn("个人修订 AfterJson 解析失败，已退回来源内容。TaskItemId=" + rev.TaskItemId
                    + " ChangeId=" + rev.ChangeId + " VersionAfter=" + rev.VersionAfter
                    + " OperatorUserId=" + rev.OperatorUserId
                    + " | " + ex.GetType().Name + ": " + ex.Message);
                return clone;
            }
            if (afterRaw == null) return clone;
            var after = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var kv in afterRaw)
            {
                after[kv.Key] = kv.Value == null ? string.Empty : Convert.ToString(kv.Value);
            }
            string v;
            if (after.TryGetValue("检查编号", out v)) clone.CheckCode = v ?? string.Empty;
            if (after.TryGetValue("检查项目", out v)) clone.ItemName = v ?? string.Empty;
            if (after.TryGetValue("分类", out v)) clone.Category = v ?? string.Empty;
            if (after.TryGetValue("岗位", out v)) clone.Post = v ?? string.Empty;
            if (after.TryGetValue("检查标准", out v)) clone.CheckStandard = v ?? string.Empty;
            if (after.TryGetValue("是否必做", out v)) clone.IsRequired = string.Equals(v, "是", StringComparison.Ordinal);
            if (after.TryGetValue("排序", out v))
            {
                int sort;
                if (int.TryParse(v, out sort)) clone.SortOrder = sort;
            }
            if (after.TryGetValue("默认备注", out v)) clone.DefaultRemark = v ?? string.Empty;
            return clone;
        }

        private static TaskItem Clone(TaskItem it)
        {
            return new TaskItem
            {
                TaskItemId = it.TaskItemId,
                TaskId = it.TaskId,
                CheckCode = it.CheckCode,
                Post = it.Post,
                Category = it.Category,
                ItemName = it.ItemName,
                CheckStandard = it.CheckStandard,
                IsRequired = it.IsRequired,
                DefaultCheck = it.DefaultCheck,
                DefaultRequired = it.DefaultRequired,
                SortOrder = it.SortOrder,
                DefaultRemark = it.DefaultRemark,
                Source = it.Source,
                IsActive = it.IsActive,
                Version = it.Version,
                CurrentStatus = it.CurrentStatus,
                LastRemark = it.LastRemark,
                LastOperatorUserId = it.LastOperatorUserId,
                LastStatusAtUtc = it.LastStatusAtUtc,
                LastStatusOffsetMin = it.LastStatusOffsetMin,
                CreatedBy = it.CreatedBy,
                CreatedAtUtc = it.CreatedAtUtc,
                CreatedAtOffsetMin = it.CreatedAtOffsetMin,
                UpdatedBy = it.UpdatedBy,
                UpdatedAtUtc = it.UpdatedAtUtc,
                UpdatedAtOffsetMin = it.UpdatedAtOffsetMin,
                ImportBatchId = it.ImportBatchId,
                VoidedAtUtc = it.VoidedAtUtc,
                VoidedOffsetMin = it.VoidedOffsetMin,
                VoidedBy = it.VoidedBy,
                VoidReason = it.VoidReason,
                OriginJson = it.OriginJson
            };
        }
    }
}
