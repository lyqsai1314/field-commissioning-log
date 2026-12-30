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
            list.Add(new KeyValuePair<string, Action>("草稿隔离：草稿严格绑定 user_id，其他用户不可见/不可提交", Draft_Isolation));
            list.Add(new KeyValuePair<string, Action>("时间回拨：回拨时事件标记“时间异常”但不阻断现场操作", TimeRollback_FlagsAnomaly));
            list.Add(new KeyValuePair<string, Action>("时间回拨：启动检查检测当前 UTC 早于库内最近事件", TimeRollback_StartupCheck));
            list.Add(new KeyValuePair<string, Action>("SQLite：外键强制、WAL 已启用", Sqlite_ForeignKeyAndWal));
            list.Add(new KeyValuePair<string, Action>("事务：业务记录与审计事件同事务提交，失败一起回滚", Transaction_Rollback));
        }

        private static void PasswordHasher_SaltedSha256()
        {
            AssertEx.Equal("PBKDF2-HMAC-SHA256", PasswordHasher.AlgorithmName);
            AssertEx.Equal(100000, PasswordHasher.DefaultIterations);

            var h1 = PasswordHasher.Hash("Abc12345", 2000);
            var h2 = PasswordHasher.Hash("Abc12345", 2000);
            AssertEx.Equal("PBKDF2-HMAC-SHA256", h1.Algorithm);
            AssertEx.Equal(16, Convert.FromBase64String(h1.SaltBase64).Length, "盐长度应为 16 字节");
            AssertEx.Equal(32, Convert.FromBase64String(h1.HashBase64).Length, "派生结果应为 32 字节");
            AssertEx.NotEqual(h1.SaltBase64, h2.SaltBase64, "两次哈希必须使用独立随机盐");
            AssertEx.NotEqual(h1.HashBase64, h2.HashBase64, "不同盐应产生不同派生结果");
            AssertEx.False(h1.HashBase64.Contains("Abc12345"), "哈希结果不能包含明文");
            AssertEx.True(PasswordHasher.Verify("Abc12345", h1.SaltBase64, h1.HashBase64, h1.Iterations));
            AssertEx.False(PasswordHasher.Verify("Abc12346", h1.SaltBase64, h1.HashBase64, h1.Iterations));
        }

        private static void Auth_DuplicateEmployeeNo()
        {
            using (var env = new TestEnv())
            {
                var r1 = env.S.Auth.Register("张三", "E1001", "工程部", "调试员", "pass1234", "pass1234");
                AssertEx.True(r1.Success, r1.Error);
                var r2 = env.S.Auth.Register("冒名者", "E1001", "其他部", "其他", "other999", "other999");
                AssertEx.False(r2.Success);
                AssertEx.True(r2.EmployeeNoExists, "重复工号应提示已存在并引导登录");
                AssertEx.Contains("已存在", r2.Error);

                // 原账号未被覆盖：原密码仍可登录，姓名/部门保持原值
                var loginOld = env.S.Auth.Login("E1001", "pass1234");
                AssertEx.True(loginOld.Success, "原账号密码应仍然有效");
                AssertEx.Equal("张三", loginOld.User.Name);
                AssertEx.Equal("工程部", loginOld.User.Department);
                var loginNew = env.S.Auth.Login("E1001", "other999");
                AssertEx.False(loginNew.Success, "重复注册的密码不得生效");
            }
        }

        private static void Auth_WrongPassword()
        {
            using (var env = new TestEnv())
            {
                var reg = env.S.Auth.Register("李四", "E1002", "质量部", "检验员", "Secret#9", "Secret#9");
                AssertEx.True(reg.Success, reg.Error);

                // 数据库中不得出现明文密码
                var stored = env.S.Db.Read(c => UserRepository.GetByEmployeeNo(c, null, "E1002"));
                AssertEx.NotEqual("Secret#9", stored.PasswordHash);
                AssertEx.NotEqual("Secret#9", stored.PasswordSalt);
                AssertEx.Equal(100000, stored.Pbkdf2Iterations);
                AssertEx.Equal("PBKDF2-HMAC-SHA256", stored.Pbkdf2Algorithm);

                AssertEx.False(env.S.Auth.Login("E1002", "wrong-pass").Success);
                AssertEx.False(env.S.Auth.Login("NOT-EXIST", "x").Success);
                var ok = env.S.Auth.Login("E1002", "Secret#9");
                AssertEx.True(ok.Success, ok.Error);
                AssertEx.False(string.IsNullOrEmpty(ok.SessionId));
            }
        }

        private static void Session_LockUnlock()
        {
            using (var env = new TestEnv())
            {
                var (user, sid) = env.NewUserAndLogin("王五", "E1003", "工程部", "调试工程师", "pass1234");
                env.S.Session.StartSession(user, sid);

                env.S.Session.Lock("手动锁屏");
                AssertEx.True(env.S.Session.IsLocked);

                string err;
                AssertEx.False(env.S.Session.Unlock("bad-password", out err), "错误密码不能解锁");
                AssertEx.True(err != null && err.Contains("密码错误"));
                AssertEx.True(env.S.Session.IsLocked, "解锁失败后仍保持锁定");

                AssertEx.True(env.S.Session.Unlock("pass1234", out err), "当前用户密码应可解锁");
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

                AssertEx.Equal<string>(null, env.S.Session.EvaluateTimeout(t0.AddMinutes(4), 4 * 60000u), "4 分钟不应超时");
                AssertEx.Equal("idle", env.S.Session.EvaluateTimeout(t0.AddMinutes(1), 5 * 60000u), "空闲满 5 分钟应判定 idle");
                AssertEx.Equal("max_session", env.S.Session.EvaluateTimeout(t0.AddMinutes(60), 0u), "满 60 分钟应判定 max_session");

                // 空闲超时自动锁屏
                env.S.Session.CheckTimeouts(t0.AddMinutes(5), 5 * 60000u);
                AssertEx.True(env.S.Session.IsLocked, "空闲超时应自动锁屏");
                AssertEx.Contains("空闲", env.S.Session.LockReason);

                // 解锁后推进到 60 分钟 → 强制重登（结束会话）
                string err;
                AssertEx.True(env.S.Session.Unlock("pass1234", out err), err);
                env.Clock.UtcNow = t0.AddMinutes(60);
                bool forced = false;
                env.S.Session.ForcedLogout += msg => { forced = true; };
                env.S.Session.CheckTimeouts(t0.AddMinutes(60), 0u);
                AssertEx.True(forced, "最长会话超时应触发强制重登");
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
                // 模拟休眠 10 分钟后唤醒
                env.S.Session.OnPowerSuspend();
                env.S.Session.OnPowerResume(t0.AddMinutes(10));
                AssertEx.True(env.S.Session.IsLocked, "休眠间隔超过空闲阈值，唤醒后应立即锁定");
                AssertEx.Contains("休眠", env.S.Session.LockReason);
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
