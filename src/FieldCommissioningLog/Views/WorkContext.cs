using FieldCommissioningLog.Models;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Views
{
    /// <summary>工作台共享上下文：当前服务、登录用户、会话、所选任务。</summary>
    public sealed class WorkContext
    {
        public AppServices Svc { get; set; }
        public User User { get; set; }
        public string SessionId { get; set; }
        public CommissioningTask Task { get; set; }
        public WorkbenchView Workbench { get; set; }

        /// <summary>任一页签修改数据后，通知工作台统一刷新各页签（保持当前选择）。</summary>
        public void NotifyChanged()
        {
            if (Workbench != null) Workbench.ReloadTask();
        }
    }

    /// <summary>任务页签接口：任务切换或数据变化时重新加载。</summary>
    public interface ITaskTab
    {
        void Reload();
    }
}
