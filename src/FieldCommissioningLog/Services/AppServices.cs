using System;
using FieldCommissioningLog.Data;

namespace FieldCommissioningLog.Services
{
    /// <summary>应用服务组合根（单机离线；无网络、无注册表、无管理员权限）。</summary>
    public sealed class AppServices
    {
        public AppPaths Paths { get; private set; }
        public AppSettings Settings { get; private set; }
        public Db Db { get; private set; }
        public TimeService Time { get; private set; }
        public AuthService Auth { get; private set; }
        public SessionManager Session { get; private set; }
        public TaskService Tasks { get; private set; }
        public ExecutionService Execution { get; private set; }
        public DraftService Drafts { get; private set; }
        public SoftwareUpdateService Updates { get; private set; }
        public IssueService Issues { get; private set; }
        public AttachmentService Attachments { get; private set; }
        public ExcelImportService ExcelImport { get; private set; }
        public ImportService Import { get; private set; }
        public ExcelExportService ExcelExport { get; private set; }
        public SummaryService Summary { get; private set; }
        public BackupService Backup { get; private set; }
        public ReportService Reports { get; private set; }
        public ArchiveService Archives { get; private set; }
        public ArchiveImportService ArchiveImport { get; private set; }
        public ArchiveStatisticsService ArchiveStatistics { get; private set; }
        public DatabaseInitResult DbInit { get; private set; }
        public StartupTimeCheck StartupCheck { get; private set; }
        public ReportService.ReportRecoveryResult ReportRecovery { get; private set; }

        public static AppServices Create(AppPaths paths, AppSettings settings, IClock clock = null)
        {
            if (paths == null) throw new ArgumentNullException(nameof(paths));
            var s = new AppServices
            {
                Paths = paths,
                Settings = settings ?? new AppSettings()
            };
            s.Db = new Db(paths.DbPath);
            s.Time = new TimeService(s.Db, clock ?? new SystemClock());
            s.Auth = new AuthService(s.Db, s.Time);
            s.Session = new SessionManager(s.Db, s.Time, s.Settings.IdleTimeoutMinutes, s.Settings.MaxSessionMinutes);
            s.Tasks = new TaskService(s.Db);
            s.Execution = new ExecutionService(s.Db, s.Time);
            s.Drafts = new DraftService(s.Db, s.Time);
            s.Updates = new SoftwareUpdateService(s.Db, s.Time);
            s.Issues = new IssueService(s.Db, s.Time);
            s.Attachments = new AttachmentService(s.Db, s.Time, paths);
            s.ExcelImport = new ExcelImportService();
            s.Import = new ImportService(s.Db, s.Time);
            s.ExcelExport = new ExcelExportService(s.Db, s.Time);
            s.Summary = new SummaryService(s.Db, s.Time);
            s.Backup = new BackupService(s.Db, s.Time, paths);
            s.Reports = new ReportService(s.Db, s.Time, paths);
            s.Archives = new ArchiveService(s.Db, s.Time, paths, s.Reports);
            s.Archives.ConfigureFromSettings(s.Settings);
            s.ArchiveImport = new ArchiveImportService(s.Db, s.Time);
            s.ArchiveStatistics = new ArchiveStatisticsService(paths, s.Time);
            return s;
        }

        public void InitializeDatabase()
        {
            DbInit = Schema.Initialize(Db, Paths.BackupsDir, Time.Clock, null);
            try
            {
                ReportRecovery = Reports.RecoverPending();
            }
            catch (Exception ex)
            {
                ReportRecovery = new ReportService.ReportRecoveryResult();
                ReportRecovery.Messages.Add("PDF 导出恢复检查失败：" + ex.Message);
            }
            StartupCheck = Time.CheckAtStartup();
        }
    }
}
