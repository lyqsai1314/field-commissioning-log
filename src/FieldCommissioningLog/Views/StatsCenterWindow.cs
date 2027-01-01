using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Microsoft.Win32;
using FieldCommissioningLog.Services;

namespace FieldCommissioningLog.Views
{
    /// <summary>
    /// 归档与统计工作区：只读本机正式归档目录，不改变现场工作台与归档原文件。
    /// 全局汇总、项目分析、人员分析与机台分析统一在此工作区内查看。
    /// </summary>
    public sealed class StatsCenterWindow : Window
    {
        private readonly AppServices _svc;
        private StackPanel _content;
        private UIElement _mountedRoot;
        private TextBlock _sourceText;
        private List<ArchiveStatsEntry> _entries = new List<ArchiveStatsEntry>();
        private ArchiveStatsAggregate _aggregate = new ArchiveStatsAggregate();
        private List<MachineHealthSummaryRow> _machineHealthRows = new List<MachineHealthSummaryRow>();
        private List<string> _embeddedPaths;

        public event Action<ArchiveImportResult> ArchiveImported;

        private static readonly Brush PageBrush = Brush("#F4F6F9");
        private static readonly Brush BorderBrushSoft = Brush("#E5E9F0");
        private static readonly Brush TextBrush = Brush("#202938");
        private static readonly Brush MutedBrush = Brush("#687386");
        private static readonly Brush AccentBrush = Brush("#3975C6");
        private static readonly Brush SuccessBrush = Brush("#31966B");
        private static readonly Brush WarningBrush = Brush("#D69A31");
        private static readonly Brush DangerBrush = Brush("#D45B58");
        private static readonly Brush NeutralBrush = Brush("#9AA4B2");

        public StatsCenterWindow(AppServices svc)
        {
            if (svc == null) throw new ArgumentNullException(nameof(svc));
            _svc = svc;
            Title = "统计中心 · 全局总览";
            Width = 1180;
            Height = 820;
            MinWidth = 920;
            MinHeight = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            Background = PageBrush;
            FontFamily = new FontFamily("Microsoft YaHei UI");
            BuildLayout();
            Loaded += delegate { RefreshData(); };
        }

        private void BuildLayout()
        {
            var root = new DockPanel { LastChildFill = true, Background = PageBrush };
            _mountedRoot = root;
            var header = new Border
            {
                Background = Brushes.White,
                BorderBrush = BorderBrushSoft,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(26, 17, 26, 15)
            };
            DockPanel.SetDock(header, Dock.Top);
            var headerGrid = new Grid();
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titleStack = new StackPanel();
            titleStack.Children.Add(new TextBlock { Text = "统计中心", FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = TextBrush });
            titleStack.Children.Add(new TextBlock { Text = "全局总览 · 基于正式归档的只读统计", FontSize = 12, Foreground = MutedBrush, Margin = new Thickness(0, 5, 0, 0) });
            headerGrid.Children.Add(titleStack);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            actions.Children.Add(ActionButton("项目与人员分析", false, delegate { RenderProjectPeople(); }));
            actions.Children.Add(ActionButton("机台体检报告", false, delegate { RenderMachineHealth(); }));
            actions.Children.Add(ActionButton("刷新数据", true, delegate { RefreshData(); }));
            Grid.SetColumn(actions, 1);
            headerGrid.Children.Add(actions);
            header.Child = headerGrid;
            root.Children.Add(header);

            var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            _content = new StackPanel { Margin = new Thickness(26, 22, 26, 26) };
            scroll.Content = _content;
            root.Children.Add(scroll);
            Content = root;
        }

        public UIElement DetachContent()
        {
            UIElement view = Content as UIElement;
            Content = null;
            return view;
        }

        public void RefreshEmbedded(IEnumerable<string> archivePaths)
        {
            _embeddedPaths = (archivePaths ?? Enumerable.Empty<string>()).ToList();
            try
            {
                var files = _embeddedPaths
                    .Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                _entries = _svc.ArchiveStatistics.Build(files);
                _aggregate = _svc.ArchiveStatistics.Aggregate(_entries, true);
                RenderOverview();
            }
            catch (Exception ex)
            {
                _content.Children.Clear();
                _content.Children.Add(Panel("统计数据读取失败", Text("未能读取当前归档工作区：" + ex.Message, MutedBrush, 13)));
            }
        }

        private void RefreshData()
        {
            if (_embeddedPaths != null)
            {
                RefreshEmbedded(_embeddedPaths);
                return;
            }
            try
            {
                string dir = _svc.Paths.ArchivesDir;
                var files = Directory.Exists(dir)
                    ? Directory.GetFiles(dir, "*" + ArchiveFormat.Extension, SearchOption.TopDirectoryOnly)
                    : new string[0];
                _entries = _svc.ArchiveStatistics.Build(files);
                _aggregate = _svc.ArchiveStatistics.Aggregate(_entries, true);
                RenderOverview();
            }
            catch (Exception ex)
            {
                _content.Children.Clear();
                _content.Children.Add(Panel("统计数据读取失败", Text("未能读取本机归档：" + ex.Message, MutedBrush, 13)));
            }
        }

        private void RenderOverview()
        {
            _content.Children.Clear();
            var counted = _aggregate.Counted;
            int machineCount = counted.Where(IsMachineIdentified).Select(e => e.MachineIdentity).Distinct(StringComparer.Ordinal).Count();
            int projectCount = counted.Where(e => !string.IsNullOrWhiteSpace(e.ProjectName)
                    && e.ProjectName != ArchiveStatsRules.NoProject)
                .Select(e => e.ProjectName).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            int attentionCount = counted.Where(e => NeedsAttention(e) && IsMachineIdentified(e))
                .Select(e => e.MachineIdentity).Distinct(StringComparer.Ordinal).Count();

            _sourceText = Text("数据来源：当前归档工作区已载入的正式归档  ·  只读读取 .fclogx，不修改原始归档  ·  点击数字、状态条或项目条目查看归档明细", MutedBrush, 12);
            _sourceText.Margin = new Thickness(0, 0, 0, 16);
            _content.Children.Add(_sourceText);

            var kpis = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 18) };
            kpis.Children.Add(Kpi("设备 / 机台", machineCount.ToString(), "按可识别的任务与机台组合", AccentBrush,
                delegate { ShowArchiveList("设备 / 机台归档", "仅显示能够识别机台的有效归档。", counted.Where(IsMachineIdentified)); }));
            kpis.Children.Add(Kpi("项目数", projectCount.ToString(), "不含未填写项目", AccentBrush,
                delegate { ShowArchiveList("项目归档", "按项目字段已识别的有效归档。", counted.Where(e => !string.IsNullOrWhiteSpace(e.ProjectName) && e.ProjectName != ArchiveStatsRules.NoProject)); }));
            kpis.Children.Add(Kpi("有效归档", counted.Count.ToString(), "已排除失败、签名风险及历史版本", SuccessBrush,
                delegate { ShowArchiveList("全部有效归档", "当前统计口径下计入汇总的归档。", counted); }));
            kpis.Children.Add(Kpi("待关注机台", attentionCount.ToString(), "仅统计可识别机台；未识别归档仍显示在明细列表", attentionCount > 0 ? WarningBrush : SuccessBrush,
                delegate { ShowArchiveList("待关注归档", "存在异常、未完成或未关闭问题的有效归档。", counted.Where(NeedsAttention)); }));
            _content.Children.Add(kpis);

