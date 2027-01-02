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

        /// <summary>统计页请求只读打开某份归档（路径、检查编号、条目名称）；由承载的归档工作区在右侧内嵌打开。</summary>
        public event Action<string, string, string> ArchiveOpenRequested;

        /// <summary>统计页请求切到归档明细并按条件筛选；由承载的归档工作区执行，统计与明细共用同一份数据。</summary>
        public event Action<ArchiveDetailFilter> DetailFilterRequested;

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

            _sourceText = Text("数据来源：当前归档工作区已载入的正式归档  ·  只读读取 .fclogx，不修改原始归档  ·  所有数字、条目均可点击，切到「归档明细」按同一条件筛选", MutedBrush, 12);
            _sourceText.Margin = new Thickness(0, 0, 0, 16);
            _content.Children.Add(_sourceText);

            // KPI：每个数字都能下钻到归档明细（不再弹内部临时列表）
            var kpis = new UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 18) };
            kpis.Children.Add(Kpi("设备 / 机台", machineCount.ToString(), "按任务 + 机台组合识别；点击查看明细", AccentBrush,
                delegate { DrillDown(new ArchiveDetailFilter()); }));
            kpis.Children.Add(Kpi("项目数", projectCount.ToString(), "不含未填写项目；点击查看明细", AccentBrush,
                delegate { DrillDown(new ArchiveDetailFilter { ProjectName = null }); }));
            kpis.Children.Add(Kpi("有效归档", counted.Count.ToString(), "已排除失败、签名风险及历史版本", SuccessBrush,
                delegate { DrillDown(new ArchiveDetailFilter()); }));
            kpis.Children.Add(Kpi("待关注机台", attentionCount.ToString(), "存在异常/未完成/未关闭问题的机台", attentionCount > 0 ? WarningBrush : SuccessBrush,
                delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "attention" }); }));
            _content.Children.Add(kpis);

            // 检查项总体情况
            var statusPanel = Panel("检查项总体情况", Text("按有效归档的导出人视图汇总；不适用单独统计，不计入完成率分母。点击状态条切到归档明细按该状态筛选。", MutedBrush, 12));
            var statusGrid = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            statusGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            var total = Math.Max(0, _aggregate.TotalActive);
            var rate = _aggregate.CompletionRate.HasValue ? _aggregate.CompletionRate.Value + "%" : "—";
            var statusBars = new StackPanel();
            AddStatusBar(statusBars, "完成", _aggregate.TotalCompleted, total, SuccessBrush,
                delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "complete" }); });
            AddStatusBar(statusBars, "未完成", _aggregate.TotalNotCompleted, total, WarningBrush,
                delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "notcompleted" }); });
            AddStatusBar(statusBars, "异常", _aggregate.TotalAbnormal, total, DangerBrush,
                delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "abnormal" }); });
            AddStatusBar(statusBars, "未记录", _aggregate.TotalNotRecorded, total, NeutralBrush,
                delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "notrecorded" }); });
            AddStatusBar(statusBars, "不适用", _aggregate.TotalNotApplicable, total, Brush("#8C83B8"),
                delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "notapplicable" }); });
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

            // 项目 / 执行人 / 待关注（三栏，全部可点击下钻）
            var columns = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.1, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
            columns.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.9, GridUnitType.Star) });

            var projects = Panel("按项目", Text("按项目汇总有效归档；点击任一项目切到归档明细并按该项目筛选。", MutedBrush, 12));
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
                    string captured = p.Name;
                    AddPanelChild(projects, ProjectRow(p.Name, p.Archives, p.Completed, p.Active, pct, p.Abnormal, p.NotCompleted,
                        delegate { DrillDown(new ArchiveDetailFilter { ProjectName = captured }); }));
                }
                if (counted.Select(e => e.ProjectName ?? ArchiveStatsRules.NoProject).Distinct(StringComparer.OrdinalIgnoreCase).Count() > projectRows.Count)
                    AddPanelChild(projects, ActionButton("查看全部项目归档", false, delegate { DrillDown(new ArchiveDetailFilter()); }));
            }
            columns.Children.Add(projects);

            // 人员：区分「导出人」（归档归属）与「实际执行人」（现场执行），两者都可下钻
            var people = Panel("按人员", Text("上：导出人（归档归属）；下：执行人（归档中可确认的现场执行/复核记录）。点击任一条目切到归档明细按该人筛选。", MutedBrush, 12));
            AddPanelChild(people, Text("导出人（归档归属）", MutedBrush, 11, FontWeights.SemiBold));
            var exporterRows = counted.GroupBy(e => e.ExporterName ?? string.Empty)
                .Where(g => !string.IsNullOrWhiteSpace(g.Key))
                .Select(g => new
                {
                    Name = g.Key,
                    Archives = g.Count(),
                    Abnormal = g.Sum(x => x.Abnormal),
                    NotCompleted = g.Sum(x => x.NotCompleted),
                    Active = g.Sum(x => x.ActiveItems),
                    Completed = g.Sum(x => x.Completed),
                    NotApplicable = g.Sum(x => x.NotApplicable)
                })
                .OrderByDescending(x => x.Abnormal + x.NotCompleted).ThenByDescending(x => x.Archives)
                .Take(6).ToList();
            if (exporterRows.Count == 0) AddPanelChild(people, Empty("暂无可统计的人员归档"));
            foreach (var item in exporterRows)
            {
                string exporter = item.Name;
                int? pct = ArchiveStatsRules.CompletionRate(item.Active, item.Completed, item.NotApplicable);
                AddPanelChild(people, ProjectRow(item.Name, item.Archives, item.Completed,
                    item.Active, pct, item.Abnormal, item.NotCompleted,
                    delegate { DrillDown(new ArchiveDetailFilter { ExporterName = exporter }); }));
            }

            // 实际执行人：来自归档事件（不是导出人），口径与人员明细一致
            var executorRows = new ArchiveProjectPersonAnalysisService().BuildPeople(_aggregate)
                .OrderByDescending(x => x.ActionCount)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Take(6).ToList();
            var executorCaption = Text("执行人（现场执行/复核）", MutedBrush, 11, FontWeights.SemiBold);
            executorCaption.Margin = new Thickness(0, 14, 0, 0);
            AddPanelChild(people, executorCaption);
            if (executorRows.Count == 0)
                AddPanelChild(people, Empty("归档中没有可确认的实际执行记录（导出人不计作执行人）"));
            foreach (var person in executorRows)
            {
                string key = person.IdentityKey;
                string label = person.Name + (string.IsNullOrWhiteSpace(person.EmployeeNo) ? "" : "（" + person.EmployeeNo + "）");
                AddPanelChild(people, CompactRow(label,
                    person.ActionCount + " 次执行/复核 · " + person.ProjectCount + " 个项目 · " + person.MachineCount
                    + " 台机 · 来源归档 " + person.SourceArchiveCount + " 份",
                    AccentBrush, delegate { DrillDown(new ArchiveDetailFilter { ExecutorKey = key }); }));
            }
            Grid.SetColumn(people, 1);
            columns.Children.Add(people);

            var attention = Panel("待关注", Text("存在异常、未完成或未关闭问题的机台归档；点击查看该机台明细。", MutedBrush, 12));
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
                    string keyword = IsMachineIdentified(e) ? e.MachineName : e.TaskNo;
                    AddPanelChild(attention, CompactRow(machine, detail, DangerBrush,
                        delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "attention", Keyword = keyword }); }));
                }
            Grid.SetColumn(attention, 2);
            columns.Children.Add(attention);
            _content.Children.Add(columns);

            var recent = Panel("最近归档", Text("按归档导出时间排序，展示最新 " + Math.Min(8, Math.Max(0, counted.Count)) + " 份有效归档；点击直接打开只读内容。", MutedBrush, 12));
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
                var excluded = Panel("未计入正常统计的归档", Text("以下归档仍保留原文件；点击查看原因与原始归档。", MutedBrush, 12));
                if (_aggregate.Failed.Count > 0)
                    AddPanelChild(excluded, CompactRow("校验或载荷失败", _aggregate.Failed.Count + " 份归档已排除，点击在归档明细中查看", DangerBrush,
                        delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "bad" }); }));
                if (_aggregate.SignatureRisk.Count > 0)
                    AddPanelChild(excluded, CompactRow("签名风险", _aggregate.SignatureRisk.Count + " 份归档已隔离，点击在归档明细中查看", WarningBrush,
                        delegate { DrillDown(new ArchiveDetailFilter { OutcomeTag = "bad" }); }));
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

        /// <summary>
        /// 统一下钻：不再在统计页内另开一份「临时归档列表」（那会与归档明细的筛选、统计口径脱节），
        /// 而是切到归档明细页并应用同一套真实筛选器，用户可继续在明细里改条件、点开归档查看内容。
        /// </summary>
        /// <summary>
        /// 统一下钻：不再在统计页内另开「临时归档列表」（会与归档明细的筛选和口径脱节），
        /// 而是切到归档明细页并应用同一套真实筛选器，用户可继续改条件、点开归档查看内容。
        /// </summary>
        private void DrillDown(ArchiveDetailFilter filter)
        {
            if (DetailFilterRequested != null)
            {
                DetailFilterRequested(filter ?? new ArchiveDetailFilter());
                return;
            }
            DialogService.Warn(ResolveHostWindow(), "查看归档明细",
                "当前归档明细页不可用，无法按条件筛选归档。请在左侧「归档与统计」中查看。");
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
            if (string.IsNullOrWhiteSpace(path)) return;
            if (ArchiveOpenRequested != null)
            {
                ArchiveOpenRequested(path, checkCode, itemName);
                return;
            }
            DialogService.Warn(ResolveHostWindow(), "打开归档", "当前归档工作区不可用，无法打开归档：\n" + path);
        }

        /// <summary>
        /// 解析当前实际承载本控件的可见宿主窗口。
        /// 本窗口嵌入归档工作区时其 Content 根节点被移入 ArchiveWorkspaceView 宿主，而 StatsCenterWindow 自身从未显示；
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