using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FieldCommissioningLog.ViewModels;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 变更历史页签：操作事件 / 复核记录用紧凑切换二选一，不再上下固定两张表；
    /// 单击行只选中并打开顶部偏中的详情弹框（旧值/新值/说明/操作人/时间/标记），Esc 或点击遮罩关闭。
    /// </summary>
    public partial class HistoryTab : UserControl, ITaskTab
    {
        private WorkContext _ctx;
        private bool _showingEvents = true;
        private bool _suppress;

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
                _suppress = true;
                EventGrid.ItemsSource = null;
                ReviewGrid.ItemsSource = null;
                _suppress = false;
                CountText.Text = string.Empty;
                EmptyHint.Visibility = Visibility.Collapsed;
                CloseDetail();
                return;
            }
            var svc = _ctx.Svc;
            string taskId = _ctx.Task.TaskId;
            var users = svc.Tasks.UserMap();
            var items = svc.Tasks.ListItems(taskId).ToDictionary(i => i.TaskItemId);
            var events = svc.Tasks.ListEvents(taskId);
            var reviews = svc.Tasks.ListReviews(taskId);

            _suppress = true;
            var evRows = events.OrderByDescending(e => e.EventAtUtc)
                .Select(e => RowFactory.EventRow(e, items, users)).ToList();
            EventGrid.ItemsSource = evRows;
            var rvRows = reviews.OrderByDescending(r => r.ReviewedAtUtc)
                .Select(r => RowFactory.ReviewRow(r, items, users)).ToList();
            ReviewGrid.ItemsSource = rvRows;
            EventGrid.SelectedItem = null;
            ReviewGrid.SelectedItem = null;
            _suppress = false;

            EventCountTextValue = evRows.Count;
            ReviewCountTextValue = rvRows.Count;
            ApplyMode();
        }

        private int EventCountTextValue { get; set; }
        private int ReviewCountTextValue { get; set; }

        private void ApplyMode()
        {
            EventGrid.Visibility = _showingEvents ? Visibility.Visible : Visibility.Collapsed;
            ReviewGrid.Visibility = _showingEvents ? Visibility.Collapsed : Visibility.Visible;
            int count = _showingEvents ? EventCountTextValue : ReviewCountTextValue;
            CountText.Text = ( _showingEvents ? "共 " + count + " 条事件" : "共 " + count + " 条复核" ) + " · 单击行查看详情";
            bool empty = count == 0;
            EmptyHint.Text = _showingEvents ? "暂无操作事件" : "暂无复核记录";
            EmptyHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
        }

        private void Mode_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsInitialized) return;
            _showingEvents = EventsTab.IsChecked == true;
            CloseDetail();
            ApplyMode();
        }

        private void EventGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var row = EventGrid.SelectedItem as EventRow;
            if (row == null) return;
            ShowDetail("操作事件详情", row.TimeText, row.ObjectText, new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("事件类型", row.EventText),
                new KeyValuePair<string, string>("时间", row.TimeText),
                new KeyValuePair<string, string>("对象", row.ObjectText),
                new KeyValuePair<string, string>("状态变化", row.StatusChangeText),
                new KeyValuePair<string, string>("修改内容", row.ChangeText),
                new KeyValuePair<string, string>("原因 / 备注", row.Remark),
                new KeyValuePair<string, string>("操作人", row.OperatorText),
                new KeyValuePair<string, string>("审计标记", string.IsNullOrEmpty(row.FlagsText) ? "—" : row.FlagsText)
            });
        }

        private void ReviewGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_suppress) return;
            var row = ReviewGrid.SelectedItem as ReviewRow;
            if (row == null) return;
            ShowDetail("复核记录详情", row.TimeText, row.Name, new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("复核结果", row.ResultText),
                new KeyValuePair<string, string>("时间", row.TimeText),
                new KeyValuePair<string, string>("对象", row.Name),
                new KeyValuePair<string, string>("复核说明", row.Remark),
                new KeyValuePair<string, string>("复核人", row.ReviewerText),
                new KeyValuePair<string, string>("审计标记", string.IsNullOrEmpty(row.FlagsText) ? "—" : row.FlagsText)
            });
        }

        private void ShowDetail(string title, string time, string target, List<KeyValuePair<string, string>> rows)
        {
            DetailTitle.Text = title;
            DetailBody.Children.Clear();
            foreach (var kv in rows)
            {
                if (string.IsNullOrEmpty(kv.Value) && kv.Key != "审计标记") continue;
                DetailBody.Children.Add(BuildRow(kv.Key, kv.Value));
            }
            DetailOverlay.Visibility = Visibility.Visible;
        }

        private static FrameworkElement BuildRow(string key, string value)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var k = new TextBlock
            {
                Text = key,
                FontSize = 12,
                Style = (Style)Application.Current.TryFindResource("TextSecondary"),
                VerticalAlignment = VerticalAlignment.Top
            };
            Grid.SetColumn(k, 0);
            grid.Children.Add(k);
            var v = new TextBlock
            {
                Text = string.IsNullOrEmpty(value) ? "—" : value,
                FontSize = 13,
                Foreground = (Brush)Application.Current.TryFindResource("BrushText"),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 21
            };
            Grid.SetColumn(v, 1);
            grid.Children.Add(v);
            return grid;
        }

        private void CloseDetail()
        {
            DetailOverlay.Visibility = Visibility.Collapsed;
            _suppress = true;
            EventGrid.SelectedItem = null;
            ReviewGrid.SelectedItem = null;
            _suppress = false;
        }

        private void CloseDetail_Click(object sender, RoutedEventArgs e)
        {
            CloseDetail();
        }

        private void DetailOverlay_Click(object sender, MouseButtonEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, DetailOverlay)) CloseDetail();
            e.Handled = true;
        }

        private void DetailCard_Click(object sender, MouseButtonEventArgs e)
        {
            e.Handled = true;
        }

        /// <summary>Esc 关闭详情；Enter 打开当前选中行的详情。</summary>
        private void History_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape && DetailOverlay.Visibility == Visibility.Visible)
            {
                CloseDetail();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && DetailOverlay.Visibility != Visibility.Visible)
            {
                var ev = EventGrid.SelectedItem as EventRow;
                if (_showingEvents && ev != null) EventGrid_SelectionChanged(EventGrid, null);
                var rv = ReviewGrid.SelectedItem as ReviewRow;
                if (!_showingEvents && rv != null) ReviewGrid_SelectionChanged(ReviewGrid, null);
            }
        }
    }
}
