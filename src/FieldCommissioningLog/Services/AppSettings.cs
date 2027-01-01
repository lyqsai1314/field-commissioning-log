using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FieldCommissioningLog.Services
{
    /// <summary>用户级配置（%LOCALAPPDATA%\FieldCommissioningLog\settings.ini，纯文本，不写注册表）。</summary>
    public sealed class AppSettings
    {
        public string DataDir { get; set; }
        public int IdleTimeoutMinutes { get; set; }
        public int MaxSessionMinutes { get; set; }
        /// <summary>归档签名证书指纹（仅公钥定位信息，绝不含私钥/口令）。为空表示未配置证书：仅哈希完整性。</summary>
        public string ArchiveSigningThumbprint { get; set; }
        /// <summary>签名证书所在 Windows 证书存储：CurrentUser 或 LocalMachine（私钥由证书存储/受控签名环境管理）。</summary>
        public string ArchiveSigningStore { get; set; }

        public AppSettings()
        {
            DataDir = string.Empty;
            IdleTimeoutMinutes = 5;
            MaxSessionMinutes = 60;
            ArchiveSigningThumbprint = string.Empty;
            ArchiveSigningStore = "CurrentUser";
        }
    }

    public static class SettingsService
    {
        public const int MinIdleMinutes = 1;
        public const int MaxIdleMinutes = 120;
        public const int MinSessionMinutes = 5;
        public const int MaxSessionMinutes = 720;

        public static string ConfigDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FieldCommissioningLog"); }
        }

        public static string ConfigPath
        {
            get { return Path.Combine(ConfigDir, "settings.ini"); }
        }

        public static AppSettings Load()
        {
            return Load(ConfigPath);
        }

        /// <summary>从指定配置文件读取设置；配置文件存在但无法读取时必须显式失败，不能静默退回默认数据目录。</summary>
        public static AppSettings Load(string configPath)
        {
            var s = new AppSettings();
            // File.Exists 在权限不足等 I/O 错误时也可能返回 false；不能据此把“无法访问配置”误判成“首次运行”。
            // GetAttributes 能区分真正不存在与读取失败，并额外拒绝同名目录。
            try
            {
                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(configPath);
                }
                catch (FileNotFoundException)
                {
                    return s;
                }
                catch (DirectoryNotFoundException)
                {
                    return s;
                }
                if ((attributes & FileAttributes.Directory) != 0)
                    throw new InvalidOperationException("读取用户配置失败，配置路径实际是一个目录。配置文件：" + configPath);
            }
            catch (InvalidOperationException) { throw; }
            catch (Exception ex)
            {
                throw new InvalidOperationException("检查用户配置失败，程序已停止启动以避免误用默认空白数据目录。配置文件：" + configPath, ex);
            }

            try
            {
                foreach (var line in File.ReadAllLines(configPath, Encoding.UTF8))
                {
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;
                    string k = line.Substring(0, idx).Trim().ToLowerInvariant();
                    string v = line.Substring(idx + 1).Trim();
                    if (k == "data_dir") s.DataDir = v;
                    else if (k == "idle_timeout_minutes") { int n; if (int.TryParse(v, out n)) s.IdleTimeoutMinutes = Clamp(n, MinIdleMinutes, MaxIdleMinutes); }
                    else if (k == "max_session_minutes") { int n; if (int.TryParse(v, out n)) s.MaxSessionMinutes = Clamp(n, MinSessionMinutes, MaxSessionMinutes); }
                    else if (k == "archive_signing_thumbprint") s.ArchiveSigningThumbprint = v;
                    else if (k == "archive_signing_store") s.ArchiveSigningStore = string.Equals(v, "LocalMachine", StringComparison.OrdinalIgnoreCase) ? "LocalMachine" : "CurrentUser";
                }
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("读取用户配置失败，程序已停止启动以避免误用默认空白数据目录。配置文件：" + configPath, ex);
            }
            s.IdleTimeoutMinutes = Clamp(s.IdleTimeoutMinutes <= 0 ? 5 : s.IdleTimeoutMinutes, MinIdleMinutes, MaxIdleMinutes);
            s.MaxSessionMinutes = Clamp(s.MaxSessionMinutes <= 0 ? 60 : s.MaxSessionMinutes, MinSessionMinutes, MaxSessionMinutes);
            return s;
        }

        public static bool Save(AppSettings s)
        {
            if (s == null) return false;
            string tempPath = null;
            try
            {
                Directory.CreateDirectory(ConfigDir);
                var sb = new StringBuilder();
                sb.AppendLine("data_dir=" + (s.DataDir ?? string.Empty));
                sb.AppendLine("idle_timeout_minutes=" + Clamp(s.IdleTimeoutMinutes, MinIdleMinutes, MaxIdleMinutes));
                sb.AppendLine("max_session_minutes=" + Clamp(s.MaxSessionMinutes, MinSessionMinutes, MaxSessionMinutes));
                sb.AppendLine("archive_signing_thumbprint=" + (s.ArchiveSigningThumbprint ?? string.Empty));
                sb.AppendLine("archive_signing_store=" + (string.Equals(s.ArchiveSigningStore, "LocalMachine", StringComparison.OrdinalIgnoreCase) ? "LocalMachine" : "CurrentUser"));

                // 先完整写入同目录临时文件，再原子替换，避免进程中断留下半截 settings.ini。
                tempPath = ConfigPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, sb.ToString(), new UTF8Encoding(false));
                if (File.Exists(ConfigPath))
                    File.Replace(tempPath, ConfigPath, null);
                else
                    File.Move(tempPath, ConfigPath);
                tempPath = null;
                return true;
            }
            catch (Exception ex)
            {
                try { LogService.Warn("保存用户配置失败：" + ex.Message); } catch { }
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath))
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                }
            }
        }

        private static int Clamp(int v, int min, int max) { return v < min ? min : (v > max ? max : v); }
    }

    /// <summary>数据目录布局：FieldLog_Data/{fieldlog.db, Attachments/, Reports/, Backups/, Logs/}。</summary>
    public sealed class AppPaths
    {
        public string DataDir { get; set; }
        public string DbPath { get; set; }
        public string AttachmentsDir { get; set; }
        public string ReportsDir { get; set; }
        public string BackupsDir { get; set; }
        public string LogsDir { get; set; }
        public string ArchivesDir { get; set; }
        public string TrustedCertsDir { get; set; }

        public static AppPaths ForDataDir(string dataDir)
        {
            string full = Path.GetFullPath(dataDir);
            var p = new AppPaths
            {
                DataDir = full,
                DbPath = Path.Combine(full, "fieldlog.db"),
                AttachmentsDir = Path.Combine(full, "Attachments"),
                ReportsDir = Path.Combine(full, "Reports"),
                BackupsDir = Path.Combine(full, "Backups"),
                LogsDir = Path.Combine(full, "Logs"),
                ArchivesDir = Path.Combine(full, "Archives"),
                TrustedCertsDir = Path.Combine(full, "TrustedCerts")
            };
            Directory.CreateDirectory(p.DataDir);
            Directory.CreateDirectory(p.AttachmentsDir);
            Directory.CreateDirectory(p.ReportsDir);
            Directory.CreateDirectory(p.BackupsDir);
            Directory.CreateDirectory(p.LogsDir);
            Directory.CreateDirectory(p.ArchivesDir);
            Directory.CreateDirectory(p.TrustedCertsDir);
            return p;
        }
    }

    public static class DataPathService
    {
        public const string DataFolderName = "FieldLog_Data";

        public static string DefaultDataDir
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, DataFolderName); }
        }

        /// <summary>尝试在指定目录创建完整数据目录结构并验证可写。</summary>
        public static bool TryPrepare(string dir)
        {
            if (string.IsNullOrWhiteSpace(dir)) return false;
            try
            {
                var paths = AppPaths.ForDataDir(dir);
                string probe = Path.Combine(paths.DataDir, ".write_test_" + Guid.NewGuid().ToString("N") + ".tmp");
                File.WriteAllText(probe, "ok");
                File.Delete(probe);
                return true;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 解析数据目录：已有用户配置时优先使用已保存位置；仅首次运行使用 EXE 同级 FieldLog_Data。
        /// 已保存位置不可用时要求用户重新定位并持久化设置。返回 null 表示用户取消或无法安全保存配置。
        /// </summary>
        public static AppPaths Resolve(AppSettings settings, Func<string, string> askFolder, out string error)
        {
            return Resolve(settings, askFolder, DefaultDataDir, out error);
        }

        /// <summary>
        /// 解析数据目录。已保存的用户数据位置优先于 EXE 同级默认目录；
        /// 若已保存位置丢失或不可写，必须让用户重新定位，不能静默创建空白默认库掩盖原数据。
        /// </summary>
        public static AppPaths Resolve(AppSettings settings, Func<string, string> askFolder, string defaultDir, out string error)
        {
            error = null;
            bool hasConfiguredDir = settings != null && !string.IsNullOrWhiteSpace(settings.DataDir);
            if (hasConfiguredDir)
            {
                string configured = settings.DataDir.Trim();
                if (Directory.Exists(configured) && TryPrepare(configured))
                    return AppPaths.ForDataDir(configured);
                error = "上次使用的数据目录当前不可用：" + configured;
            }
            else if (TryPrepare(defaultDir))
            {
                return AppPaths.ForDataDir(defaultDir);
            }

            if (askFolder != null)
            {
                string prompt = hasConfiguredDir
                    ? "上次使用的数据目录不可用。请定位到原数据目录的上级可写位置，或选择新的数据目录位置；程序不会自动创建空白数据库替代原数据。"
                    : "程序所在目录不可写，请选择可写的数据目录（将创建 FieldLog_Data 结构）：";
                string chosen = askFolder(prompt);
                if (!string.IsNullOrWhiteSpace(chosen))
                {
                    string target = Path.Combine(chosen, DataFolderName);
                    if (TryPrepare(target))
                    {
                        if (settings != null)
                        {
                            settings.DataDir = target;
                            if (!SettingsService.Save(settings))
                            {
                                error = "数据目录已创建，但无法保存其位置设置。为避免下次启动时误用其他空白目录，本次启动已取消；请检查当前用户配置目录权限后重试。";
                                return null;
                            }
                        }
                        return AppPaths.ForDataDir(target);
                    }
                    error = "所选目录不可写：" + target;
                }
            }
            if (error == null) error = "未找到可写的数据目录。";
            return null;
        }
    }

    /// <summary>简单文件日志（Logs/app-yyyyMMdd.log）。只记录技术信息，不记录密码等敏感凭证。</summary>
    public static class LogService
    {
        private static string _logDir;
        private static readonly object Sync = new object();

        public static void Init(string logDir)
        {
            try
            {
                _logDir = logDir;
                if (!string.IsNullOrEmpty(logDir)) Directory.CreateDirectory(logDir);
            }
            catch { _logDir = null; }
        }

        public static void Info(string message) { Write("INFO", message); }
        public static void Warn(string message) { Write("WARN", message); }
        public static void Error(string message, Exception ex = null)
        {
            Write("ERROR", ex == null ? message : message + " | " + ex.GetType().Name + ": " + ex.Message);
        }

        private static void Write(string level, string message)
        {
            if (string.IsNullOrEmpty(_logDir)) return;
            lock (Sync)
            {
                try
                {
                    string file = Path.Combine(_logDir, "app-" + DateTime.Now.ToString("yyyyMMdd") + ".log");
                    string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] [" + level + "] " + message + Environment.NewLine;
                    File.AppendAllText(file, line, new UTF8Encoding(false));
                }
                catch { /* 日志失败不影响主流程 */ }
            }
        }
    }
}