            var statusPanel = Panel("检查项总体情况", Text("按有效归档的导出人视图汇总；不适用单独统计，不计入完成率分母。点击状态条可查看对应归档。", MutedBrush, 12));
            var statusGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            var total = Math.Max(0, _aggregate.TotalActive);
            var rate = _aggregate.CompletionRate.HasValue ? _aggregate.CompletionRate.Value + "%" : "—";
            var statusBars = new StackPanel();
            AddStatusBar(statusBars, "完成", _aggregate.TotalCompleted, total, SuccessBrush,
                delegate { ShowArchiveList("完成检查项归档", "包含完成检查项的有效归档；点击归档可查看原始记录。", counted.Where(e => e.Completed > 0)); });
            AddStatusBar(statusBars, "未完成", _aggregate.TotalNotCompleted, total, WarningBrush,
                delegate { ShowArchiveList("未完成检查项归档", "包含未完成检查项的有效归档。", counted.Where(e => e.NotCompleted > 0)); });
            AddStatusBar(statusBars, "异常", _aggregate.TotalAbnormal, total, DangerBrush,
                delegate { ShowArchiveList("异常检查项归档", "包含异常检查项的有效归档。", counted.Where(e => e.Abnormal > 0)); });
            AddStatusBar(statusBars, "未记录", _aggregate.TotalNotRecorded, total, NeutralBrush,
                delegate { ShowArchiveList("未记录检查项归档", "包含未记录检查项的有效归档。", counted.Where(e => e.NotRecorded > 0)); });
            AddStatusBar(statusBars, "不适用", _aggregate.TotalNotApplicable, total, Brush("#8C83B8"),
                delegate { ShowArchiveList("不适用检查项归档", "包含不适用检查项的有效归档；该状态不计入完成率分母。", counted.Where(e => e.NotApplicable > 0)); });
            statusGrid.Children.Add(statusBars);
            var rateCard = new Border { Background = Brush("#F6F8FC"), CornerRadius = new CornerRadius(10), Padding = new Thickness(18), Margin = new Thickness(18, 0, 0, 0) };
            var rateStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            rateStack.Children.Add(Text("总体完成率", MutedBrush, 12));
            rateStack.Children.Add(Text(rate, TextBrush, 30, FontWeights.SemiBold));
            rateStack.Children.Add(Text(_aggregate.TotalCompleted + " / " + Math.Max(0, total - _aggregate.TotalNotApplicable) + " 项有效检查", MutedBrush, 11));
            rateCard.Child = rateStack;
            Grid.SetColumn(rateCard, 1);
            statusGrid.Children.Add(rateCard);
            AddPanelChild(statusPanel, statusGrid);
            _content.Children.Add(statusPanel);

