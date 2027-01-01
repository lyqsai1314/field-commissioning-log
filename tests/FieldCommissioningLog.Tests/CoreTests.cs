using System;
using System.Collections.Generic;
using System.Data.SQLite;
using FieldCommissioningLog.Data;
using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Tests
{
    public static class CoreTests
    {
        public static void Register(List<KeyValuePair<string, Action>> list)
        {
            list.Add(new KeyValuePair<string, Action>("密码哈希：PBKDF2-HMAC-SHA256 + 独立随机盐 + 校验", PasswordHasher_SaltedSha256));
            list.Add(new KeyValuePair<string, Action>("注册/登录：同机工号唯一，重复工号提示已存在且不覆盖原账号", Auth_DuplicateEmployeeNo));
            list.Add(new KeyValuePair<string, Action>("登录：错误密码被拒绝，密码不落明文", Auth_WrongPassword));
            list.Add(new KeyValuePair<string, Action>("会话：锁屏/解锁仅当前用户密码可用，记录锁定解锁登出时间", Session_LockUnlock));
            list.Add(new KeyValuePair<string, Action>("会话双超时：5 分钟空闲锁屏 + 60 分钟最长会话强制重登", Session_Timeouts));
            list.Add(new KeyValuePair<string, Action>("会话：休眠唤醒后按间隔重新计算空闲超时", Session_PowerResume));
            list.Add(new KeyValuePair<string, Action>("密码策略：仅接受 6 位数字（注册/登录/解锁一致），非数字或长度不符被拒绝", Auth_PinPolicy_SixDigits));
            list.Add(new KeyValuePair<string, Action>("登录节流：连续失败等待 30 秒起翻倍封顶 300 秒，倒计时取真实持久化状态，重开窗口不可绕过", Auth_Throttle_Login));
            list.Add(new KeyValuePair<string, Action>("登录节流：系统时间回拨不能缩短或绕过等待期，剩余秒数封顶 300 秒", Auth_Throttle_ClockRollback));
            list.Add(new KeyValuePair<string, Action>("解锁节流：解锁连续失败进入等待期并返回剩余秒数，成功清零，与登录节流互相隔离", Session_UnlockThrottle));
            list.Add(new KeyValuePair<string, Action>("单调会话：休眠不延长会话，短休眠不锁屏，跨休眠达到最长会话强制重登", Session_PowerResume_LongSleepForcesLogout));
            list.Add(new KeyValuePair<string, Action>("草稿隔离：草稿严格绑定 user_id，其他用户不可见/不可提交", Draft_Isolation));
            list.Add(new KeyValuePair<string, Action>("时间回拨：回拨时事件标记“时间异常”但不阻断现场操作", TimeRollback_FlagsAnomaly));
            list.Add(new KeyValuePair<string, Action>("时间回拨：启动检查检测当前 UTC 早于库内最近事件", TimeRollback_StartupCheck));
            list.Add(new KeyValuePair<string, Action>("SQLite：外键强制、WAL 已启用", Sqlite_ForeignKeyAndWal));
            list.Add(new KeyValuePair<string, Action>("事务：业务记录与审计事件同事务提交，失败一起回滚", Transaction_Rollback));
            list.Add(new KeyValuePair<string, Action>("发布数据目录：已保存的数据位置优先于 EXE 同级默认目录", DataPath_ConfiguredLocationPriority));
            list.Add(new KeyValuePair<string, Action>("发布数据目录：已保存位置丢失时不得静默创建空白数据库", DataPath_MissingConfiguredLocationMustPrompt));
            list.Add(new KeyValuePair<string, Action>("发布配置：已有 settings.ini 无法读取时必须停止，不能回退默认数据目录", Settings_LoadFailureMustNotFallback));
        }

        private static void DataPath_ConfiguredLocationPriority()
        {
            string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FieldLog_PathPriority_" + Guid.NewGuid().ToString("N"));
            string configured = System.IO.Path.Combine(root, "portable-data");
            string defaultDir = System.IO.Path.Combine(root, "exe", DataPathService.DataFolderName);
            try
            {
                System.IO.Directory.CreateDirectory(configured);
                System.IO.Directory.CreateDirectory(defaultDir);
                var settings = new AppSettings { DataDir = configured };
                string error;
                var paths = DataPathService.Resolve(settings, null, defaultDir, out error);
                AssertEx.True(paths != null, error);
                AssertEx.Equal(System.IO.Path.GetFullPath(configured), paths.DataDir,
                    "已保存的数据目录必须优先于 EXE 同级新默认目录，避免移动/升级程序后打开空白库");
            }
            finally
            {
                try { if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, true); } catch { }
            }
        }

        private static void DataPath_MissingConfiguredLocationMustPrompt()
        {
            string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FieldLog_PathMissing_" + Guid.NewGuid().ToString("N"));
            string missing = System.IO.Path.Combine(root, "old-data-location");
            string defaultDir = System.IO.Path.Combine(root, "exe", DataPathService.DataFolderName);
            try
            {
                System.IO.Directory.CreateDirectory(defaultDir);
                var settings = new AppSettings { DataDir = missing };
                bool prompted = false;
                string error;
                var paths = DataPathService.Resolve(settings, prompt =>
                {
                    prompted = true;
                    AssertEx.Contains("原数据目录", prompt);
                    return null;
                }, defaultDir, out error);
                AssertEx.True(prompted, "已配置目录丢失时必须提示用户重新定位");
                AssertEx.True(paths == null, "用户取消定位时不得切换到新的空白默认数据目录");
                AssertEx.False(string.IsNullOrWhiteSpace(error));
            }
            finally
            {
                try { if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, true); } catch { }
            }
        }

        private static void Settings_LoadFailureMustNotFallback()
        {
            string root = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "FieldLog_SettingsRead_" + Guid.NewGuid().ToString("N"));
            string config = System.IO.Path.Combine(root, "settings.ini");
            try
            {
                System.IO.Directory.CreateDirectory(root);
                System.IO.File.WriteAllText(config, "data_dir=C:\\FieldLog_Data");
                using (var locked = new System.IO.FileStream(config, System.IO.FileMode.Open, System.IO.FileAccess.ReadWrite, System.IO.FileShare.None))
                {
                    AssertEx.Throws<InvalidOperationException>(() => SettingsService.Load(config),
                        "已有配置文件无法读取时不能静默使用默认数据目录");
                }

                // File.Exists 对目录路径返回 false；配置路径异常时不能把它当成“配置不存在”。
                string directoryConfig = System.IO.Path.Combine(root, "settings-as-directory.ini");
                System.IO.Directory.CreateDirectory(directoryConfig);
                AssertEx.Throws<InvalidOperationException>(() => SettingsService.Load(directoryConfig),
                    "配置路径被同名目录占用时必须明确失败，不能回退默认数据目录");
            }
            finally
            {
                try { if (System.IO.Directory.Exists(root)) System.IO.Directory.Delete(root, true); } catch { }
            }
        }

        private static void PasswordHasher_SaltedSha256()
        {
            AssertEx.Equal("PBKDF2-HMAC-SHA256", PasswordHasher.AlgorithmName);
            AssertEx.Equal(100000, PasswordHasher.DefaultIterations);

            var h1 = PasswordHasher.Hash("123456", 2000);
            var h2 = PasswordHasher.Hash("123456", 2000);
            AssertEx.Equal("PBKDF2-HMAC-SHA256", h1.Algorithm);
            AssertEx.Equal(16, Convert.FromBase64String(h1.SaltBase64).Length, "盐长度应为 16 字节");
            AssertEx.Equal(32, Convert.FromBase64String(h1.HashBase64).Length, "派生结果应为 32 字节");
            AssertEx.NotEqual(h1.SaltBase64, h2.SaltBase64, "两次哈希必须使用独立随机盐");
            AssertEx.NotEqual(h1.HashBase64, h2.HashBase64, "不同盐应产生不同派生结果");
            AssertEx.False(h1.HashBase64.Contains("123456"), "哈希结果不能包含明文");
            AssertEx.True(PasswordHasher.Verify("123456", h1.SaltBase64, h1.HashBase64, h1.Iterations));
            AssertEx.False(PasswordHasher.Verify("654321", h1.SaltBase64, h1.HashBase64, h1.Iterations));
        }

        private static void Auth_DuplicateEmployeeNo()
        {
            using (var env = new TestEnv())
            {
                var r1 = env.S.Auth.Register("张三", "E1001", "工程部", "调试员", "123456", "123456");
                AssertEx.True(r1.Success, r1.Error);
                var r2 = env.S.Auth.Register("冒名者", "E1001", "其他部", "其他", "654321", "654321");
                AssertEx.False(r2.Success);
                AssertEx.True(r2.EmployeeNoExists, "重复工号应提示已存在并引导登录");
                AssertEx.Contains("已存在", r2.Error);

                // 原账号未被覆盖：原密码仍可登录，姓名/部门保持原值
                var loginOld = env.S.Auth.Login("E1001", "123456");
                AssertEx.True(loginOld.Success, "原账号密码应仍然有效");
                AssertEx.Equal("张三", loginOld.User.Name);
                AssertEx.Equal("工程部", loginOld.User.Department);
                var loginNew = env.S.Auth.Login("E1001", "654321");
                AssertEx.False(loginNew.Success, "重复注册的密码不得生效");
            }
        }

        private static void Auth_WrongPassword()
        {
            using (var env = new TestEnv())
            {
                var reg = env.S.Auth.Register("李四", "E1002", "质量部", "检验员", "246810", "246810");
                AssertEx.True(reg.Success, reg.Error);

                // 数据库中不得出现明文密码
                var stored = env.S.Db.Read(c => UserRepository.GetByEmployeeNo(c, null, "E1002"));
                AssertEx.NotEqual("246810", stored.PasswordHash);
                AssertEx.NotEqual("246810", stored.PasswordSalt);
                AssertEx.Equal(100000, stored.Pbkdf2Iterations);
                AssertEx.Equal("PBKDF2-HMAC-SHA256", stored.Pbkdf2Algorithm);

                AssertEx.False(env.S.Auth.Login("E1002", "000000").Success);
                AssertEx.False(env.S.Auth.Login("NOT-EXIST", "123456").Success);
                var ok = env.S.Auth.Login("E1002", "246810");
                AssertEx.True(ok.Success, ok.Error);
                AssertEx.False(string.IsNullOrEmpty(ok.SessionId));
            }
        }

        private static void Session_LockUnlock()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("王五", "E1003", "工程部", "调试工程师", "123456");
                env.S.Session.StartSession(user, sid);

                env.S.Session.Lock("手动锁屏");
                AssertEx.True(env.S.Session.IsLocked);

                string err;
                AssertEx.False(env.S.Session.Unlock("000000", out err), "错误密码不能解锁");
                AssertEx.True(err != null && err.Contains("密码错误"));
                AssertEx.True(env.S.Session.IsLocked, "解锁失败后仍保持锁定");

                AssertEx.True(env.S.Session.Unlock("123456", out err), "当前用户密码应可解锁");
                AssertEx.False(env.S.Session.IsLocked);

                env.S.Session.Logout("logout");
                AssertEx.False(env.S.Session.IsLoggedIn);

                var sessions = env.S.Db.Read(c => SessionRepository.ListAll(c, null));
                AssertEx.Equal(1, sessions.Count);
                AssertEx.True(sessions[0].LockAtUtc != null, "应记录锁定时间");
                AssertEx.True(sessions[0].UnlockAtUtc != null, "应记录解锁时间");
                AssertEx.True(sessions[0].LogoutAtUtc != null, "应记录登出时间");
                AssertEx.Equal("logout", sessions[0].EndReason);

                int auditCount = env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action IN ('Login','Lock','Unlock','Logout');"));
                AssertEx.True(auditCount >= 4, "登录/锁定/解锁/登出均应写审计事件，实际 " + auditCount);
            }
        }

        private static void Session_Timeouts()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("赵六", "E1004");
                env.S.Session.StartSession(user, sid);
                var t0 = env.Clock.UtcNow;

                AssertEx.Equal<string>(null, env.S.Session.EvaluateTimeout(4 * 60000u), "4 分钟空闲不应超时");
                AssertEx.Equal("idle", env.S.Session.EvaluateTimeout(5 * 60000u), "空闲满 5 分钟应判定 idle");
                AssertEx.Equal<string>(null, env.S.Session.EvaluateTimeout(0u), "未满 60 分钟不应判定 max_session");

                // 系统时间前拨不能缩短最长会话
                env.Clock.UtcNow = t0.AddHours(5);
                AssertEx.Equal<string>(null, env.S.Session.EvaluateTimeout(0u), "系统时间前拨不应影响单调会话计时");

                // 空闲超时自动锁屏
                env.S.Session.CheckTimeouts(5 * 60000u);
                AssertEx.True(env.S.Session.IsLocked, "空闲超时应自动锁屏");
                AssertEx.Contains("空闲", env.S.Session.LockReason);

                // 解锁后把系统时间回拨 6 小时，再推进单调时钟到 60 分钟 → 强制重登
                string err;
                AssertEx.True(env.S.Session.Unlock("123456", out err), err);
                env.Clock.UtcNow = t0.AddHours(-6);
                env.S.Session.AdvanceMonotonic(TimeSpan.FromMinutes(60));
                bool forced = false;
                env.S.Session.ForcedLogout += msg => { forced = true; };
                env.S.Session.CheckTimeouts(0u);
                AssertEx.True(forced, "最大会话时间按单调时钟计算，系统时间回拨不能延长");
                AssertEx.False(env.S.Session.IsLoggedIn, "强制重登后会话应结束");

                var sessions = env.S.Db.Read(c => SessionRepository.ListAll(c, null));
                AssertEx.Equal("timeout", sessions[0].EndReason);
            }
        }

        private static void Session_PowerResume()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("孙七", "E1005");
                env.S.Session.StartSession(user, sid);
                var t0 = env.Clock.UtcNow;
                env.S.Session.Tick(t0, 0u);
                // 模拟休眠 10 分钟后唤醒（按单调时钟推进）
                env.S.Session.OnPowerSuspend();
                env.S.Session.AdvanceMonotonic(TimeSpan.FromMinutes(10));
                env.S.Session.OnPowerResume(t0.AddMinutes(10));
                AssertEx.True(env.S.Session.IsLocked, "休眠间隔超过空闲阈值，唤醒后应立即锁定");
                AssertEx.Contains("休眠", env.S.Session.LockReason);
            }
        }

        private static void Auth_PinPolicy_SixDigits()
        {
            using (var env = new TestEnv())
            {
                AssertEx.Equal(6, PasswordPolicy.PinLength);
                AssertEx.True(PasswordPolicy.IsValidPin("012345"), "允许前导 0");
                AssertEx.True(PasswordPolicy.IsValidPin("999999"));
                string[] bad = { "", "12345", "1234567", "abcdef", "12345a", "12 345", "-12345", "12345\n", "１２３４５６" };
                foreach (var p in bad)
                {
                    AssertEx.False(PasswordPolicy.IsValidPin(p), "非 6 位半角数字不应通过：" + p);
                }
                foreach (var p in bad)
                {
                    var r = env.S.Auth.Register("张三", "E1010", "工程部", "调试工程师", p, p);
                    AssertEx.False(r.Success, "注册应拒绝非法密码：" + p);
                    AssertEx.Contains("6 位数字", r.Error);
                }
                var mismatch = env.S.Auth.Register("张三", "E1010", "工程部", "调试工程师", "012345", "123456");
                AssertEx.False(mismatch.Success, "两次输入不一致应被拒绝");
                var ok = env.S.Auth.Register("张三", "E1010", "工程部", "调试工程师", "012345", "012345");
                AssertEx.True(ok.Success, ok.Error);

                // 登录：非 6 位数字直接拒绝且不计入失败次数
                var badLogin = env.S.Auth.Login("E1010", "12345");
                AssertEx.False(badLogin.Success);
                AssertEx.Contains("6 位数字", badLogin.Error);
                AssertEx.False(badLogin.Throttled);
                AssertEx.Equal(0, env.S.Auth.GetLoginWaitSeconds("E1010"), "非法格式密码不增加失败计数");

                var good = env.S.Auth.Login("E1010", "012345");
                AssertEx.True(good.Success, good.Error);

                // 解锁：同样只接受 6 位数字
                env.S.Session.StartSession(good.User, good.SessionId);
                env.S.Session.Lock("手动锁定");
                string err;
                AssertEx.False(env.S.Session.Unlock("12ab56", out err), "解锁也要求 6 位数字");
                AssertEx.Contains("6 位数字", err);
                AssertEx.Equal(0, env.S.Session.GetUnlockWaitSeconds(), "格式错误不计入解锁失败次数");
                AssertEx.True(env.S.Session.Unlock("012345", out err), err);
            }
        }

        private static void Auth_Throttle_Login()
        {
            using (var env = new TestEnv())
            {
                var reg = env.S.Auth.Register("钱九", "E1020", "工程部", "调试工程师", "111111", "111111");
                AssertEx.True(reg.Success, reg.Error);

                // 前 4 次失败：仅提示密码错误，不等待
                for (int i = 1; i <= 4; i++)
                {
                    env.Clock.Advance(TimeSpan.FromSeconds(5));
                    var r = env.S.Auth.Login("E1020", "000000");
                    AssertEx.False(r.Success);
                    AssertEx.False(r.Throttled, "第 " + i + " 次失败不应节流");
                    AssertEx.Equal(0, r.RetryAfterSeconds);
                    AssertEx.Contains("密码错误", r.Error);
                    AssertEx.Equal(0, env.S.Auth.GetLoginWaitSeconds("E1020"));
                }

                // 第 5 次失败：进入 30 秒等待
                env.Clock.Advance(TimeSpan.FromSeconds(5));
                var fifth = env.S.Auth.Login("E1020", "000000");
                AssertEx.False(fifth.Success);
                AssertEx.True(fifth.Throttled, "第 5 次失败应进入等待期");
                AssertEx.Equal(30, fifth.RetryAfterSeconds);
                AssertEx.Contains("30 秒", fifth.Error);
                AssertEx.Equal(30, env.S.Auth.GetLoginWaitSeconds("E1020"));

                // 等待期内即使密码正确也被拒绝，且不重置/不累加失败计数
                env.Clock.Advance(TimeSpan.FromSeconds(10));
                var during = env.S.Auth.Login("E1020", "111111");
                AssertEx.False(during.Success, "等待期内正确密码也不放行");
                AssertEx.True(during.Throttled);
                AssertEx.Equal(20, during.RetryAfterSeconds);
                AssertEx.Contains("20 秒后可再次登录", during.Error);
                AssertEx.Equal(20, env.S.Auth.GetLoginWaitSeconds("E1020"), "倒计时取真实持久化状态");

                // 重新构造 AuthService（模拟关闭窗口/重开程序）：节流仍生效，无法绕过
                var auth2 = new AuthService(env.S.Db, env.S.Time);
                AssertEx.Equal(20, auth2.GetLoginWaitSeconds("E1020"));
                var reopen = auth2.Login("E1020", "111111");
                AssertEx.False(reopen.Success);
                AssertEx.True(reopen.Throttled);
                AssertEx.Equal(20, reopen.RetryAfterSeconds);

                // 等待结束自动恢复：可再次尝试
                env.Clock.Advance(TimeSpan.FromSeconds(20));
                AssertEx.Equal(0, auth2.GetLoginWaitSeconds("E1020"));
                // 第 6 次失败：等待翻倍为 60 秒
                var sixth = auth2.Login("E1020", "000000");
                AssertEx.True(sixth.Throttled);
                AssertEx.Equal(60, sixth.RetryAfterSeconds, "失败次数延续：30 → 60 秒");
                // 不等待而直接再试：仍返回当前剩余秒数
                var again = auth2.Login("E1020", "000000");
                AssertEx.True(again.Throttled);
                AssertEx.Equal(60, again.RetryAfterSeconds);
                env.Clock.Advance(TimeSpan.FromSeconds(60));
                var seventh = auth2.Login("E1020", "000000");
                AssertEx.Equal(120, seventh.RetryAfterSeconds);
                env.Clock.Advance(TimeSpan.FromSeconds(120));
                var eighth = auth2.Login("E1020", "000000");
                AssertEx.Equal(240, eighth.RetryAfterSeconds);
                env.Clock.Advance(TimeSpan.FromSeconds(240));
                var ninth = auth2.Login("E1020", "000000");
                AssertEx.Equal(300, ninth.RetryAfterSeconds, "等待封顶 300 秒");
                env.Clock.Advance(TimeSpan.FromSeconds(300));
                var tenth = auth2.Login("E1020", "000000");
                AssertEx.Equal(300, tenth.RetryAfterSeconds, "超过上限仍按 300 秒");

                // 等待结束并成功登录：节流清零
                env.Clock.Advance(TimeSpan.FromSeconds(300));
                AssertEx.Equal(0, auth2.GetLoginWaitSeconds("E1020"));
                var ok = auth2.Login("E1020", "111111");
                AssertEx.True(ok.Success, ok.Error);
                AssertEx.Equal(0, auth2.GetLoginWaitSeconds("E1020"));

                // 清零后重新计数：4 次失败不等待
                for (int i = 1; i <= 4; i++)
                {
                    env.Clock.Advance(TimeSpan.FromSeconds(3));
                    var r = auth2.Login("E1020", "000000");
                    AssertEx.False(r.Throttled, "清零后第 " + i + " 次失败不应节流");
                }
            }
        }

        private static void Auth_Throttle_ClockRollback()
        {
            using (var env = new TestEnv())
            {
                var reg = env.S.Auth.Register("孙十一", "E1031", "工程部", "调试工程师", "135790", "135790");
                AssertEx.True(reg.Success, reg.Error);

                // 进入 30 秒等待期
                for (int i = 1; i <= 5; i++)
                {
                    env.Clock.Advance(TimeSpan.FromSeconds(5));
                    env.S.Auth.Login("E1031", "000000");
                }
                AssertEx.Equal(30, env.S.Auth.GetLoginWaitSeconds("E1031"));
                env.Clock.Advance(TimeSpan.FromSeconds(10));

                // 系统时间回拨 10 分钟：等待期按落库的 locked_until 计算，不得被绕过；
                // 剩余秒数封顶为最大等待时长（300 秒），避免大幅回拨产生超长锁定。
                env.Clock.Advance(TimeSpan.FromMinutes(-10));
                int afterRollback = env.S.Auth.GetLoginWaitSeconds("E1031");
                AssertEx.True(afterRollback >= 20, "时间回拨后剩余等待不得小于回拨前的剩余等待（当前 " + afterRollback + " 秒）");
                AssertEx.True(afterRollback <= AuthThrottle.MaxWaitSeconds, "剩余秒数应封顶为最大等待时长");
                var blocked = env.S.Auth.Login("E1031", "135790");
                AssertEx.False(blocked.Success, "时间回拨后正确密码仍不得绕过等待期");
                AssertEx.True(blocked.Throttled);

                // 回拨后向前恢复到等待结束：自动解锁，不需要额外操作
                env.Clock.Advance(TimeSpan.FromMinutes(10));
                env.Clock.Advance(TimeSpan.FromSeconds(30));
                AssertEx.Equal(0, env.S.Auth.GetLoginWaitSeconds("E1031"));
                var ok = env.S.Auth.Login("E1031", "135790");
                AssertEx.True(ok.Success, ok.Error);
            }
        }

        private static void Session_UnlockThrottle()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("吴十", "E1030", "工程部", "调试工程师", "246810");
                env.S.Session.StartSession(user, sid);
                env.S.Session.Lock("手动锁屏");

                string err;
                int retry;
                for (int i = 1; i <= 4; i++)
                {
                    AssertEx.False(env.S.Session.Unlock("000000", out err, out retry));
                    AssertEx.Equal(0, retry, "第 " + i + " 次解锁失败不应等待");
                    AssertEx.Contains("密码错误", err);
                }
                AssertEx.False(env.S.Session.Unlock("000000", out err, out retry));
                AssertEx.Equal(30, retry, "第 5 次解锁失败进入 30 秒等待");
                AssertEx.Contains("30 秒", err);
                AssertEx.Equal(30, env.S.Session.GetUnlockWaitSeconds());
                AssertEx.True(env.S.Session.IsLocked);

                // 等待期内正确密码也不可解锁
                env.Clock.Advance(TimeSpan.FromSeconds(12));
                AssertEx.False(env.S.Session.Unlock("246810", out err, out retry));
                AssertEx.Equal(18, retry);
                AssertEx.Contains("18 秒", err);
                AssertEx.True(env.S.Session.IsLocked);
                AssertEx.Equal(18, env.S.Session.GetUnlockWaitSeconds());

                // 解锁节流与登录节流相互隔离
                AssertEx.Equal(0, env.S.Auth.GetLoginWaitSeconds("E1030"), "解锁失败不得影响登录节流");

                // 等待结束后正确密码可解锁，节流清零
                env.Clock.Advance(TimeSpan.FromSeconds(18));
                AssertEx.Equal(0, env.S.Session.GetUnlockWaitSeconds());
                AssertEx.True(env.S.Session.Unlock("246810", out err, out retry), err);
                AssertEx.Equal(0, retry);
                AssertEx.False(env.S.Session.IsLocked);
                AssertEx.Equal(0, env.S.Session.GetUnlockWaitSeconds());
                AssertEx.Equal(0L, env.S.Db.Read(c => Sql.Long(c, null, "SELECT COUNT(*) FROM auth_throttle WHERE scope LIKE 'unlock:%';")), "解锁成功后节流记录应清除");
            }
        }

        private static void Session_PowerResume_LongSleepForcesLogout()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("郑十一", "E1040");
                env.S.Session.StartSession(user, sid);
                var t0 = env.Clock.UtcNow;
                env.S.Session.Tick(t0, 0u);

                // 短休眠 2 分钟（未达 5 分钟空闲阈值）→ 唤醒后不锁屏
                env.S.Session.OnPowerSuspend();
                env.S.Session.AdvanceMonotonic(TimeSpan.FromMinutes(2));
                env.S.Session.OnPowerResume(t0.AddMinutes(2));
                AssertEx.False(env.S.Session.IsLocked, "短时间休眠唤醒不应锁屏");
                AssertEx.True(env.S.Session.IsLoggedIn);

                // 系统时间回拨 3 小时不能延长会话
                env.Clock.UtcNow = t0.AddHours(-3);
                env.S.Session.Tick(env.Clock.UtcNow, 0u);
                AssertEx.False(env.S.Session.IsLocked);
                AssertEx.True(env.S.Session.IsLoggedIn, "回拨系统时间不应结束会话");

                // 再休眠 58 分钟：单调总时长达到 60 分钟 → 唤醒后强制重登（休眠不暂停最长会话）
                env.S.Session.OnPowerSuspend();
                env.S.Session.AdvanceMonotonic(TimeSpan.FromMinutes(58));
                bool forced = false;
                env.S.Session.ForcedLogout += m => { forced = true; };
                env.S.Session.OnPowerResume(env.Clock.UtcNow.AddMinutes(58));
                AssertEx.True(forced, "跨休眠达到最长会话必须强制重登");
                AssertEx.False(env.S.Session.IsLoggedIn);
                AssertEx.False(env.S.Session.IsLocked);
                var sessions = env.S.Db.Read(c => SessionRepository.ListAll(c, null));
                AssertEx.Equal("timeout", sessions[0].EndReason);
            }
        }

        private static void Draft_Isolation()
        {
            using (var env = new TestEnv())
            {
                var a = env.NewUserAndLogin("用户A", "E2001");
                var b = env.NewUserAndLogin("用户B", "E2002");

                // 创建最小任务/条目
                string taskId, itemId;
                CreateTaskAndItem(env, a.user, a.sessionId, out taskId, out itemId);

                var draft = env.S.Drafts.SaveDraft(a.user.UserId, taskId, itemId, DraftContexts.ItemStatus, "{\"remark\":\"A 的未提交草稿\",\"status\":\"Abnormal\"}");
                AssertEx.True(draft != null);

                // 用户 A 自己能看到
                var own = env.S.Drafts.GetDraft(a.user.UserId, taskId, itemId, DraftContexts.ItemStatus);
                AssertEx.True(own != null, "本人应能恢复自己的草稿");
                AssertEx.Equal("{\"remark\":\"A 的未提交草稿\",\"status\":\"Abnormal\"}", own.Payload);

                // 用户 B 看不到
                AssertEx.True(env.S.Drafts.GetDraft(b.user.UserId, taskId, itemId, DraftContexts.ItemStatus) == null, "其他用户不得读取草稿");
                AssertEx.Equal(0, env.S.Drafts.ListDrafts(b.user.UserId, taskId).Count, "其他用户草稿列表应为空");

                // 用户 B 不能提交/删除 A 的草稿
                AssertEx.False(env.S.Drafts.OwnsDraft(b.user.UserId, draft.DraftId), "B 不应拥有 A 的草稿");
                AssertEx.False(env.S.Drafts.SubmitAndDeleteDraft(b.user.UserId, draft.DraftId), "B 不能提交 A 的草稿");
                AssertEx.True(env.S.Drafts.GetDraft(a.user.UserId, taskId, itemId, DraftContexts.ItemStatus) != null, "A 的草稿应仍存在");

                // A 可提交（删除）自己的草稿
                AssertEx.True(env.S.Drafts.SubmitAndDeleteDraft(a.user.UserId, draft.DraftId));
                AssertEx.True(env.S.Drafts.GetDraft(a.user.UserId, taskId, itemId, DraftContexts.ItemStatus) == null);
            }
        }

        private static void TimeRollback_FlagsAnomaly()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("时间测试", "E3001");
                string taskId, itemId;
                CreateTaskAndItem(env, user, sid, out taskId, out itemId);

                var t0 = env.Clock.UtcNow; // 2026-12-30T02:00:00Z
                string ev1 = env.S.Execution.SetStatus(user, sid, itemId, ItemStatus.Completed, "正常时间完成", false);
                var e1 = env.S.Tasks.ListItemEvents(itemId).Find(x => x.EventId == ev1);
                AssertEx.False(e1.IsTimeAnomaly, "正常时间不应标记异常");

                // 系统时间回拨 1 小时
                env.Clock.UtcNow = t0.AddHours(-1);
                string ev2 = env.S.Execution.SetStatus(user, sid, itemId, ItemStatus.NotCompleted, "回拨后的记录", false);
                var e2 = env.S.Tasks.ListItemEvents(itemId).Find(x => x.EventId == ev2);
                AssertEx.True(e2 != null, "回拨时现场操作不应被阻断");
                AssertEx.True(e2.IsTimeAnomaly, "回拨后的事件应标记时间异常");

                bool auditFlagged = env.S.Db.Read(c => Sql.Int(c, null,
                    "SELECT COUNT(*) FROM audit_events WHERE action = 'StatusChange' AND is_time_anomaly = 1;") >= 1);
                AssertEx.True(auditFlagged, "回拨后的审计事件也应标记时间异常");

                // 时间恢复后不再标记
                env.Clock.UtcNow = t0.AddHours(2);
                string ev3 = env.S.Execution.SetStatus(user, sid, itemId, ItemStatus.Completed, "时间恢复后补做完成", false);
                var e3 = env.S.Tasks.ListItemEvents(itemId).Find(x => x.EventId == ev3);
                AssertEx.False(e3.IsTimeAnomaly, "时间恢复后不应标记异常");
                // 补做保留原未完成记录：状态事件应为 3 条（ImportAdd 另计 1 条）
                AssertEx.Equal(3, System.Linq.Enumerable.Count(env.S.Tasks.ListItemEvents(itemId), e => e.EventType == ItemEventTypes.StatusChange), "补做不应覆盖旧事件");
                AssertEx.Equal(4, env.S.Tasks.ListItemEvents(itemId).Count, "ImportAdd + 3 条状态事件");
            }
        }

        private static void TimeRollback_StartupCheck()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("启动检查", "E3002");
                var normal = env.S.Time.CheckAtStartup();
                AssertEx.False(normal.IsAnomaly, "正常时间启动不应判异常");

                env.Clock.UtcNow = env.Clock.UtcNow.AddHours(-3);
                var check = env.S.Time.CheckAtStartup();
                AssertEx.True(check.IsAnomaly, "启动时当前 UTC 早于库内最近事件 UTC 应判时间异常");
                AssertEx.True(check.DiffSeconds > 0);
                bool flagged = env.S.Db.Read(c => Sql.Int(c, null,
                    "SELECT COUNT(*) FROM audit_events WHERE action = 'TimeAnomalyDetected' AND is_time_anomaly = 1;") == 1);
                AssertEx.True(flagged, "启动异常应写入带标记的审计事件");
            }
        }

        private static void Sqlite_ForeignKeyAndWal()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("外键测试", "E3003");
                AssertEx.True(env.S.DbInit.WalEnabled, "应启用 WAL");

                // 每个连接都要开启外键：新开连接直接插入非法外键必须失败
                AssertEx.Throws<SQLiteException>(() =>
                {
                    env.S.Db.Write((c, t) =>
                    {
                        ItemRepository.Insert(c, t, new TaskItem
                        {
                            TaskItemId = Guid.NewGuid().ToString("D"),
                            TaskId = "no-such-task-id",
                            CheckCode = "X-1",
                            ItemName = "外键非法",
                            Source = ItemSources.Excel,
                            IsActive = true,
                            Version = 1,
                            CreatedBy = user.UserId,
                            CreatedAtUtc = TimeText.ToUtcText(env.Clock.UtcNow),
                            CreatedAtOffsetMin = 480
                        });
                    });
                }, "外键约束应拦截不存在的 task_id");

                // 同一工号 UNIQUE
                AssertEx.Throws<SQLiteException>(() =>
                {
                    env.S.Db.Write((c, t) =>
                    {
                        UserRepository.Insert(c, t, new User
                        {
                            UserId = Guid.NewGuid().ToString("D"),
                            Name = "重复工号",
                            EmployeeNo = "E3003",
                            PasswordHash = "x",
                            PasswordSalt = "y",
                            Pbkdf2Iterations = 1,
                            Pbkdf2Algorithm = "x",
                            CreatedAtUtc = TimeText.ToUtcText(env.Clock.UtcNow),
                            CreatedAtOffsetMin = 480
                        });
                    });
                });
            }
        }

        private static void Transaction_Rollback()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("事务测试", "E3004");
                int usersBefore = env.S.Tasks.ListUsers().Count;
                AssertEx.Throws<InvalidOperationException>(() =>
                {
                    env.S.Db.Write((c, t) =>
                    {
                        UserRepository.Insert(c, t, new User
                        {
                            UserId = Guid.NewGuid().ToString("D"),
                            Name = "回滚用户",
                            EmployeeNo = "E-ROLLBACK",
                            Department = "",
                            Position = "",
                            PasswordHash = "h",
                            PasswordSalt = "s",
                            Pbkdf2Iterations = 1,
                            Pbkdf2Algorithm = "x",
                            CreatedAtUtc = TimeText.ToUtcText(env.Clock.UtcNow),
                            CreatedAtOffsetMin = 480
                        });
                        AuditRepository.Add(c, t, user.UserId, sid, "RollbackProbe", "user", "", null, "should rollback", null, null, null,
                            new TimeCredit { UtcNow = env.Clock.UtcNow, OffsetMinutes = 480 });
                        throw new InvalidOperationException("故意失败");
                    });
                });

                AssertEx.Equal(usersBefore, env.S.Tasks.ListUsers().Count, "事务失败后业务数据应回滚");
                int probe = env.S.Db.Read(c => Sql.Int(c, null, "SELECT COUNT(*) FROM audit_events WHERE action = 'RollbackProbe';"));
                AssertEx.Equal(0, probe, "事务失败后审计事件也应一起回滚");
            }
        }

        private static void CreateTaskAndItem(TestEnv env, User user, string sid, out string taskId, out string itemId)
        {
            string xlsx = System.IO.Path.Combine(env.Root, "mini_" + Guid.NewGuid().ToString("N") + ".xlsx");
            TestExcelFactory.WriteStandardTemplate(xlsx, "T-001", "最小任务", "V1",
                new[] { new[] { "SW-001", "电工", "软件", "确认软件版本", "与清单一致", "是", "1", "" } });
            var preview = env.S.ExcelImport.ParseFile(xlsx);
            AssertEx.False(preview.HasBlockingErrors, "测试模板解析失败");
            var result = env.S.Import.Commit(preview, new ImportOptions { Mode = ImportModes.NewTask, TaskInfoOverride = preview.TaskInfo }, user, sid, null);
            taskId = result.TaskId;
            var items = env.S.Tasks.ListItems(taskId);
            AssertEx.Equal(1, items.Count);
            itemId = items[0].TaskItemId;
        }
    }
}
