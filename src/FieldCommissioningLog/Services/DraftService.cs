using System;
using System.Collections.Generic;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// 草稿服务：草稿严格绑定 user_id。查询/保存/提交/删除都以 user_id 为条件，
    /// 其他用户不可见、不可提交。
    /// </summary>
    public sealed class DraftService
    {
        private readonly Db _db;
        private readonly TimeService _time;

        public DraftService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        public Draft GetDraft(string userId, string taskId, string taskItemId, string context)
        {
            if (string.IsNullOrEmpty(userId)) return null;
            return _db.Read(c => DraftRepository.Get(c, null, userId, taskId, taskItemId, context));
        }

        public List<Draft> ListDrafts(string userId, string taskId)
        {
            if (string.IsNullOrEmpty(userId)) return new List<Draft>();
            return _db.Read(c => DraftRepository.ListByUserTask(c, null, userId, taskId));
        }

        public Draft SaveDraft(string userId, string taskId, string taskItemId, string context, string payload)
        {
            if (string.IsNullOrEmpty(userId)) throw new ArgumentException("草稿必须绑定用户。");
            return _db.Write((conn, tx) =>
            {
                var existing = DraftRepository.Get(conn, tx, userId, taskId, taskItemId, context);
                var now = _time.PeekNow();
                var d = new Draft
                {
                    DraftId = existing != null ? existing.DraftId : Guid.NewGuid().ToString("D"),
                    UserId = userId,
                    TaskId = taskId,
                    TaskItemId = taskItemId,
                    Context = context,
                    Payload = payload ?? string.Empty,
                    UpdatedAtUtc = now.UtcText,
                    UpdatedAtOffsetMin = now.OffsetMinutes
                };
                DraftRepository.Save(conn, tx, d);
                return d;
            });
        }

        /// <summary>提交/丢弃草稿（只允许草稿所有者）。返回 false 表示草稿不存在或不属于当前用户。</summary>
        public bool SubmitAndDeleteDraft(string userId, string draftId)
        {
            if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(draftId)) return false;
            return _db.Write((conn, tx) => DraftRepository.DeleteOwn(conn, tx, draftId, userId) > 0);
        }

        /// <summary>确认某草稿属于该用户（不删除），用于提交前校验。</summary>
        public bool OwnsDraft(string userId, string draftId)
        {
            var d = _db.Read(c => DraftRepository.GetById(c, null, draftId));
            return d != null && string.Equals(d.UserId, userId, StringComparison.OrdinalIgnoreCase);
        }
    }
}