            var columns = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.85, GridUnitType.Star) });
            var projects = Panel("项目检查情况", Text("按项目汇总有效归档，最多显示前 8 个项目；点击条目查看该项目归档。", MutedBrush, 12));
            var projectRows = counted.GroupBy(e => e.ProjectName ?? ArchiveStatsRules.NoProject)
                .Select(g => new
                {
                    Name = g.Key,
                    Active = g.Sum(x => x.ActiveItems),
                    Completed = g.Sum(x => x.Completed),
                    NotApplicable = g.Sum(x => x.NotApplicable),
                    Abnormal = g.Sum(x => x.Abnormal),
                    NotCompleted = g.Sum(x => x.NotCompleted),
                    Archives = g.Count()
                })
                .OrderByDescending(x => x.Abnormal + x.NotCompleted)
                .ThenByDescending(x => x.Active)
                .Take(8).ToList();
            if (projectRows.Count == 0)
                AddPanelChild(projects, Empty("暂无可统计的项目归档"));
            else
            {
                foreach (var p in projectRows)
                {
                    int? pct = ArchiveStatsRules.CompletionRate(p.Active, p.Completed, p.NotApplicable);
                    AddPanelChild(projects, ProjectRow(p.Name, p.Archives, p.Completed, p.Active, pct, p.Abnormal, p.NotCompleted,
                        delegate { ShowArchiveList("项目 · " + p.Name, "该项目当前计入统计的有效归档。", counted.Where(e => string.Equals(e.ProjectName ?? ArchiveStatsRules.NoProject, p.Name, StringComparison.OrdinalIgnoreCase))); }));
                }
                if (counted.Select(e => e.ProjectName ?? ArchiveStatsRules.NoProject).Distinct(StringComparer.OrdinalIgnoreCase).Count() > projectRows.Count)
                    AddPanelChild(projects, ActionButton("查看全部项目归档", false,
                        delegate { ShowArchiveList("全部项目归档", "包含所有项目分组的有效归档；未填写项目也会保留。", counted); }));
            }
            columns.Children.Add(projects);

            var attention = Panel("待关注", Text("优先列出存在异常、未完成或未关闭问题的机台归档。", MutedBrush, 12));
            var attentionRows = counted.Where(NeedsAttention)
                .OrderByDescending(e => e.Abnormal)
                .ThenByDescending(e => e.NotCompleted)
                .ThenByDescending(e => e.OpenIssueCount)
                .Take(8).ToList();
            if (attentionRows.Count == 0)
                AddPanelChild(attention, Empty("当前没有待关注归档"));
            else
                foreach (var e in attentionRows)
                {
                    string machine = IsMachineIdentified(e) ? e.MachineName : "机台未记录";
                    string detail = e.ProjectName + " · " + e.TaskNo + " · 异常 " + e.Abnormal
                        + " / 未完成 " + e.NotCompleted + " / 未关闭问题 " + e.OpenIssueCount;
                    string machineIdentity = e.MachineIdentity;
                    AddPanelChild(attention, CompactRow(machine, detail, DangerBrush,
                        delegate { ShowArchiveList("机台待关注归档 · " + machine, "当前阶段展示该机台相关归档明细；机台体检报告在阶段 5 实现。", counted.Where(x => string.Equals(x.MachineIdentity, machineIdentity, StringComparison.Ordinal))); }));
                }
            Grid.SetColumn(attention, 1);
            columns.Children.Add(attention);
            _content.Children.Add(columns);

            var recent = Panel("最近归档", Text("按归档导出时间排序，展示最新 8 份有效归档。", MutedBrush, 12));
            var recentRows = counted.OrderByDescending(ArchiveStatsRules.VersionSortKey).Take(8).ToList();
            if (recentRows.Count == 0)
                AddPanelChild(recent, Empty("暂无可显示的有效归档"));
            else
                foreach (var e in recentRows)
                {
                    string meta = e.ProjectName + " · " + (IsMachineIdentified(e) ? e.MachineName : "机台未记录")
                        + " · " + (e.ExportTimeText ?? "时间未记录") + " · " + e.FileName;
                    AddPanelChild(recent, CompactRow(e.TaskNo + "  " + (e.TaskName ?? string.Empty), meta, AccentBrush,
                        delegate { OpenArchiveViewer(e.FilePath); }));
                }
            _content.Children.Add(recent);

            if (_aggregate.Failed.Count > 0 || _aggregate.SignatureRisk.Count > 0)
            {
                var excluded = Panel("未计入正常统计的归档", Text("以下归档仍保留原文件，可在归档库中查看具体原因。", MutedBrush, 12));
                if (_aggregate.Failed.Count > 0)
                    AddPanelChild(excluded, CompactRow("校验或载荷失败", _aggregate.Failed.Count + " 份归档已排除", DangerBrush,
                        delegate { ShowArchiveList("校验或载荷失败的归档", "这些归档未计入正常统计，保留原文件供进一步检查。", _aggregate.Failed); }));
                if (_aggregate.SignatureRisk.Count > 0)
                    AddPanelChild(excluded, CompactRow("签名风险", _aggregate.SignatureRisk.Count + " 份归档已隔离", WarningBrush,
                        delegate { ShowArchiveList("签名风险归档", "这些归档因签名风险未计入正常统计。", _aggregate.SignatureRisk); }));
                _content.Children.Add(excluded);
            }

            if (_entries.Count == 0)
                _content.Children.Add(Panel("暂无归档数据", Empty("本机归档目录中尚未找到 .fclogx 文件。完成现场任务并导出正式归档后，这里会自动显示统计结果。")));
            else if (counted.Count == 0)
                _content.Children.Add(Panel("暂无可计入的有效归档", Empty("当前归档均因完整性、必需载荷或签名风险被排除。请在下方查看原因，并通过归档库打开原始归档。")));
        }

        /// <summary>
        /// 阶段五：机台整体体检。仅使用完整性通过、载荷可解析且无签名风险的正式归档；
        /// 同一任务/机台只取最新归档视图，避免同一任务的历史版本重复累计。
        /// 这是一份基于归档记录的状态体检，不代表实时读取设备传感器或在线状态。
        /// </summary>
        private void RenderMachineHealth()
        {
            _machineHealthRows = new MachineHealthReportService().Build(_aggregate);
            _content.Children.Clear();
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            heading.Children.Add(ActionButton("← 返回统计总览", false, delegate { RenderOverview(); }));
            heading.Children.Add(Text("机台整体体检报告", TextBrush, 20, FontWeights.SemiBold));
            heading.Children.Add(Text("按设备 / 机台名称跨任务编号、跨项目汇总历史归档。每个任务/机台组合只取最新可信归档视图；同一物理机台的不同任务记录会合并展示。该报告反映已归档记录，不代表实时设备传感器状态。", MutedBrush, 12));
            int sourceArchiveCount = _machineHealthRows.Sum(x => x.Sources != null ? x.Sources.Count : 0);
            int excludedArchiveCount = (_aggregate.Failed ?? new List<ArchiveStatsEntry>())
                .Concat(_aggregate.SignatureRisk ?? new List<ArchiveStatsEntry>())
                .Where(x => x != null && !string.IsNullOrWhiteSpace(x.FilePath))
                .Select(x => x.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            int updateRecordCount = _machineHealthRows.Sum(x => x.UpdateCount);
            heading.Children.Add(Text("生成时间 " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                + "　·　参与体检归档 " + sourceArchiveCount + " 份　·　软件更新 " + updateRecordCount + " 条　·　校验/签名异常归档 " + excludedArchiveCount + " 份", MutedBrush, 10));
            heading.Children.Add(ActionButton("导出机台体检汇总 XLSX", true, delegate { ExportMachineHealthXlsx(); }));
            _content.Children.Add(heading);

            int needsAction = _machineHealthRows.Count(x => x.HealthStatus == "需处理");
            int pending = _machineHealthRows.Count(x => x.HealthStatus == "待确认");
            int openIssueTotal = _machineHealthRows.Sum(x => x.OpenIssueCount);
            var kpis = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 18) };
            kpis.Children.Add(Kpi("可识别机台", _machineHealthRows.Count.ToString(), "按设备 / 机台名称跨任务合并", AccentBrush, null));
            kpis.Children.Add(Kpi("需处理", needsAction.ToString(), "存在异常检查项或未关闭问题", needsAction > 0 ? DangerBrush : SuccessBrush, null));
            kpis.Children.Add(Kpi("待确认", pending.ToString(), "存在未完成或未记录检查项", pending > 0 ? WarningBrush : SuccessBrush, null));
            kpis.Children.Add(Kpi("未关闭问题", openIssueTotal.ToString(), "来自最新可信任务归档视图", openIssueTotal > 0 ? DangerBrush : SuccessBrush, null));
            _content.Children.Add(kpis);

            int unidentifiedMachineArchives = (_aggregate.LatestPerTask ?? new List<ArchiveStatsEntry>())
                .Count(x => x == null || string.IsNullOrWhiteSpace(x.MachineName)
                    || string.Equals(x.MachineName.Trim(), ArchiveStatsRules.NoMachine, StringComparison.Ordinal));
            if (_aggregate.Failed.Count > 0 || _aggregate.SignatureRisk.Count > 0 || unidentifiedMachineArchives > 0)
            {
                var excluded = Panel("归档数据完整性 / 机台识别提示", Text(
                    "校验/载荷失败 " + _aggregate.Failed.Count + " 份 · 签名风险 " + _aggregate.SignatureRisk.Count
                    + " 份 · 缺少机台名称 " + unidentifiedMachineArchives + " 份未纳入机台汇总。"
                    + "请在归档明细中检查这些文件；系统不会把不可信归档或无法确认机台身份的记录强行合并。", WarningBrush, 12));
                _content.Children.Add(excluded);
            }

            if (_machineHealthRows.Count == 0)
            {
                _content.Children.Add(Panel("暂无可体检的机台", Empty("当前没有包含有效设备 / 机台名称的可信归档。缺少机台名称的记录仍保留在归档明细中，但不会猜测归属。")));
                return;
            }

            var filterPanel = new Border
            {
                Background = Brushes.White,
                BorderBrush = BorderBrushSoft,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 12)
            };
            var filterGrid = new Grid();
            filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            filterGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var machineSearch = new TextBox
            {
                Height = 34,
                Padding = new Thickness(10, 6, 10, 6),
                VerticalContentAlignment = VerticalAlignment.Center,
                BorderBrush = BorderBrushSoft,
                BorderThickness = new Thickness(1),
                Background = Brush("#FAFBFD"),
                Foreground = TextBrush,
                ToolTip = "按设备 / 机台名称搜索"
            };
            var statusFilter = new ComboBox
            {
                Height = 34,
                Margin = new Thickness(10, 0, 0, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                ItemsSource = new[] { "全部状态", "需处理", "待确认", "正常", "数据不足" },
                SelectedIndex = 0
            };
            var machineResultText = Text("", MutedBrush, 11);
            machineResultText.VerticalAlignment = VerticalAlignment.Center;
            machineResultText.Margin = new Thickness(14, 0, 2, 0);
            filterGrid.Children.Add(machineSearch);
            Grid.SetColumn(statusFilter, 1);
            filterGrid.Children.Add(statusFilter);
            Grid.SetColumn(machineResultText, 2);
            filterGrid.Children.Add(machineResultText);
            filterPanel.Child = filterGrid;
            _content.Children.Add(filterPanel);

            var machineList = new StackPanel();
            _content.Children.Add(machineList);
            Action ApplyMachineFilter = delegate { };
            ApplyMachineFilter = delegate
            {
                string query = (machineSearch.Text ?? string.Empty).Trim();
                string selectedStatus = statusFilter.SelectedItem as string ?? "全部状态";
                var filtered = _machineHealthRows.Where(machine =>
                    (query.Length == 0 || (machine.MachineName ?? string.Empty).IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    && (selectedStatus == "全部状态" || machine.HealthStatus == selectedStatus)).ToList();
                machineList.Children.Clear();
                machineResultText.Text = "显示 " + filtered.Count + " / " + _machineHealthRows.Count + " 台";
                if (filtered.Count == 0)
                {
                    machineList.Children.Add(Panel("没有匹配的机台", Empty("请调整机台名称或体检状态筛选条件。")));
                    return;
                }

                foreach (var machine in filtered)
                {
                    string rateText = machine.CompletionRate.HasValue ? machine.CompletionRate.Value + "%" : "—";
                    Brush levelBrush = machine.HealthStatus == "需处理" ? DangerBrush
                        : (machine.HealthStatus == "待确认" ? WarningBrush
                        : (machine.HealthStatus == "正常" ? SuccessBrush : NeutralBrush));
                    string subtitle = machine.TaskCount + " 个任务归档视图 · 最近归档 " + machine.LatestArchiveTime
                        + (string.IsNullOrWhiteSpace(machine.ProjectsText) ? "" : " · 项目 " + machine.ProjectsText);
                    var panel = Panel(machine.MachineName + "　·　" + machine.HealthStatus, Text(subtitle, MutedBrush, 11));
                    var status = new Grid { Margin = new Thickness(0, 12, 0, 0) };
                    status.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    status.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var bars = new StackPanel();
                    AddStatusBar(bars, "完成", machine.Completed, machine.ActiveItems, SuccessBrush, null);
                    AddStatusBar(bars, "未完成", machine.NotCompleted, machine.ActiveItems, WarningBrush, null);
                    AddStatusBar(bars, "异常", machine.Abnormal, machine.ActiveItems, DangerBrush, null);
                    AddStatusBar(bars, "未记录", machine.NotRecorded, machine.ActiveItems, NeutralBrush, null);
                    AddStatusBar(bars, "不适用", machine.NotApplicable, machine.ActiveItems, AccentBrush, null);
                    status.Children.Add(bars);
                    var rateCard = new Border
                    {
                        Background = Brush("#F6F8FC"), CornerRadius = new CornerRadius(9),
                        Padding = new Thickness(16, 12, 16, 12), Margin = new Thickness(18, 0, 0, 0),
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var rateStack = new StackPanel();
                    rateStack.Children.Add(Text("有效检查完成率", MutedBrush, 11));
                    rateStack.Children.Add(Text(rateText, levelBrush, 25, FontWeights.SemiBold));
                    rateStack.Children.Add(Text("更新 " + machine.UpdateCount + " · 问题 " + machine.IssueCount + " · 未关闭 " + machine.OpenIssueCount, MutedBrush, 10));
                    rateCard.Child = rateStack;
                    Grid.SetColumn(rateCard, 1);
                    status.Children.Add(rateCard);
                    AddPanelChild(panel, status);

                    var sourceExpander = new Expander
                    {
                        Header = "来源归档（" + machine.Sources.Count + " 份）",
                        IsExpanded = false,
                        Margin = new Thickness(0, 12, 0, 0),
                        Foreground = TextBrush,
                        FontSize = 11
                    };
                    var sourceContent = new StackPanel();
                    foreach (var source in machine.Sources.Take(8))
                    {
                        var captured = source;
                        string line = captured.TaskNo + " · " + (captured.TaskName ?? "未命名任务") + " · "
                            + (captured.ProjectName ?? ArchiveStatsRules.NoProject) + " · " + (captured.ExportTimeText ?? "时间未记录")
                            + " · 完成 " + captured.Completed + " / 未完成 " + captured.NotCompleted + " / 异常 " + captured.Abnormal;
                        sourceContent.Children.Add(CompactRow(line, "有效归档视图 · " + machine.MachineName, AccentBrush,
                            delegate { OpenArchiveViewer(captured.FilePath); }));
                    }
                    if (machine.Sources.Count > 8)
                        sourceContent.Children.Add(Text("另有 " + (machine.Sources.Count - 8) + " 份来源归档，完整明细可在导出的 XLSX 中查看。", MutedBrush, 10));
                    sourceExpander.Content = sourceContent;
                    AddPanelChild(panel, sourceExpander);

                    var updateRows = machine.Updates ?? new List<MachineHealthUpdateRow>();
                    if (updateRows.Count > 0)
                    {
                        var updateExpander = new Expander
                        {
                            Header = "软件更新履历（" + updateRows.Count + " 条）",
                            IsExpanded = false,
                            Margin = new Thickness(0, 7, 0, 0),
                            Foreground = TextBrush,
                            FontSize = 11
                        };
                        var updateContent = new StackPanel();
                        foreach (var update in MachineHealthReportService.OrderUpdatesNewestFirst(updateRows).Take(3))
                        {
                            var capturedUpdate = update;
                            string updateTitle = (update.SoftwareName ?? "未命名软件")
                                + (string.IsNullOrWhiteSpace(update.VersionText) ? "" : " · " + update.VersionText);
                            string updateDetail = (update.TimeText ?? "时间未记录") + " · "
                                + (update.OperationText ?? "更新") + " · " + (update.OperatorText ?? "操作人未记录")
                                + (string.IsNullOrWhiteSpace(update.ResultText) ? "" : " · " + update.ResultText)
                                + (update.IsTimeAnomaly ? " · 时间异常，请核对来源记录" : string.Empty);
                            updateContent.Children.Add(CompactRow(updateTitle, updateDetail,
                                update.IsTimeAnomaly ? WarningBrush : MutedBrush,
                                delegate { OpenArchiveViewer(capturedUpdate.FilePath); }));
                        }
                        if (updateRows.Count > 3)
                            updateContent.Children.Add(Text("另有 " + (updateRows.Count - 3) + " 条更新记录，可在 XLSX「软件更新追踪」工作表查看。",
                                MutedBrush, 10));
                        updateExpander.Content = updateContent;
                        AddPanelChild(panel, updateExpander);
                    }

                    var issueRows = machine.Issues ?? new List<MachineHealthIssueRow>();
                    if (issueRows.Count > 0)
                    {
                        var issueExpander = new Expander
                        {
                            Header = "问题追踪（" + issueRows.Count + " 条 · 未关闭 " + issueRows.Count(x => !x.IsClosed) + " 条）",
                            IsExpanded = false,
                            Margin = new Thickness(0, 7, 0, 0),
                            Foreground = TextBrush,
                            FontSize = 11
                        };
                        var issueContent = new StackPanel();
                        foreach (var issue in issueRows.OrderBy(x => x.IsClosed).ThenByDescending(x => x.ArchiveTime).Take(10))
                        {
                            var capturedIssue = issue;
                            string issueLine = (issue.IsClosed ? "已关闭" : "处理中") + " · "
                                + (issue.Title ?? "未命名问题") + " · " + (issue.TaskNo ?? "任务未记录")
                                + (string.IsNullOrWhiteSpace(issue.MetaText) ? "" : " · " + issue.MetaText);
                            string issueDetail = (issue.Description ?? "无问题描述").Trim();
                            if (issueDetail.Length > 100) issueDetail = issueDetail.Substring(0, 100) + "…";
                            issueContent.Children.Add(CompactRow(issueLine,
                                issueDetail + " · 处理日志 " + issue.LogCount + " 条 · 点击查看来源归档",
                                issue.IsClosed ? SuccessBrush : DangerBrush,
                                delegate { OpenArchiveViewer(capturedIssue.FilePath); }));
                        }
                        if (issueRows.Count > 10)
                            issueContent.Children.Add(Text("另有 " + (issueRows.Count - 10) + " 条问题，完整内容可在 XLSX「机台问题追踪」工作表中查看。",
                                MutedBrush, 10));
                        issueExpander.Content = issueContent;
                        AddPanelChild(panel, issueExpander);
                    }
                    machineList.Children.Add(panel);
                }
            };
            machineSearch.TextChanged += delegate { ApplyMachineFilter(); };
            statusFilter.SelectionChanged += delegate { ApplyMachineFilter(); };
            ApplyMachineFilter();
        }

        private void ExportMachineHealthXlsx()
        {
            if (_machineHealthRows == null || _machineHealthRows.Count == 0)
            {
                DialogService.Warn(ResolveHostWindow(), "导出机台体检汇总", "当前没有可导出的机台体检数据。");
                return;
            }
            string reportDir = _svc != null && _svc.Paths != null ? _svc.Paths.ReportsDir : string.Empty;
            try { if (!string.IsNullOrWhiteSpace(reportDir)) Directory.CreateDirectory(reportDir); } catch { }
            var owner = ResolveHostWindow();
            var dialog = new SaveFileDialog
            {
                Title = "导出机台整体体检汇总",
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx",
                InitialDirectory = reportDir,
                FileName = "机台整体体检报告_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".xlsx",
                AddExtension = true,
                DefaultExt = ".xlsx",
                OverwritePrompt = true
            };
            bool? accepted = owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog();
            if (accepted != true) return;
            try
            {
                new MachineHealthReportService().ExportXlsx(_aggregate, _machineHealthRows, dialog.FileName,
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
                DialogService.Success(ResolveHostWindow(),
                    "导出完成",
                    "机台体检汇总已导出：\n" + dialog.FileName + "\n\n文件包含机台汇总、来源归档明细、机台问题追踪、软件更新追踪、未纳入体检的归档和统计口径（共六个工作表）。");
            }
            catch (Exception ex)
            {
                DialogService.Error(ResolveHostWindow(), "导出机台体检汇总", "导出失败：" + ex.Message);
            }
        }

        private void RenderProjectPeople()
        {
            var analysis = new ArchiveProjectPersonAnalysisService();
            var projects = analysis.BuildProjects(_aggregate);
            var people = analysis.BuildPeople(_aggregate);
            _content.Children.Clear();

            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            heading.Children.Add(ActionButton("← 返回统计总览", false, delegate { RenderOverview(); }));
            heading.Children.Add(Text("项目与人员分析", TextBrush, 20, FontWeights.SemiBold));
            heading.Children.Add(Text("项目状态按有效归档视图汇总；人员工作量只统计归档中明确记录的实际执行/复核事件。导出人不作为执行人。", MutedBrush, 12));
            _content.Children.Add(heading);

            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var projectPanel = Panel("项目分析", Text("项目内归档、机台和状态分布。点击项目查看项目详情。", MutedBrush, 11));
            if (projects.Count == 0) AddPanelChild(projectPanel, Empty("暂无可统计的项目归档"));
            foreach (var project in projects)
            {
                string name = project.ProjectName;
                AddPanelChild(projectPanel, ProjectRow(name, project.ArchiveCount, project.Completed,
                    project.ActiveItems, project.CompletionRate, project.Abnormal, project.NotCompleted,
                    delegate { RenderProjectDetail(name); }));
            }
            grid.Children.Add(projectPanel);

            var peoplePanel = Panel("实际执行人员", Text("按姓名与工号识别；仅统计状态记录、手动新增和复核事件。点击人员查看个人执行与机台分布。", MutedBrush, 11));
            if (people.Count == 0) AddPanelChild(peoplePanel, Empty("暂无可确认的实际执行人员记录"));
            foreach (var person in people)
            {
                string key = person.IdentityKey;
                string label = person.Name + (string.IsNullOrWhiteSpace(person.EmployeeNo) ? "" : "（" + person.EmployeeNo + "）");
                AddPanelChild(peoplePanel, CompactRow(label,
                    person.ActionCount + " 次执行/复核 · " + person.ProjectCount + " 个项目 · " + person.MachineCount + " 台机 · 最近 " + (person.LastActionText ?? "时间未记录"),
                    AccentBrush, delegate { RenderPersonDetail(key); }));
            }
            Grid.SetColumn(peoplePanel, 1);
            grid.Children.Add(peoplePanel);
            _content.Children.Add(grid);
        }

        private void RenderProjectDetail(string projectName)
        {
            var analysis = new ArchiveProjectPersonAnalysisService();
            var project = analysis.BuildProjects(_aggregate).FirstOrDefault(x =>
                string.Equals(x.ProjectName, projectName, StringComparison.OrdinalIgnoreCase));
            var rows = _aggregate.Counted.Where(e => string.Equals(
                string.IsNullOrWhiteSpace(e.ProjectName) ? ArchiveStatsRules.NoProject : e.ProjectName.Trim(),
                projectName, StringComparison.OrdinalIgnoreCase)).ToList();
            _content.Children.Clear();
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            heading.Children.Add(ActionButton("← 返回项目与人员", false, delegate { RenderProjectPeople(); }));
            heading.Children.Add(Text("项目 · " + projectName, TextBrush, 20, FontWeights.SemiBold));
            if (project != null)
                heading.Children.Add(Text(project.ArchiveCount + " 份有效归档 · " + project.MachineCount + " 台可识别机台 · " + project.ExecutorCount
                    + " 位实际执行人员 · 完成率 " + (project.CompletionRate.HasValue ? project.CompletionRate + "%" : "—"), MutedBrush, 12));
            _content.Children.Add(heading);

            var status = Panel("项目检查状态", Text("状态来源为项目下有效归档的导出人视图，不代表单个执行人的个人完成率。", MutedBrush, 11));
            if (project != null)
            {
                AddStatusBar(status, "完成", project.Completed, project.ActiveItems, SuccessBrush, delegate { ShowArchiveList("项目完成归档", "项目中包含完成项的归档。", rows.Where(x => x.Completed > 0), delegate { RenderProjectDetail(projectName); }); });
                AddStatusBar(status, "未完成", project.NotCompleted, project.ActiveItems, WarningBrush, delegate { ShowArchiveList("项目未完成归档", "项目中包含未完成项的归档。", rows.Where(x => x.NotCompleted > 0), delegate { RenderProjectDetail(projectName); }); });
                AddStatusBar(status, "异常", project.Abnormal, project.ActiveItems, DangerBrush, delegate { ShowArchiveList("项目异常归档", "项目中包含异常项的归档。", rows.Where(x => x.Abnormal > 0), delegate { RenderProjectDetail(projectName); }); });
                AddStatusBar(status, "不适用", project.NotApplicable, project.ActiveItems, Brush("#8C83B8"), delegate { ShowArchiveList("项目不适用归档", "不适用不计入完成率分母。", rows.Where(x => x.NotApplicable > 0), delegate { RenderProjectDetail(projectName); }); });
                AddStatusBar(status, "未记录", project.NotRecorded, project.ActiveItems, NeutralBrush, delegate { ShowArchiveList("项目未记录归档", "项目中包含未记录项的归档。", rows.Where(x => x.NotRecorded > 0), delegate { RenderProjectDetail(projectName); }); });
            }
            _content.Children.Add(status);

            var machinePanel = Panel("项目内机台", Text("按任务编号与机台文本组合识别；无法确认身份的归档不会被自动合并。", MutedBrush, 11));
            var machines = rows.Where(IsMachineIdentified).GroupBy(x => x.MachineIdentity, StringComparer.Ordinal)
                .Select(g => new
                {
                    Entry = g.OrderByDescending(ArchiveStatsRules.VersionSortKey).First(),
                    Archives = g.Count(),
                    Active = g.Sum(x => x.ActiveItems),
                    Completed = g.Sum(x => x.Completed),
                    NotCompleted = g.Sum(x => x.NotCompleted),
                    Abnormal = g.Sum(x => x.Abnormal),
                    NotApplicable = g.Sum(x => x.NotApplicable)
                })
                .OrderByDescending(x => x.Abnormal + x.NotCompleted)
                .ThenBy(x => x.Entry.MachineName, StringComparer.OrdinalIgnoreCase).ToList();
            if (machines.Count == 0) AddPanelChild(machinePanel, Empty("该项目暂无可识别机台"));
            foreach (var machine in machines)
            {
                var e = machine.Entry;
                int? machineRate = ArchiveStatsRules.CompletionRate(machine.Active, machine.Completed, machine.NotApplicable);
                AddPanelChild(machinePanel, ProjectRow(e.MachineName, machine.Archives, machine.Completed,
                    machine.Active, machineRate, machine.Abnormal, machine.NotCompleted,
                    delegate { ShowArchiveList("项目机台归档 · " + e.MachineName, "按该机台的有效归档视图汇总；机台整体体检详情可从统计总览顶部入口查看。", rows.Where(x => x.MachineIdentity == e.MachineIdentity), delegate { RenderProjectDetail(projectName); }); }));
            }
            _content.Children.Add(machinePanel);

            var executorPanel = Panel("项目内实际执行人员",
                Text("按归档中可确认的实际执行/复核事件统计；不把归档导出人或导入人计作执行人员。点击人员可查看其个人执行分布。", MutedBrush, 11));
            var projectExecutors = (_aggregate.LatestPerTask ?? new List<ArchiveStatsEntry>())
                .Where(x => string.Equals(
                    string.IsNullOrWhiteSpace(x.ProjectName) ? ArchiveStatsRules.NoProject : x.ProjectName.Trim(),
                    projectName, StringComparison.OrdinalIgnoreCase))
                .SelectMany(entry => (entry.Executors ?? new List<ArchiveStatsExecutor>())
                    .Where(executor => executor != null && !string.IsNullOrWhiteSpace(executor.IdentityKey))
                    .Select(executor => new { Entry = entry, Executor = executor }))
                .GroupBy(x => x.Executor.IdentityKey, StringComparer.Ordinal)
                .Select(g => new
                {
                    Key = g.Key,
                    Name = g.First().Executor.Name,
                    EmployeeNo = g.First().Executor.EmployeeNo,
                    Actions = g.Sum(x => x.Executor.ActionCount),
                    Machines = g.Select(x => x.Entry.MachineIdentity).Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.Ordinal).Count(),
                    Archives = g.Select(x => x.Entry.FilePath).Where(x => !string.IsNullOrWhiteSpace(x))
                        .Distinct(StringComparer.OrdinalIgnoreCase).Count()
                })
                .OrderByDescending(x => x.Actions)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (projectExecutors.Count == 0)
                AddPanelChild(executorPanel, Empty("该项目暂无可确认的实际执行人员记录"));
            foreach (var executor in projectExecutors)
            {
                string label = executor.Name + (string.IsNullOrWhiteSpace(executor.EmployeeNo) ? "" : "（" + executor.EmployeeNo + "）");
                AddPanelChild(executorPanel, CompactRow(label,
                    executor.Actions + " 次执行/复核 · " + executor.Machines + " 台机 · " + executor.Archives + " 份来源归档",
                    AccentBrush, delegate { RenderPersonDetail(executor.Key); }));
            }
            _content.Children.Add(executorPanel);

            var projectArchives = rows.OrderByDescending(ArchiveStatsRules.VersionSortKey).ToList();
            var archivePanel = Panel("项目归档来源", Text("共 " + projectArchives.Count + " 份有效归档；默认展示最近 30 份。", MutedBrush, 11));
            foreach (var e in projectArchives.Take(30))
                AddPanelChild(archivePanel, CompactRow(e.TaskNo + " · " + e.TaskName,
                    e.MachineName + " · " + (e.ExportTimeText ?? "时间未记录") + " · " + e.FileName,
                    AccentBrush, delegate { OpenArchiveViewer(e.FilePath); }));
            if (projectArchives.Count > 30)
                AddPanelChild(archivePanel, ActionButton("查看全部项目归档（" + projectArchives.Count + " 份）", false,
                    delegate { ShowArchiveList("项目归档来源 · " + projectName, "该项目全部有效归档，按导出时间倒序排列。", projectArchives, delegate { RenderProjectDetail(projectName); }); }));
            _content.Children.Add(archivePanel);
        }

        private void RenderPersonDetail(string personKey)
        {
            var analysis = new ArchiveProjectPersonAnalysisService();
            var person = analysis.BuildPeople(_aggregate).FirstOrDefault(x => x.IdentityKey == personKey);
            if (person == null) { RenderProjectPeople(); return; }
            var machines = analysis.BuildPersonMachines(_aggregate, personKey);
            _content.Children.Clear();
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            heading.Children.Add(ActionButton("← 返回项目与人员", false, delegate { RenderProjectPeople(); }));
            heading.Children.Add(Text("实际执行人员 · " + person.Name, TextBrush, 20, FontWeights.SemiBold));
            heading.Children.Add(Text((string.IsNullOrWhiteSpace(person.EmployeeNo) ? "工号未记录" : "工号 " + person.EmployeeNo)
                + " · " + person.ActionCount + " 次执行/复核 · " + person.ProjectCount + " 个项目 · " + person.MachineCount
                + " 台机 · 来源归档 " + person.SourceArchiveCount, MutedBrush, 12));
            heading.Children.Add(Text("时间范围：" + (person.FirstActionText ?? "未知") + " 至 " + (person.LastActionText ?? "未知"), MutedBrush, 11));
            _content.Children.Add(heading);

            int personStatusTotal = person.StatusCompleted + person.StatusNotCompleted + person.StatusAbnormal
                + person.StatusNotApplicable + person.StatusNotRecorded;
            var personStatus = Panel("个人状态操作分布", Text("按本人实际发起的状态变更事件统计；同一检查项多次变更会分别计数，不等同于当前最终状态。", MutedBrush, 11));
            if (personStatusTotal == 0) AddPanelChild(personStatus, Empty("归档中没有可确认的个人状态变更记录"));
            else
            {
                AddStatusBar(personStatus, "完成", person.StatusCompleted, personStatusTotal, SuccessBrush, delegate { ShowPersonExecutionRecords(personKey, "完成", null, delegate { RenderPersonDetail(personKey); }); });
                AddStatusBar(personStatus, "未完成", person.StatusNotCompleted, personStatusTotal, WarningBrush, delegate { ShowPersonExecutionRecords(personKey, "未完成", null, delegate { RenderPersonDetail(personKey); }); });
                AddStatusBar(personStatus, "异常", person.StatusAbnormal, personStatusTotal, DangerBrush, delegate { ShowPersonExecutionRecords(personKey, "异常", null, delegate { RenderPersonDetail(personKey); }); });
                AddStatusBar(personStatus, "不适用", person.StatusNotApplicable, personStatusTotal, Brush("#8C83B8"), delegate { ShowPersonExecutionRecords(personKey, "不适用", null, delegate { RenderPersonDetail(personKey); }); });
                AddStatusBar(personStatus, "未记录", person.StatusNotRecorded, personStatusTotal, NeutralBrush, delegate { ShowPersonExecutionRecords(personKey, "未记录", null, delegate { RenderPersonDetail(personKey); }); });
            }
            _content.Children.Add(personStatus);

            var projectPanel = Panel("参与项目分布", Text("按本人实际执行/复核事件次数统计。点击项目查看项目整体状态和机台分布。", MutedBrush, 11));
            var projectActivity = machines.GroupBy(x => x.ProjectName, StringComparer.OrdinalIgnoreCase)
                .Select(g => new { Name = g.Key, Actions = g.Sum(x => x.ActionCount) })
                .OrderByDescending(x => x.Actions).ToList();
            int maxProjectActions = projectActivity.Count == 0 ? 0 : projectActivity.Max(x => x.Actions);
            if (projectActivity.Count == 0) AddPanelChild(projectPanel, Empty("暂无可统计的项目参与记录"));
            foreach (var item in projectActivity)
            {
                string name = item.Name;
                AddPanelChild(projectPanel, ActivityRow(name, item.Actions, maxProjectActions,
                    item.Actions + " 次执行/复核", delegate { RenderProjectDetail(name); }));
            }
            _content.Children.Add(projectPanel);

            var machinePanel = Panel("个人 × 机台执行分布", Text("以下仅表示该人员在对应机台上的执行/复核活动，不代表机台整体检查结果。", MutedBrush, 11));
            int maxMachineActions = machines.Count == 0 ? 0 : machines.Max(x => x.ActionCount);
            if (machines.Count == 0) AddPanelChild(machinePanel, Empty("暂无个人机台记录"));
            foreach (var machine in machines)
            {
                var captured = machine;
                AddPanelChild(machinePanel, ActivityRow(captured.MachineName ?? "机台未记录", captured.ActionCount, maxMachineActions,
                    captured.ProjectName + " · " + captured.ActionCount + " 次执行/复核 · " + captured.SourceArchiveCount
                    + " 份来源归档 · 最近 " + (captured.LastActionText ?? "时间未记录"),
                    delegate { RenderPersonMachineDetail(personKey, captured.MachineIdentity); }));
            }
            _content.Children.Add(machinePanel);

            var recentPanel = Panel("最近执行记录", Text("仅列出该人员可确认的现场执行/复核事件；点击可打开对应来源归档。", MutedBrush, 11));
            var recent = analysis.BuildRecentExecutions(_aggregate, personKey, null, 20);
            if (recent.Count == 0) AddPanelChild(recentPanel, Empty("暂无可显示的执行记录"));
            foreach (var record in recent)
            {
                string title = (string.IsNullOrWhiteSpace(record.CheckCode) ? "" : record.CheckCode + " · ")
                    + (record.ItemName ?? record.ActionType);
                string detail = (record.TimeText ?? "时间未记录") + " · " + record.ActionType
                    + (string.IsNullOrWhiteSpace(record.StatusText) ? "" : " · " + record.StatusText)
                    + (string.IsNullOrWhiteSpace(record.Remark) ? "" : " · " + record.Remark);
                AddPanelChild(recentPanel, CompactRow(title, detail, AccentBrush,
                    delegate { OpenArchiveViewer(record); }));
            }
            _content.Children.Add(recentPanel);
        }

        private void ShowPersonExecutionRecords(string personKey, string statusText, string machineIdentity, Action returnAction)
        {
            var records = new ArchiveProjectPersonAnalysisService()
                .BuildRecentExecutions(_aggregate, personKey, machineIdentity, 500)
                .Where(x => string.Equals(x.StatusText, statusText, StringComparison.Ordinal))
                .ToList();
            _content.Children.Clear();
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            heading.Children.Add(ActionButton("← 返回上一级", false, delegate { if (returnAction != null) returnAction(); }));
            heading.Children.Add(Text("个人执行记录 · " + statusText, TextBrush, 20, FontWeights.SemiBold));
            heading.Children.Add(Text("共 " + records.Count + " 条本人实际发起的状态变更事件；同一检查项多次变更会分别保留。", MutedBrush, 12));
            _content.Children.Add(heading);
            var panel = Panel("来源记录", null);
            if (records.Count == 0) AddPanelChild(panel, Empty("没有匹配的个人执行记录"));
            foreach (var record in records)
            {
                string title = (string.IsNullOrWhiteSpace(record.CheckCode) ? "" : record.CheckCode + " · ")
                    + (record.ItemName ?? record.ActionType);
                string detail = (record.TimeText ?? "时间未记录") + " · " + record.ActionType
                    + (string.IsNullOrWhiteSpace(record.Remark) ? "" : " · " + record.Remark);
                AddPanelChild(panel, CompactRow(title, detail, AccentBrush, delegate { OpenArchiveViewer(record); }));
            }
            _content.Children.Add(panel);
        }

        private void RenderPersonMachineDetail(string personKey, string machineIdentity)
        {
            var service = new ArchiveProjectPersonAnalysisService();
            var machine = service.BuildPersonMachines(_aggregate, personKey)
                .FirstOrDefault(x => string.Equals(x.MachineIdentity, machineIdentity, StringComparison.Ordinal));
            if (machine == null) return;
            _content.Children.Clear();
            var heading = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            heading.Children.Add(ActionButton("← 返回个人详情", false, delegate { RenderPersonDetail(personKey); }));
            heading.Children.Add(Text("个人 × 机台 · " + machine.MachineName, TextBrush, 20, FontWeights.SemiBold));
            heading.Children.Add(Text(machine.PersonName + " · " + machine.ProjectName + " · " + machine.ActionCount
                + " 次执行/复核 · 来源归档 " + machine.SourceArchiveCount, MutedBrush, 12));
            heading.Children.Add(Text("注意：这是个人在该机台上的活动汇总，不是机台整体体检报告。", WarningBrush, 11));
            _content.Children.Add(heading);
            int machineStatusTotal = machine.StatusCompleted + machine.StatusNotCompleted + machine.StatusAbnormal
                + machine.StatusNotApplicable + machine.StatusNotRecorded;
            var statusPanel = Panel("该人员在本机台的状态操作分布",
                Text("统计本人在此机台发起的状态变更事件；不代表机台全部人员的最终检查状态。", MutedBrush, 11));
            if (machineStatusTotal == 0) AddPanelChild(statusPanel, Empty("没有可确认的状态变更记录"));
            else
            {
                AddStatusBar(statusPanel, "完成", machine.StatusCompleted, machineStatusTotal, SuccessBrush, delegate { ShowPersonExecutionRecords(personKey, "完成", machineIdentity, delegate { RenderPersonMachineDetail(personKey, machineIdentity); }); });
                AddStatusBar(statusPanel, "未完成", machine.StatusNotCompleted, machineStatusTotal, WarningBrush, delegate { ShowPersonExecutionRecords(personKey, "未完成", machineIdentity, delegate { RenderPersonMachineDetail(personKey, machineIdentity); }); });
                AddStatusBar(statusPanel, "异常", machine.StatusAbnormal, machineStatusTotal, DangerBrush, delegate { ShowPersonExecutionRecords(personKey, "异常", machineIdentity, delegate { RenderPersonMachineDetail(personKey, machineIdentity); }); });
                AddStatusBar(statusPanel, "不适用", machine.StatusNotApplicable, machineStatusTotal, Brush("#8C83B8"), delegate { ShowPersonExecutionRecords(personKey, "不适用", machineIdentity, delegate { RenderPersonMachineDetail(personKey, machineIdentity); }); });
                AddStatusBar(statusPanel, "未记录", machine.StatusNotRecorded, machineStatusTotal, NeutralBrush, delegate { ShowPersonExecutionRecords(personKey, "未记录", machineIdentity, delegate { RenderPersonMachineDetail(personKey, machineIdentity); }); });
            }
            _content.Children.Add(statusPanel);
            var recentPanel = Panel("该人员在本机台的执行记录", Text("只显示该人员在此机台发生的状态操作和复核事件。", MutedBrush, 11));
            var recent = service.BuildRecentExecutions(_aggregate, personKey, machineIdentity, 30);
            if (recent.Count == 0) AddPanelChild(recentPanel, Empty("暂无可显示的执行记录"));
            foreach (var record in recent)
            {
                string title = (string.IsNullOrWhiteSpace(record.CheckCode) ? "" : record.CheckCode + " · ")
                    + (record.ItemName ?? record.ActionType);
                string detail = (record.TimeText ?? "时间未记录") + " · " + record.ActionType
                    + (string.IsNullOrWhiteSpace(record.StatusText) ? "" : " · " + record.StatusText)
                    + (string.IsNullOrWhiteSpace(record.Remark) ? "" : " · " + record.Remark);
                AddPanelChild(recentPanel, CompactRow(title, detail, AccentBrush,
                    delegate { OpenArchiveViewer(record); }));
            }
            _content.Children.Add(recentPanel);
            var panel = Panel("个人执行来源归档", null);
            var entries = _aggregate.LatestPerTask.Where(e => machine.ArchivePaths.Contains(e.FilePath, StringComparer.OrdinalIgnoreCase)
                && string.Equals(e.MachineIdentity, machineIdentity, StringComparison.Ordinal)).ToList();
            foreach (var e in entries)
                AddPanelChild(panel, CompactRow(e.TaskNo + " · " + e.TaskName,
                    (e.ExportTimeText ?? "时间未记录") + " · " + e.FileName,
                    AccentBrush, delegate { OpenArchiveViewer(e.FilePath); }));
            _content.Children.Add(panel);
        }

        private static bool IsMachineIdentified(ArchiveStatsEntry e)
        {
            return e != null && e.TaskNoRecognized && !string.IsNullOrWhiteSpace(e.MachineName)
                && e.MachineName != ArchiveStatsRules.NoMachine;
        }

        private static bool NeedsAttention(ArchiveStatsEntry e)
        {
            return e != null && (e.Abnormal > 0 || e.NotCompleted > 0 || e.OpenIssueCount > 0);
        }

        private void AddStatusBar(Panel parent, string label, int count, int total, Brush color, Action action)
        {
            parent.Children.Add(StatusBarRow(label, count, total, color, action));
        }

        /// <summary>把状态条行加入 Panel(...) 卡片（Border 内层的 StackPanel）。</summary>
        private void AddStatusBar(Border panel, string label, int count, int total, Brush color, Action action)
        {
            AddPanelChild(panel, StatusBarRow(label, count, total, color, action));
        }

        private UIElement StatusBarRow(string label, int count, int total, Brush color, Action action)
        {
            var row = new Grid { Margin = new Thickness(0, 5, 12, 5) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
            var labelText = Text(label, MutedBrush, 12);
            Grid.SetColumn(labelText, 0);
            row.Children.Add(labelText);
            var track = new Border { Background = Brush("#EEF1F5"), CornerRadius = new CornerRadius(5), Height = 10, VerticalAlignment = VerticalAlignment.Center };
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, count), GridUnitType.Star) });
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0, total - count), GridUnitType.Star) });
            var fill = new Border { Background = color, CornerRadius = new CornerRadius(5), Height = 10, HorizontalAlignment = HorizontalAlignment.Stretch };
            bar.Children.Add(fill);
            track.Child = bar;
            Grid.SetColumn(track, 1);
            row.Children.Add(track);
            var value = Text(count.ToString("N0"), TextBrush, 12, FontWeights.SemiBold);
            value.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(value, 2);
            row.Children.Add(value);
            return action == null ? (UIElement)row : ActionSurface(row, action, count <= 0);
        }

        private static UIElement Kpi(string label, string value, string note, Brush accent, Action action)
        {
            var stack = new StackPanel();
            stack.Children.Add(Text(label, MutedBrush, 12));
            stack.Children.Add(Text(value, accent, 27, FontWeights.SemiBold));
            stack.Children.Add(Text(note, MutedBrush, 10));
            var card = new Border
            {
                Background = Brushes.White, BorderBrush = BorderBrushSoft, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(17, 14, 17, 13),
                Margin = new Thickness(0, 0, 12, 0), Child = stack
            };
            return action == null ? (UIElement)card : ActionSurface(card, action, false);
        }

        private static void AddPanelChild(Border panel, UIElement child)
        {
            var stack = panel == null ? null : panel.Child as StackPanel;
            if (stack != null && child != null) stack.Children.Add(child);
        }

        private static Border Panel(string title, UIElement subtitle)
        {
            var stack = new StackPanel();
            stack.Children.Add(Text(title, TextBrush, 15, FontWeights.SemiBold));
            if (subtitle != null) stack.Children.Add(subtitle);
            return new Border
            {
                Background = Brushes.White, BorderBrush = BorderBrushSoft, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10), Padding = new Thickness(18), Child = stack
            };
        }

        private UIElement ProjectRow(string name, int archives, int completed, int active, int? rate, int abnormal, int notCompleted, Action action)
        {
            var grid = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(Text(name, TextBrush, 12, FontWeights.SemiBold));
            left.Children.Add(Text(archives + " 份归档 · 完成 " + completed + " / " + active
                + " · 异常 " + abnormal + " · 未完成 " + notCompleted, MutedBrush, 10));
            var track = new Border
            {
                Background = Brush("#EEF1F5"), CornerRadius = new CornerRadius(4),
                Height = 7, Width = 250, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 7, 0, 0)
            };
            track.Child = new Border
            {
                Background = rate.HasValue && rate.Value >= 100 ? SuccessBrush : AccentBrush,
                CornerRadius = new CornerRadius(4), Height = 7,
                Width = rate.HasValue ? 250.0 * Math.Max(0, Math.Min(100, rate.Value)) / 100.0 : 0,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            left.Children.Add(track);
            grid.Children.Add(left);
            var right = Text(rate.HasValue ? rate.Value + "%" : "—", rate.HasValue && rate.Value >= 100 ? SuccessBrush : AccentBrush, 15, FontWeights.SemiBold);
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 1);
            grid.Children.Add(right);
            return ActionSurface(grid, action, false);
        }

        private static UIElement ActivityRow(string title, int count, int maxCount, string detail, Action action)
        {
            var grid = new Grid { Margin = new Thickness(0, 11, 0, 0) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var left = new StackPanel();
            left.Children.Add(Text(title, TextBrush, 12, FontWeights.SemiBold));
            left.Children.Add(Text(detail, MutedBrush, 10));
            var track = new Border
            {
                Background = Brush("#EEF1F5"), CornerRadius = new CornerRadius(4),
                Height = 7, Width = 250, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 7, 0, 0)
            };
            track.Child = new Border
            {
                Background = AccentBrush, CornerRadius = new CornerRadius(4), Height = 7,
                Width = maxCount > 0 ? 250.0 * Math.Max(0, count) / maxCount : 0,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            left.Children.Add(track);
            grid.Children.Add(left);
            var value = Text(count.ToString("N0"), AccentBrush, 15, FontWeights.SemiBold);
            value.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            return ActionSurface(grid, action, count <= 0);
        }

        private static UIElement CompactRow(string title, string detail, Brush accent, Action action = null)
        {
            var stack = new StackPanel();
            stack.Children.Add(Text(title, TextBrush, 12, FontWeights.SemiBold));
            stack.Children.Add(Text(detail, MutedBrush, 10));
            var border = new Border
            {
                Background = Brush("#FAFBFD"), BorderBrush = BorderBrushSoft, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7), Padding = new Thickness(11, 9, 11, 9),
                Margin = new Thickness(0, 10, 0, 0), Child = stack
            };
            return action == null ? (UIElement)border : ActionSurface(border, action, false);
        }

        private static UIElement ActionSurface(UIElement content, Action action, bool disabled)
        {
            var button = new Button
            {
                Content = content,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Cursor = disabled ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand,
                IsEnabled = !disabled,
                FocusVisualStyle = null,
                ToolTip = disabled ? null : "点击查看对应归档明细",
                Template = CreateActionButtonTemplate()
            };
            button.Click += delegate { if (!disabled && action != null) action(); };
            return button;
        }

        private static ControlTemplate CreateActionButtonTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.SetBinding(Border.BorderThicknessProperty, new System.Windows.Data.Binding("BorderThickness")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            presenter.SetBinding(ContentPresenter.ContentProperty, new System.Windows.Data.Binding("Content")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            presenter.SetBinding(ContentPresenter.HorizontalAlignmentProperty, new System.Windows.Data.Binding("HorizontalContentAlignment")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            presenter.SetBinding(ContentPresenter.VerticalAlignmentProperty, new System.Windows.Data.Binding("VerticalContentAlignment")
            {
                RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent)
            });
            border.AppendChild(presenter);
            template.VisualTree = border;
            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(UIElement.OpacityProperty, 0.88));
            template.Triggers.Add(hover);
            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true };
            pressed.Setters.Add(new Setter(UIElement.OpacityProperty, 0.72));
            template.Triggers.Add(pressed);
            var disabled = new Trigger { Property = UIElement.IsEnabledProperty, Value = false };
            disabled.Setters.Add(new Setter(UIElement.OpacityProperty, 0.55));
            template.Triggers.Add(disabled);
            return template;
        }

        private void ShowArchiveList(string title, string description, IEnumerable<ArchiveStatsEntry> source, Action returnAction = null)
        {
            var rows = (source ?? Enumerable.Empty<ArchiveStatsEntry>())
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.FilePath))
                .GroupBy(e => e.FilePath, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderByDescending(ArchiveStatsRules.VersionSortKey)
                .ToList();

            _content.Children.Clear();
            var top = new StackPanel { Margin = new Thickness(0, 0, 0, 16) };
            top.Children.Add(ActionButton("← 返回上一级", false, delegate { if (returnAction != null) returnAction(); else RenderOverview(); }));
            top.Children.Add(Text(title, TextBrush, 19, FontWeights.SemiBold));
            top.Children.Add(Text(description, MutedBrush, 12));
            top.Children.Add(Text("共 " + rows.Count + " 份归档 · 点击单条记录可打开只读详情", MutedBrush, 11));
            _content.Children.Add(top);

            var panel = Panel("归档明细", null);
            if (rows.Count == 0)
                AddPanelChild(panel, Empty("当前筛选条件下没有可显示的归档。"));
            else
                foreach (var e in rows)
                {
                    string machine = IsMachineIdentified(e) ? e.MachineName : "机台未记录";
                    string meta = (e.ProjectName ?? ArchiveStatsRules.NoProject) + " · " + machine
                        + " · " + (e.ExportTimeText ?? "时间未记录") + " · 完成 " + e.Completed
                        + " / 未完成 " + e.NotCompleted + " / 异常 " + e.Abnormal;
                    AddPanelChild(panel, CompactRow(e.TaskNo + "  " + (e.TaskName ?? string.Empty), meta, AccentBrush,
                        delegate { OpenArchiveViewer(e.FilePath); }));
                }
            _content.Children.Add(panel);
        }

        private static UIElement Empty(string message)
        {
            return Text(message, MutedBrush, 12);
        }

        private static TextBlock Text(string value, Brush foreground, double size, FontWeight? weight = null)
        {
            return new TextBlock
            {
                Text = value ?? string.Empty, Foreground = foreground, FontSize = size,
                FontWeight = weight ?? FontWeights.Normal, TextWrapping = TextWrapping.Wrap
            };
        }

        private static Button ActionButton(string label, bool primary, RoutedEventHandler handler)
        {
            var button = new Button
            {
                Content = label, Height = 34, MinWidth = 92, Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(12, 0, 12, 0), Cursor = System.Windows.Input.Cursors.Hand,
                Background = primary ? Brush("#3975C6") : Brushes.White,
                Foreground = primary ? Brushes.White : TextBrush,
                BorderBrush = primary ? Brush("#3975C6") : BorderBrushSoft,
                BorderThickness = new Thickness(1),
                FocusVisualStyle = null,
                Template = CreateActionButtonTemplate()
            };
            button.Click += handler;
            return button;
        }

        private void OpenArchiveViewer(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            OpenArchiveViewer(path, null, null);
        }

        private void OpenArchiveViewer(ArchiveStatsExecutionRecord record)
        {
            if (record == null || string.IsNullOrWhiteSpace(record.FilePath)) return;
            OpenArchiveViewer(record.FilePath, record.CheckCode, record.ItemName);
        }

        private void OpenArchiveViewer(string path, string checkCode, string itemName)
        {
            var archiveHost = ResolveHostWindow() as ArchiveLibraryWindow;
            if (archiveHost != null)
            {
                // 统计页嵌入归档工作区时，优先切回归档明细并显示统一详情层，不再叠加子窗口。
                archiveHost.FocusArchive(path);
                return;
            }
            var window = new ArchiveViewerWindow(_svc, path, checkCode, itemName);
            ShowOwnedDialog(window);
            if (window.ImportedResult != null && ArchiveImported != null)
                ArchiveImported(window.ImportedResult);
        }

        private void OpenArchiveLibrary(IEnumerable<string> paths)
        {
            var window = new ArchiveLibraryWindow(_svc, paths);
            ShowOwnedDialog(window);
        }

        /// <summary>
        /// 统计页面可能被嵌入归档库窗口，StatsCenterWindow 本身并不一定显示过。
        /// 必须以当前实际承载该控件的可见窗口作为 Owner，不能回退到 this。
        /// </summary>
        private void ShowOwnedDialog(Window dialog)
        {
            if (dialog == null) return;
            var host = ResolveHostWindow();
            if (host != null && !ReferenceEquals(host, dialog))
            {
                dialog.Owner = host;
                dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else
            {
                var active = DialogService.ResolveOwner(null);
                if (active != null && active.IsVisible && !ReferenceEquals(active, dialog))
                {
                    dialog.Owner = active;
                    dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner;
                }
                else
                {
                    dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
            }
            dialog.ShowDialog();
        }

        /// <summary>
        /// 解析当前实际承载本控件的可见宿主窗口。
        /// 本窗口嵌入归档工作区时其 Content 根节点被移入 ArchiveLibraryWindow，而 StatsCenterWindow 自身从未显示；
        /// 对 Window 实例调用 Window.GetWindow(this) 会返回这个不可见窗口自身，不能作为 SaveFileDialog 或对话框宿主。
        /// 因此优先从已挂载的可视根节点向上查找窗口，找不到再回退到当前活动窗口。
        /// </summary>
        private Window ResolveHostWindow()
        {
            Window host = null;
            try { if (_mountedRoot != null) host = Window.GetWindow(_mountedRoot); } catch { }
            if (host != null && host.IsVisible) return host;
            try { host = DialogService.ResolveOwner(null); } catch { }
            return host != null && host.IsVisible ? host : null;
        }

        private static SolidColorBrush Brush(string color)
        {
            return new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        }
    }
}