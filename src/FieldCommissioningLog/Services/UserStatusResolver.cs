using System;
using System.Collections.Generic;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>某账号在某个检查项上的本人执行记录（该账号最近一次提交的状态与备注）。</summary>
    public sealed class UserItemStatus
    {
        public string Status { get; set; }
        public string Remark { get; set; }
        public string AtUtc { get; set; }
        public bool IsBackfill { get; set; }
    }

    /// <summary>
    /// 按账号隔离执行记录：清单、标准、默认规则是任务共享内容；
    /// 完成/未完成/异常/不适用与备注属于每个人自己的记录，通过 append-only 的 item_events(StatusChange) 按操作人取各自最后一条，
    /// 任何人提交状态都不会覆盖或影响其他人的记录。
    /// </summary>
    public static class UserStatusResolver
    {
        public static Dictionary<string, UserItemStatus> Latest(IEnumerable<ItemEvent> events, string userId, IEnumerable<TaskItem> items = null)
        {
            var map = new Dictionary<string, UserItemStatus>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(userId)) return map;
            if (events != null)
            {
                foreach (var ev in events)
                {
                    if (ev.EventType != ItemEventTypes.StatusChange) continue;
                    if (!string.Equals(ev.OperatorUserId, userId, StringComparison.OrdinalIgnoreCase)) continue;
                    map[ev.TaskItemId] = new UserItemStatus
                    {
                        Status = ev.NewStatus,
                        Remark = ev.Remark ?? string.Empty,
                        AtUtc = ev.EventAtUtc,
                        IsBackfill = ev.IsBackfill
                    };
                }
            }
            // 兼容旧数据：仅当条目没有任何事件记录、且旧字段的最后操作人就是该账号时，才回退到条目上的旧字段
            if (items != null)
            {
                foreach (var it in items)
                {
                    if (map.ContainsKey(it.TaskItemId)) continue;
                    if (!string.Equals(it.LastOperatorUserId, userId, StringComparison.OrdinalIgnoreCase)) continue;
                    if (string.IsNullOrEmpty(it.CurrentStatus) && string.IsNullOrEmpty(it.LastRemark)) continue;
                    map[it.TaskItemId] = new UserItemStatus
                    {
                        Status = it.CurrentStatus,
                        Remark = it.LastRemark ?? string.Empty,
                        AtUtc = it.LastStatusAtUtc,
                        IsBackfill = false
                    };
                }
            }
            return map;
        }
    }
}
