using System;
using System.Data.SQLite;
using System.Globalization;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// 连续失败等待/节流（登录、解锁共用）。状态落在 SQLite 的 auth_throttle 表：
    /// 关闭窗口、重新打开程序都不能绕过等待期。适度节流：前 4 次失败不等待，第 5 次失败起等待 30 秒，
    /// 之后每再失败一次等待时间翻倍（60 / 120 / 240），封顶 300 秒；成功后清零。
    /// </summary>
    public static class AuthThrottle
    {
        public const int FreeFailures = 4;
        public const int BaseWaitSeconds = 30;
        public const int MaxWaitSeconds = 300;

        public static int GetRemainingSeconds(SQLiteConnection conn, SQLiteTransaction tx, string scope, DateTime nowUtc)
        {
            string lockedUntil = Sql.Str(conn, tx, "SELECT locked_until_utc FROM auth_throttle WHERE scope = @s;", ("@s", scope ?? string.Empty));
            if (string.IsNullOrEmpty(lockedUntil)) return 0;
            DateTime until;
            if (!DateTime.TryParse(lockedUntil, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out until)) return 0;
            double remain = (until - nowUtc).TotalSeconds;
            if (remain <= 0) return 0;
            // 系统时间回拨防护：等待期按落库的 locked_until 计算，回拨只会延长等待（无法绕过）；
            // 但剩余秒数封顶为最大等待时长，避免大幅回拨产生超长锁定。
            if (remain > MaxWaitSeconds) remain = MaxWaitSeconds;
            return (int)Math.Ceiling(remain);
        }

        /// <summary>记录一次失败；返回需要等待的秒数（0 表示尚未触发节流）。</summary>
        public static int RegisterFailure(SQLiteConnection conn, SQLiteTransaction tx, string scope, DateTime nowUtc)
        {
            int failCount = Sql.Int(conn, tx, "SELECT COALESCE(fail_count, 0) FROM auth_throttle WHERE scope = @s;", ("@s", scope));
            failCount++;
            int wait = 0;
            string lockedUntil = null;
            if (failCount > FreeFailures)
            {
                int level = Math.Min(failCount - FreeFailures - 1, 4);
                wait = Math.Min(BaseWaitSeconds * (1 << level), MaxWaitSeconds);
                lockedUntil = TimeText.ToUtcText(nowUtc.AddSeconds(wait));
            }
            Sql.Exec(conn, tx,
                "INSERT INTO auth_throttle(scope, fail_count, locked_until_utc, updated_at_utc) VALUES(@s, @c, @u, @t) " +
                "ON CONFLICT(scope) DO UPDATE SET fail_count = excluded.fail_count, locked_until_utc = excluded.locked_until_utc, updated_at_utc = excluded.updated_at_utc;",
                ("@s", scope), ("@c", failCount), ("@u", (object)lockedUntil), ("@t", TimeText.ToUtcText(nowUtc)));
            return wait;
        }

        public static void Clear(SQLiteConnection conn, SQLiteTransaction tx, string scope)
        {
            Sql.Exec(conn, tx, "DELETE FROM auth_throttle WHERE scope = @s;", ("@s", scope ?? string.Empty));
        }
    }
}
