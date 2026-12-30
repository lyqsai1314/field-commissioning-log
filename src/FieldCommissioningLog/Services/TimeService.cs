using System;
using System.Data.SQLite;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    public interface IClock
    {
        DateTime UtcNow { get; }
    }

    public sealed class SystemClock : IClock
    {
        public DateTime UtcNow { get { return DateTime.UtcNow; } }
    }

    public sealed class StartupTimeCheck
    {
        public bool IsAnomaly { get; set; }
        public string LastEventUtc { get; set; }
        public string CurrentUtc { get; set; }
        public long DiffSeconds { get; set; }
    }

    /// <summary>
    /// 时间服务：统一读取 UTC 时间并保存本地偏移；维护库内事件时间高水位（last_event_utc），
    /// 用于系统时间回拨检测（当前 UTC 早于库内最近事件 UTC 时标记“时间异常”，不阻断现场操作）。
    /// </summary>
    public sealed class TimeService
    {
        private readonly Data.Db _db;
        private readonly IClock _clock;

        public TimeService(Data.Db db, IClock clock = null)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _clock = clock ?? new SystemClock();
        }

        public IClock Clock { get { return _clock; } }

        public DateTime UtcNow { get { return _clock.UtcNow; } }

        public static int GetLocalOffsetMinutes(DateTime utc)
        {
            return (int)Math.Round(TimeZoneInfo.Local.GetUtcOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).TotalMinutes);
        }

        /// <summary>只读取当前时间，不涉及回拨比较（用于展示或纯查询）。</summary>
        public TimeCredit PeekNow()
        {
            var now = _clock.UtcNow;
            return new TimeCredit { UtcNow = now, OffsetMinutes = GetLocalOffsetMinutes(now), IsAnomaly = false };
        }

        /// <summary>
        /// 必须在写事务内调用：与库内高水位 last_event_utc 比较，得出本次事件是否“时间异常”，
        /// 并把高水位推进为 max(last, now)（同一事务提交）。
        /// </summary>
        public TimeCredit CaptureForWrite(SQLiteConnection conn, SQLiteTransaction tx)
        {
            if (conn == null) throw new ArgumentNullException(nameof(conn));
            var now = _clock.UtcNow;
            string lastText = Data.MetaStore.Get(conn, tx, "last_event_utc");
            DateTime last = TimeText.ParseUtc(lastText);
            bool anomaly = last != DateTime.MinValue && now < last;
            DateTime high = (last == DateTime.MinValue || now > last) ? now : last;
            Data.MetaStore.Set(conn, tx, "last_event_utc", TimeText.ToUtcText(high));
            return new TimeCredit { UtcNow = now, OffsetMinutes = GetLocalOffsetMinutes(now), IsAnomaly = anomaly };
        }

        /// <summary>只读预览用：按库内高水位判定是否“时间异常”，但不推进高水位、不写任何记录。</summary>
        public TimeCredit CapturePreview()
        {
            var now = _clock.UtcNow;
            string lastText = _db.Read(conn => Data.MetaStore.Get(conn, null, "last_event_utc"));
            DateTime last = TimeText.ParseUtc(lastText);
            bool anomaly = last != DateTime.MinValue && now < last;
            return new TimeCredit { UtcNow = now, OffsetMinutes = GetLocalOffsetMinutes(now), IsAnomaly = anomaly };
        }

        /// <summary>
        /// 启动时检查：当前 UTC 是否早于库内最近事件 UTC。若异常，写入一条带标记的审计事件（不推进高水位、不阻断）。
        /// </summary>
        public StartupTimeCheck CheckAtStartup()
        {
            var check = new StartupTimeCheck();
            using (var conn = _db.Open())
            using (var tx = conn.BeginTransaction())
            {
                var now = _clock.UtcNow;
                string lastText = Data.MetaStore.Get(conn, tx, "last_event_utc");
                var last = TimeText.ParseUtc(lastText);
                check.CurrentUtc = TimeText.ToUtcText(now);
                check.LastEventUtc = lastText ?? string.Empty;
                check.IsAnomaly = last != DateTime.MinValue && now < last;
                if (check.IsAnomaly)
                {
                    check.DiffSeconds = (long)(last - now).TotalSeconds;
                    string detail = "启动检测到系统时间早于库内最近事件时间（相差 " + check.DiffSeconds + " 秒），后续事件将照常记录并标记“时间异常”。";
                    Data.AuditRepository.Add(conn, tx, null, null, "TimeAnomalyDetected", "system", string.Empty, null,
                        detail, null, null, null,
                        new TimeCredit { UtcNow = now, OffsetMinutes = GetLocalOffsetMinutes(now), IsAnomaly = true });
                }
                tx.Commit();
            }
            return check;
        }
    }
}
