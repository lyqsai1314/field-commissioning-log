using System;
using System.Collections.Generic;
using System.Data.SQLite;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Data
{
    public static class UserRepository
    {
        private const string Cols = "user_id, name, employee_no, department, position, password_hash, password_salt, pbkdf2_iterations, pbkdf2_algorithm, is_disabled, created_at_utc, created_at_offset_min";

        private static User Map(SQLiteDataReader r)
        {
            return new User
            {
                UserId = r.S("user_id"),
                Name = r.S("name"),
                EmployeeNo = r.S("employee_no"),
                Department = r.S("department"),
                Position = r.S("position"),
                PasswordHash = r.S("password_hash"),
                PasswordSalt = r.S("password_salt"),
                Pbkdf2Iterations = r.I("pbkdf2_iterations"),
                Pbkdf2Algorithm = r.S("pbkdf2_algorithm"),
                IsDisabled = r.B("is_disabled"),
                CreatedAtUtc = r.S("created_at_utc"),
                CreatedAtOffsetMin = r.I("created_at_offset_min")
            };
        }

        public static User GetById(SQLiteConnection c, SQLiteTransaction t, string userId)
        {
            var list = Sql.Query(c, t, "SELECT " + Cols + " FROM users WHERE user_id = @id;", Map, ("@id", userId));
            return list.Count > 0 ? list[0] : null;
        }

        public static User GetByEmployeeNo(SQLiteConnection c, SQLiteTransaction t, string employeeNo)
        {
            var list = Sql.Query(c, t, "SELECT " + Cols + " FROM users WHERE employee_no = @no;", Map, ("@no", employeeNo));
            return list.Count > 0 ? list[0] : null;
        }

        public static List<User> ListAll(SQLiteConnection c, SQLiteTransaction t)
        {
            return Sql.Query(c, t, "SELECT " + Cols + " FROM users ORDER BY created_at_utc;", Map);
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, User u)
        {
            Sql.Exec(c, t,
                "INSERT INTO users(user_id, name, employee_no, department, position, password_hash, password_salt, pbkdf2_iterations, pbkdf2_algorithm, is_disabled, created_at_utc, created_at_offset_min) " +
                "VALUES(@id, @name, @no, @dept, @pos, @hash, @salt, @iter, @alg, @dis, @at, @off);",
                ("@id", u.UserId), ("@name", u.Name), ("@no", u.EmployeeNo), ("@dept", u.Department ?? string.Empty),
                ("@pos", u.Position ?? string.Empty), ("@hash", u.PasswordHash), ("@salt", u.PasswordSalt),
                ("@iter", u.Pbkdf2Iterations), ("@alg", u.Pbkdf2Algorithm), ("@dis", u.IsDisabled ? 1 : 0),
                ("@at", u.CreatedAtUtc), ("@off", u.CreatedAtOffsetMin));
        }

        public static void SetDisabled(SQLiteConnection c, SQLiteTransaction t, string userId, bool disabled)
        {
            Sql.Exec(c, t, "UPDATE users SET is_disabled = @d WHERE user_id = @id;", ("@d", disabled ? 1 : 0), ("@id", userId));
        }
    }

    public static class SessionRepository
    {
        private static SessionRecord Map(SQLiteDataReader r)
        {
            return new SessionRecord
            {
                SessionId = r.S("session_id"),
                UserId = r.S("user_id"),
                LoginAtUtc = r.S("login_at_utc"),
                LoginOffsetMin = r.I("login_offset_min"),
                LogoutAtUtc = r.S("logout_at_utc"),
                LogoutOffsetMin = r.NI("logout_offset_min"),
                LockAtUtc = r.S("lock_at_utc"),
                LockOffsetMin = r.NI("lock_offset_min"),
                UnlockAtUtc = r.S("unlock_at_utc"),
                UnlockOffsetMin = r.NI("unlock_offset_min"),
                EndReason = r.S("end_reason")
            };
        }

        public static void Insert(SQLiteConnection c, SQLiteTransaction t, SessionRecord s)
        {
            Sql.Exec(c, t,
                "INSERT INTO sessions(session_id, user_id, login_at_utc, login_offset_min) VALUES(@id, @uid, @at, @off);",
                ("@id", s.SessionId), ("@uid", s.UserId), ("@at", s.LoginAtUtc), ("@off", s.LoginOffsetMin));
        }

        public static void RecordLock(SQLiteConnection c, SQLiteTransaction t, string sessionId, string utc, int offset)
        {
            Sql.Exec(c, t, "UPDATE sessions SET lock_at_utc = @at, lock_offset_min = @off WHERE session_id = @id;",
                ("@at", utc), ("@off", offset), ("@id", sessionId));
        }

        public static void RecordUnlock(SQLiteConnection c, SQLiteTransaction t, string sessionId, string utc, int offset)
        {
            Sql.Exec(c, t, "UPDATE sessions SET unlock_at_utc = @at, unlock_offset_min = @off WHERE session_id = @id;",
                ("@at", utc), ("@off", offset), ("@id", sessionId));
        }

        public static void RecordLogout(SQLiteConnection c, SQLiteTransaction t, string sessionId, string utc, int offset, string reason)
        {
            Sql.Exec(c, t, "UPDATE sessions SET logout_at_utc = @at, logout_offset_min = @off, end_reason = @r WHERE session_id = @id;",
                ("@at", utc), ("@off", offset), ("@r", reason ?? string.Empty), ("@id", sessionId));
        }

        public static List<SessionRecord> ListAll(SQLiteConnection c, SQLiteTransaction t)
        {
            return Sql.Query(c, t, "SELECT * FROM sessions ORDER BY login_at_utc;", Map);
        }

        public static List<SessionRecord> ListByUser(SQLiteConnection c, SQLiteTransaction t, string userId)
        {
            return Sql.Query(c, t, "SELECT * FROM sessions WHERE user_id = @u ORDER BY login_at_utc;", Map, ("@u", userId));
        }
    }

    public static class AuditRepository
    {
        public static void Add(SQLiteConnection c, SQLiteTransaction t, string userId, string sessionId, string action,
            string entityType, string entityId, string taskId, string detail, string oldValue, string newValue, string reason, TimeCredit time)
        {
            Sql.Exec(c, t,
                "INSERT INTO audit_events(audit_id, user_id, session_id, action, entity_type, entity_id, task_id, detail, old_value, new_value, reason, occurred_at_utc, occurred_at_offset_min, is_time_anomaly) " +
                "VALUES(@id, @uid, @sid, @act, @et, @eid, @tid, @detail, @old, @new, @reason, @at, @off, @anom);",
                ("@id", Guid.NewGuid().ToString("D")), ("@uid", userId), ("@sid", sessionId), ("@act", action),
                ("@et", entityType ?? string.Empty), ("@eid", entityId ?? string.Empty), ("@tid", taskId),
                ("@detail", detail ?? string.Empty), ("@old", oldValue), ("@new", newValue), ("@reason", reason),
                ("@at", time.UtcText), ("@off", time.OffsetMinutes), ("@anom", time.IsAnomaly ? 1 : 0));
        }
    }
}
