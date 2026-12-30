using System.Collections.Generic;
using System.Linq;
using System.Windows.Controls;
using FieldCommissioningLog.ViewModels;

namespace FieldCommissioningLog.Views
{
    /// <summary>变更历史页签：全部条目事件（时间倒序，选中行展开详情：旧值/新值/原因/审计标记）与独立复核记录。</summary>
    public partial class HistoryTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;

        public HistoryTab()
        {
            InitializeComponent();
        }

        public void Initialize(WorkContext ctx)
        {
            _ctx = ctx;
        }

        public void Reload()
        {
            if (_ctx == null || _ctx.Task == null)
            {
                EventGrid.ItemsSource = null;
                ReviewGrid.ItemsSource = null;
                EventCountText.Text = string.Empty;
                ReviewCountText.Text = string.Empty;
                return;
            }
            var svc = _ctx.Svc;
            string taskId = _ctx.Task.TaskId;
            var users = svc.Tasks.UserMap();
            var items = svc.Tasks.ListItems(taskId).ToDictionary(i => i.TaskItemId);
            var events = svc.Tasks.ListEvents(taskId);
            var reviews = svc.Tasks.ListReviews(taskId);

            var evRows = events.OrderByDescending(e => e.EventAtUtc)
                .Select(e => RowFactory.EventRow(e, items, users)).ToList();
            EventGrid.ItemsSource = evRows;
            EventCountText.Text = "共 " + evRows.Count + " 条事件 · 点击行展开详情";

            var rvRows = reviews.OrderByDescending(r => r.ReviewedAtUtc)
                .Select(r => RowFactory.ReviewRow(r, items, users)).ToList();
            ReviewGrid.ItemsSource = rvRows;
            ReviewCountText.Text = "共 " + rvRows.Count + " 条复核";
        }
    }
}
