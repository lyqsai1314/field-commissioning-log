using System;
using System.Data.SQLite;
using System.Windows.Threading;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>
    /// 会话管理：当前登录用户、会话 ID、双超时（空闲 5 分钟自动锁屏 + 最长 60 分钟强制重登）、
    /// 锁屏/解锁/登出/切换用户，所有会话事件写入 sessions 与 audit_events（同一事务）。
    /// </summary>
    public sealed class SessionManager
    {
        private readonly Db _db;
        private readonly TimeService _time;
        private DispatcherTimer _timer;
        private DateTime _lastTickUtc;
        private DateTime? _powerSuspendUtc;

        public User CurrentUser { get; private set; }
        public string SessionId { get; private set; }
        public DateTime LoginAtUtc { get; private set; }
        public bool IsLoggedIn { get { return CurrentUser != null; } }
        public bool IsLocked { get; private set; }
        public string LockReason { get; private set; }
        public int IdleTimeoutMinutes { get; set; }
        public int MaxSessionMinutes { get; set; }
        public DateTime? LastLockAtUtc { get; private set; }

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
            _lastTickUtc = _time.UtcNow;
        }

        public void StartSession(User user, string sessionId)
        {
            CurrentUser = user;
            SessionId = sessionId;
            LoginAtUtc = _time.UtcNow;
            IsLocked = false;
            LockReason = null;
            _lastTickUtc = _time.UtcNow;
            _powerSuspendUtc = null;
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
            _lastTickUtc = nowUtc;
            if (!IsLoggedIn || IsLocked) return;
            CheckTimeouts(nowUtc, idleMs);
        }

        public void OnPowerSuspend()
        {
            _powerSuspendUtc = _time.UtcNow;
            _lastTickUtc = _time.UtcNow;
        }

        /// <summary>休眠唤醒后重新计算会话超时：若休眠间隔已超过空闲阈值，立即锁定。</summary>
        public void OnPowerResume(DateTime nowUtc)
        {
            var previousTick = _lastTickUtc;
            _lastTickUtc = nowUtc;
            _powerSuspendUtc = null;
            if (!IsLoggedIn || IsLocked) return;
            var gap = nowUtc - previousTick;
            if (IdleTimeoutMinutes > 0 && gap.TotalMilliseconds >= IdleTimeoutMinutes * 60000.0)
            {
                Lock("系统休眠唤醒后检测到空闲超时，已自动锁定。");
                return;
            }
            CheckTimeouts(nowUtc, IdleMonitor.GetIdleMilliseconds());
        }

        /// <summary>不依赖 UI 的超时判定：返回 null 或 "idle" / "max_session"。</summary>
        public string EvaluateTimeout(DateTime nowUtc, uint idleMs)
        {
            if (!IsLoggedIn || IsLocked) return null;
            if (MaxSessionMinutes > 0 && nowUtc >= LoginAtUtc.AddMinutes(MaxSessionMinutes)) return "max_session";
            if (IdleTimeoutMinutes > 0 && idleMs >= (uint)(IdleTimeoutMinutes * 60000)) return "idle";
            return null;
        }

        public void CheckTimeouts(DateTime nowUtc, uint idleMs)
        {
            string reason = EvaluateTimeout(nowUtc, idleMs);
            if (reason == "max_session")
            {
                ForceLogout("会话已达到最长 " + MaxSessionMinutes + " 分钟，已强制退出，请重新登录。");
            }
            else if (reason == "idle")
            {
                Lock("空闲超过 " + IdleTimeoutMinutes + " 分钟，已自动锁定。");
            }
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

        /// <summary>仅当前登录用户本人的密码可以解锁当前会话。</summary>
        public bool Unlock(string password, out string error)
        {
            error = null;
            if (!IsLoggedIn) { error = "尚未登录。"; return false; }
            if (!PasswordHasher.Verify(password ?? string.Empty, CurrentUser.PasswordSalt, CurrentUser.PasswordHash, CurrentUser.Pbkdf2Iterations))
            {
                error = "密码错误，无法解锁。";
                return false;
            }
            var user = CurrentUser;
            var sid = SessionId;
            _db.Write((conn, tx) =>
            {
                var credit = _time.CaptureForWrite(conn, tx);
                SessionRepository.RecordUnlock(conn, tx, sid, credit.UtcText, credit.OffsetMinutes);
                AuditRepository.Add(conn, tx, user.UserId, sid, "Unlock", "session", sid, null, "密码解锁", null, null, null, credit);
            });
            IsLocked = false;
            LockReason = null;
            StateChanged?.Invoke();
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
