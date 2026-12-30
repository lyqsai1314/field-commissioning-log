using System;
using System.Data.SQLite;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    public sealed class AuthResult
    {
        public bool Success { get; set; }
        public string Error { get; set; }
        public bool EmployeeNoExists { get; set; }
        public User User { get; set; }
        public string SessionId { get; set; }
        /// <summary>因连续失败处于等待/节流期。</summary>
        public bool Throttled { get; set; }
        /// <summary>等待期剩余秒数（0 表示无需等待）。</summary>
        public int RetryAfterSeconds { get; set; }
    }

    /// <summary>开放本地自注册、登录。同机工号唯一；重复工号提示已存在并引导登录，禁止覆盖。</summary>
    public sealed class AuthService
    {
        private readonly Db _db;
        private readonly TimeService _time;

        public AuthService(Db db, TimeService time)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            _db = db;
            _time = time ?? new TimeService(db);
        }

        public AuthResult Register(string name, string employeeNo, string department, string position, string password, string confirmPassword)
        {
            name = (name ?? string.Empty).Trim();
            employeeNo = (employeeNo ?? string.Empty).Trim();
            department = (department ?? string.Empty).Trim();
            position = (position ?? string.Empty).Trim();
            password = password ?? string.Empty;

            if (name.Length == 0) return Fail("请填写姓名。");
            if (employeeNo.Length == 0) return Fail("请填写工号。");
            if (!PasswordPolicy.IsValidPin(password)) return Fail("密码必须为 6 位数字（0-9）。");
            if (password != (confirmPassword ?? string.Empty)) return Fail("两次输入的密码不一致。");

            try
            {
                return _db.Write((conn, tx) =>
                {
                    var existing = UserRepository.GetByEmployeeNo(conn, tx, employeeNo);
                    if (existing != null)
                    {
                        return new AuthResult
                        {
                            Success = false,
                            EmployeeNoExists = true,
                            Error = "工号 " + employeeNo + " 已存在，请直接登录（不会覆盖原账号与历史记录）。"
                        };
                    }

                    var credit = _time.CaptureForWrite(conn, tx);
                    var hash = PasswordHasher.Hash(password);
                    var user = new User
                    {
                        UserId = Guid.NewGuid().ToString("D"),
                        Name = name,
                        EmployeeNo = employeeNo,
                        Department = department,
                        Position = position,
                        PasswordHash = hash.HashBase64,
                        PasswordSalt = hash.SaltBase64,
                        Pbkdf2Iterations = hash.Iterations,
                        Pbkdf2Algorithm = hash.Algorithm,
                        IsDisabled = false,
                        CreatedAtUtc = credit.UtcText,
                        CreatedAtOffsetMin = credit.OffsetMinutes
                    };
                    UserRepository.Insert(conn, tx, user);
                    AuditRepository.Add(conn, tx, user.UserId, null, "Register", "user", user.UserId, null,
                        "本地自注册：" + user.Name + " / " + user.EmployeeNo, null, null, null, credit);
                    return new AuthResult { Success = true, User = user };
                });
            }
            catch (SQLiteException ex)
            {
                if (ex.Message.IndexOf("UNIQUE", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return new AuthResult { Success = false, EmployeeNoExists = true, Error = "工号 " + employeeNo + " 已存在，请直接登录。" };
                }
                throw;
            }
        }

        private static string LoginScope(string employeeNo)
        {
            return "login:" + (employeeNo ?? string.Empty);
        }

        /// <summary>当前登录节流等待的剩余秒数（0 表示可以登录）。</summary>
        public int GetLoginWaitSeconds(string employeeNo)
        {
            employeeNo = (employeeNo ?? string.Empty).Trim();
            if (employeeNo.Length == 0) return 0;
            return _db.Read(conn => AuthThrottle.GetRemainingSeconds(conn, null, LoginScope(employeeNo), _time.UtcNow));
        }

        /// <summary>登录并创建会话记录（会话与审计事件在同一事务提交）。连续失败达到阈值后进入等待期。</summary>
        public AuthResult Login(string employeeNo, string password)
        {
            employeeNo = (employeeNo ?? string.Empty).Trim();
            password = password ?? string.Empty;
            if (employeeNo.Length == 0) return Fail("请填写工号。");
            if (password.Length == 0) return Fail("请填写密码。");
            if (!PasswordPolicy.IsValidPin(password)) return Fail("密码必须为 6 位数字（0-9）。");

            return _db.Write((conn, tx) =>
            {
                string scope = LoginScope(employeeNo);
                DateTime now = _time.UtcNow;
                int remain = AuthThrottle.GetRemainingSeconds(conn, tx, scope, now);
                if (remain > 0)
                {
                    return new AuthResult
                    {
                        Success = false,
                        Throttled = true,
                        RetryAfterSeconds = remain,
                        Error = "连续失败次数过多，请稍后重试，" + remain + " 秒后可再次登录。"
                    };
                }

                var user = UserRepository.GetByEmployeeNo(conn, tx, employeeNo);
                if (user == null)
                {
                    int wait = AuthThrottle.RegisterFailure(conn, tx, scope, now);
                    return ThrottleFail("该工号尚未在本机注册，请先注册。", wait);
                }
                if (user.IsDisabled) return Fail("该账号已停用。");
                if (!PasswordHasher.Verify(password, user.PasswordSalt, user.PasswordHash, user.Pbkdf2Iterations))
                {
                    int wait = AuthThrottle.RegisterFailure(conn, tx, scope, now);
                    return ThrottleFail("密码错误，请重试。", wait);
                }
                AuthThrottle.Clear(conn, tx, scope);

                var credit = _time.CaptureForWrite(conn, tx);
                string sessionId = Guid.NewGuid().ToString("D");
                SessionRepository.Insert(conn, tx, new SessionRecord
                {
                    SessionId = sessionId,
                    UserId = user.UserId,
                    LoginAtUtc = credit.UtcText,
                    LoginOffsetMin = credit.OffsetMinutes
                });
                AuditRepository.Add(conn, tx, user.UserId, sessionId, "Login", "session", sessionId, null,
                    "登录成功", null, null, null, credit);
                return new AuthResult { Success = true, User = user, SessionId = sessionId };
            });
        }

        private static AuthResult ThrottleFail(string message, int waitSeconds)
        {
            if (waitSeconds <= 0) return Fail(message);
            return new AuthResult
            {
                Success = false,
                Throttled = true,
                RetryAfterSeconds = waitSeconds,
                Error = message + " 连续失败次数过多，请 " + waitSeconds + " 秒后重试。"
            };
        }

        private static AuthResult Fail(string message)
        {
            return new AuthResult { Success = false, Error = message };
        }
    }
}
