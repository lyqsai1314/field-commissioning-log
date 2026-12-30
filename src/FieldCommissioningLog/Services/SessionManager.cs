using System;
using System.Diagnostics;
using System.Windows.Threading;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// 会话管理：当前登录用户、会话 ID、双超时（空闲 5 分钟自动锁屏 + 最长 60 分钟强制重登）、
    /// 锁屏/解锁/登出/切换用户，所有会话事件写入 sessions 与 audit_events（同一事务）。
    /// 最长会话与休眠间隔使用单调时钟（Stopwatch）计时，系统 UTC 前拨/回拨不能缩短或延长会话期限；
    /// 空闲判定来自 Win32 GetLastInputInfo（空闲超过阈值后自动锁定）。
    /// </summary>
    public sealed class SessionManager
    {
        private readonly Db _db;
        private readonly TimeService _time;
        private DispatcherTimer _timer;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private TimeSpan _monotonicOffset;
        private TimeSpan _loginElapsed;
        private TimeSpan _lastTickElapsed;

        public User CurrentUser { get; private set; }
        public string SessionId { get; private set; }
        public DateTime LoginAtUtc { get; private set; }
        public bool IsLoggedIn { get { return CurrentUser != null; } }
        public bool IsLocked { get; private set; }
        public string LockReason { get; private set; }
        public int IdleTimeoutMinutes { get; set; }
        public int MaxSessionMinutes { get; set; }
        public DateTime? LastLockAtUtc { get; private set; }

        /// <summary>单调时钟已流逝时间（Stopwatch + 测试推进量）。</summary>
        public TimeSpan MonotonicElapsed { get { return _clock.Elapsed + _monotonicOffset; } }
        /// <summary>本次会话已持续的单调时间（含锁定与休眠期间；不受系统时间调整影响）。</summary>
        public TimeSpan SessionElapsed
        {
            get { return IsLoggedIn ? MonotonicElapsed - _loginElapsed : TimeSpan.Zero; }
        }

        /// <summary>自动化测试用：推进单调时钟（不影响真实 Stopwatch）。</summary>
        public void AdvanceMonotonic(TimeSpan delta)
        {
            if (delta > TimeSpan.Zero) _monotonicOffset += delta;
        }

        /// <summary>状态变化（登录/锁屏/解锁/登出）通知 UI 刷新。</summary>
        public event Action StateChanged;
        /// <summary>达到最长会话时间被强制退出时触发，参数为提示信息。</summary>
        public event Action<string> ForcedLogout;

        public SessionManager(Db db, TimeService time, int idleTimeoutMinutes = 5, int maxSessionMinutes = 60)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
            IdleTimeoutMinutes = idleTimeoutMinutes <= 0 ? 5 : idleTimeoutMinutes;
            MaxSessionMinutes = maxSessionMinutes <= 0 ? 60 : maxSessionMinutes;
            _lastTickElapsed = MonotonicElapsed;
        }

        public void StartSession(User user, string sessionId)
        {
            CurrentUser = user;
            SessionId = sessionId;
            LoginAtUtc = _time.UtcNow;
            IsLocked = false;
            LockReason = null;
            _loginElapsed = MonotonicElapsed;
            _lastTickElapsed = _loginElapsed;
            StateChanged?.Invoke();
        }

        /// <summary>由主窗口启动 1 秒定时器（需要 WPF Dispatcher）。</summary>
        public void StartTimer()
        {
            if (_timer != null) return;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _timer.Tick += (s, e) => Tick(_time.UtcNow, IdleMonitor.GetIdleMilliseconds());
            _timer.Start();
        }

        public void StopTimer()
        {
            if (_timer == null) return;
            _timer.Stop();
            _timer = null;
        }

        public void Tick(DateTime nowUtc, uint idleMs)
        {
            _lastTickElapsed = MonotonicElapsed;
            if (!IsLoggedIn || IsLocked) return;
            CheckTimeouts(idleMs);
        }

        /// <summary>休眠前记录单调时间点（休眠期间会话计时不暂停）。</summary>
        public void OnPowerSuspend()
        {
            _lastTickElapsed = MonotonicElapsed;
        }

        /// <summary>休眠唤醒后按单调时间间隔重新评估：间隔达到空闲阈值立即锁定，并按单调时钟检查最长会话。</summary>
        public void OnPowerResume(DateTime nowUtc)
        {
            TimeSpan gap = MonotonicElapsed - _lastTickElapsed;
            _lastTickElapsed = MonotonicElapsed;
            if (!IsLoggedIn || IsLocked) return;
            // 休眠期间单调时钟继续累计：先检查最长会话（唤醒后不能借休眠把会话拖过上限）
            if (MaxSessionMinutes > 0 && SessionElapsed >= TimeSpan.FromMinutes(MaxSessionMinutes))
            {
                ForceLogout("系统休眠唤醒后检测到会话已达最长 " + MaxSessionMinutes + " 分钟，已强制退出，请重新登录。");
                return;
            }
            if (IdleTimeoutMinutes > 0 && gap.TotalMilliseconds >= IdleTimeoutMinutes * 60000.0)
            {
                Lock("系统休眠唤醒后检测到空闲超时，已自动锁定。");
                return;
            }
            CheckTimeouts(IdleMonitor.GetIdleMilliseconds());
        }

        /// <summary>
        /// 空闲自动锁定的剩余秒数：-1 表示未启用（空闲锁定分钟数为 0），0 表示即将锁定。
        /// 由界面按秒读取，便于顶部栏展示当前登录状态与倒计时。
        /// </summary>
        public int GetIdleRemainingSeconds(uint idleMs)
        {
            if (!IsLoggedIn || IsLocked || IdleTimeoutMinutes <= 0) return -1;
            long remainMs = (long)IdleTimeoutMinutes * 60000L - idleMs;
            if (remainMs <= 0) return 0;
            return (int)(remainMs / 1000);
        }

        /// <summary>最长会话剩余秒数：-1 表示未启用（最长会话分钟数为 0）。使用单调时钟计时。</summary>
        public int GetMaxSessionRemainingSeconds()
        {
            if (!IsLoggedIn || MaxSessionMinutes <= 0) return -1;
            TimeSpan remain = TimeSpan.FromMinutes(MaxSessionMinutes) - SessionElapsed;
            if (remain <= TimeSpan.Zero) return 0;
            return (int)remain.TotalSeconds;
        }

        /// <summary>不依赖 UI 的超时判定：返回 null 或 "idle" / "max_session"。最长会话使用单调时钟。</summary>
        public string EvaluateTimeout(uint idleMs)
        {
            if (!IsLoggedIn || IsLocked) return null;
            if (MaxSessionMinutes > 0 && SessionElapsed >= TimeSpan.FromMinutes(MaxSessionMinutes)) return "max_session";
            if (IdleTimeoutMinutes > 0 && idleMs >= (uint)(IdleTimeoutMinutes * 60000)) return "idle";
            return null;
        }

        /// <summary>兼容旧调用：nowUtc 不再参与最长会话判定（改用单调时钟）。</summary>
        public string EvaluateTimeout(DateTime nowUtc, uint idleMs)
        {
            return EvaluateTimeout(idleMs);
        }

        public void CheckTimeouts(uint idleMs)
        {
            string reason = EvaluateTimeout(idleMs);
            if (reason == "max_session")
            {
                ForceLogout("会话已达到最长 " + MaxSessionMinutes + " 分钟，已强制退出，请重新登录。");
            }
            else if (reason == "idle")
            {
                Lock("空闲超过 " + IdleTimeoutMinutes + " 分钟，已自动锁定。");
            }
        }

        public void CheckTimeouts(DateTime nowUtc, uint idleMs)
        {
            CheckTimeouts(idleMs);
        }

        public void Lock(string reason)
        {
            if (!IsLoggedIn || IsLocked) return;
            var user = CurrentUser;
            var sid = SessionId;
            _db.Write((conn, tx) =>
            {
                var credit = _time.CaptureForWrite(conn, tx);
                SessionRepository.RecordLock(conn, tx, sid, credit.UtcText, credit.OffsetMinutes);
                AuditRepository.Add(conn, tx, user.UserId, sid, "Lock", "session", sid, null, reason, null, null, null, credit);
            });
            IsLocked = true;
            LockReason = reason;
            LastLockAtUtc = _time.UtcNow;
            StateChanged?.Invoke();
        }

        private static string UnlockScope(User user)
        {
            return "unlock:" + (user != null ? user.UserId : string.Empty);
        }

        /// <summary>当前会话解锁等待的剩余秒数（0 表示可尝试解锁）。</summary>
        public int GetUnlockWaitSeconds()
        {
            if (!IsLoggedIn) return 0;
            string scope = UnlockScope(CurrentUser);
            return _db.Read(conn => AuthThrottle.GetRemainingSeconds(conn, null, scope, _time.UtcNow));
        }

        /// <summary>仅当前登录用户本人的密码可以解锁当前会话。</summary>
        public bool Unlock(string password, out string error)
        {
            int retry;
            return Unlock(password, out error, out retry);
        }

        /// <summary>仅当前登录用户本人的 6 位数字密码可以解锁当前会话；连续失败进入等待期并返回剩余秒数。</summary>
        public bool Unlock(string password, out string error, out int retryAfterSeconds)
        {
            error = null;
            retryAfterSeconds = 0;
            if (!IsLoggedIn) { error = "尚未登录。"; return false; }
            password = password ?? string.Empty;
            if (!PasswordPolicy.IsValidPin(password))
            {
                error = "密码必须为 6 位数字。";
                return false;
            }
            var user = CurrentUser;
            var sid = SessionId;
            string scope = UnlockScope(user);
            bool ok = false;
            int outRetry = 0;
            string outError = null;
            _db.Write((conn, tx) =>
            {
                DateTime now = _time.UtcNow;
                int remain = AuthThrottle.GetRemainingSeconds(conn, tx, scope, now);
                if (remain > 0)
                {
                    outRetry = remain;
                    outError = "连续失败次数过多，请稍后重试，" + remain + " 秒后可再次解锁。";
                    return 0;
                }
                if (!PasswordHasher.Verify(password, user.PasswordSalt, user.PasswordHash, user.Pbkdf2Iterations))
                {
                    int wait = AuthThrottle.RegisterFailure(conn, tx, scope, now);
                    if (wait > 0)
                    {
                        outRetry = wait;
                        outError = "密码错误，无法解锁。连续失败次数过多，请 " + wait + " 秒后重试。";
                    }
                    else
                    {
                        outError = "密码错误，无法解锁。";
                    }
                    return 0;
                }
                AuthThrottle.Clear(conn, tx, scope);
                var credit = _time.CaptureForWrite(conn, tx);
                SessionRepository.RecordUnlock(conn, tx, sid, credit.UtcText, credit.OffsetMinutes);
                AuditRepository.Add(conn, tx, user.UserId, sid, "Unlock", "session", sid, null, "密码解锁", null, null, null, credit);
                ok = true;
                return 1;
            });
            retryAfterSeconds = outRetry;
            error = outError;
            if (!ok) return false;
            IsLocked = false;
            LockReason = null;
            StateChanged?.Invoke();
            // 锁定期间最长会话可能已到期：解锁后立即按单调时钟复核一次
            CheckTimeouts(0u);
            return true;
        }

        public void Logout(string reason)
        {
            if (!IsLoggedIn) return;
            var user = CurrentUser;
            var sid = SessionId;
            try
            {
                _db.Write((conn, tx) =>
                {
                    var credit = _time.CaptureForWrite(conn, tx);
                    SessionRepository.RecordLogout(conn, tx, sid, credit.UtcText, credit.OffsetMinutes, reason);
                    AuditRepository.Add(conn, tx, user.UserId, sid, "Logout", "session", sid, null, reason, null, null, null, credit);
                });
            }
            finally
            {
                CurrentUser = null;
                SessionId = null;
                IsLocked = false;
                LockReason = null;
                StateChanged?.Invoke();
            }
        }

        public void ForceLogout(string message)
        {
            if (!IsLoggedIn) return;
            Logout("timeout");
            ForcedLogout?.Invoke(message);
        }
    }
}
