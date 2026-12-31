using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>归档中识别出的实际执行人（来自 members.json 参与人员，仅含真实发生过执行动作的人）。</summary>
    public sealed class ArchiveStatsExecutor
    {
        public string Name { get; set; }
        public string EmployeeNo { get; set; }
        public int ActionCount { get; set; }
        public string FirstActionText { get; set; }
        public string LastActionText { get; set; }
        /// <summary>人员识别键：姓名 + 工号（工号缺失时仅姓名，不与其他同名者合并）。</summary>
        public string IdentityKey { get { return ArchiveStatsRules.PersonKey(Name, EmployeeNo); } }
    }

    /// <summary>
    /// 单份 .fclogx 归档的可信统计条目（阶段 2 统计口径的唯一数据源）。
    /// 全部字段来自归档快照本身（ArchiveVerifier 校验后的载荷 JSON），不读取当前工作台状态。
    /// </summary>
    public sealed class ArchiveStatsEntry
    {
        // ---------- 文件与校验 ----------
        public string FilePath { get; set; }
        public string FileName { get; set; }
        public bool IntegrityOk { get; set; }
        public string IntegrityText { get; set; }
        public string SignatureStatus { get; set; }
        public string SignatureText { get; set; }
        public List<string> Problems { get; set; }
        /// <summary>载荷 JSON 是否全部解析成功（失败时不参与统计，只进失败列表）。</summary>
        public bool Parsed { get; set; }
        /// <summary>状态计数来源：true=task.json Stats（导出人有效视图）；false=逐条解析 checklist（旧数据兜底）。</summary>
        public bool FromPayloadStats { get; set; }

        // ---------- 归档身份 ----------
        public string ArchiveId { get; set; }
        public string ArchiveNo { get; set; }
        public string FormatVersion { get; set; }
        public string TaskId { get; set; }
        public string TaskNo { get; set; }
        public string TaskName { get; set; }
        public bool TaskNoRecognized { get { return !string.IsNullOrWhiteSpace(TaskNo) && TaskNo != "(未识别)"; } }

        // ---------- 项目 / 机台 / 产品 ----------
        public string ProjectName { get; set; }
        public string MachineName { get; set; }
        /// <summary>机台组合识别键（任务编号 + 机台文本）；仅机台名相同不合并为同一台机。</summary>
        public string MachineIdentity { get; set; }
        public string ProductModel { get; set; }

        // ---------- 导出信息（导出人 ≠ 实际执行人） ----------
        public string ExporterUserId { get; set; }
        public string ExporterName { get; set; }
        public string ExporterEmployeeNo { get; set; }
        public string ExportTimeUtc { get; set; }
        public string ExportTimeText { get; set; }
        public long FileTicks { get; set; }

        // ---------- 状态计数（导出人有效视图） ----------
        public int TotalItems { get; set; }
        public int ActiveItems { get; set; }
        public int Completed { get; set; }
        public int NotCompleted { get; set; }
        public int Abnormal { get; set; }
        public int NotApplicable { get; set; }
        public int NotRecorded { get; set; }
        public int? CompletionRate { get { return ArchiveStatsRules.CompletionRate(ActiveItems, Completed, NotApplicable); } }

        // ---------- 记录计数 ----------
        public int EventCount { get; set; }
        public int ReviewCount { get; set; }
        public int UpdateCount { get; set; }
        public int IssueCount { get; set; }
        public int OpenIssueCount { get; set; }

        // ---------- 人员 ----------
        /// <summary>实际执行人（ActionCount&gt;0）；为空表示该归档没有可确认的执行事件。</summary>
        public List<ArchiveStatsExecutor> Executors { get; set; }
        /// <summary>members.json 是否存在且解析成功（false 时人员统计标注“人员信息不完整”）。</summary>
        public bool HasMemberPayload { get; set; }

        public ArchiveStatsEntry()
        {
            Problems = new List<string>();
            Executors = new List<ArchiveStatsExecutor>();
        }

        /// <summary>统计版本去重键（同一机台任务 + 同一导出人只计最新一份；任务编号未识别时按文件隔离）。</summary>
        public string DedupKey { get { return ArchiveStatsRules.DedupKey(this); } }
    }

    /// <summary>阶段 2 统计口径规则（唯一的规则实现，文档 docs/统计口径说明.md 与此对应）。</summary>
    public static class ArchiveStatsRules
    {
        public const string NoProject = "（未填写项目）";
        public const string NoMachine = "（未记录机台）";

        /// <summary>项目字段：取任务字段中的「项目 / 项目名称」；空值归入「（未填写项目）」，不丢弃。</summary>
        public static string ProjectField(List<KeyValuePair<string, string>> taskFields)
        {
            return FirstField(taskFields, "项目", "项目名称") ?? NoProject;
        }

        /// <summary>机台字段：任务编号是单机单装的机台任务标识；机台文本仅作展示与人工区分，不作为合并依据。</summary>
        public static string MachineField(List<KeyValuePair<string, string>> taskFields)
        {
            string v = FirstField(taskFields, "设备 / 机台", "机台", "设备", "设备/产线");
            return string.IsNullOrEmpty(v) ? NoMachine : v;
        }

        /// <summary>产品型号字段：优先「产品型号」，其次新产品型号 / 原产品型号。</summary>
        public static string ProductModelField(List<KeyValuePair<string, string>> taskFields)
        {
            return FirstField(taskFields, "产品型号", "新产品型号", "原产品型号");
        }

        /// <summary>机台组合识别键：任务编号 + 机台文本。仅机台名相同而任务不同 → 不同键，不自动合并。</summary>
        public static string MachineIdentity(ArchiveStatsEntry e)
        {
            return (e.TaskNoRecognized ? e.TaskNo : "（未识别任务）" + "|" + (e.FileName ?? string.Empty))
                 + "|" + (e.MachineName ?? NoMachine);
        }

        /// <summary>人员识别键：姓名 + 工号；无工号时仅按姓名（不与其他来源合并，展示时标注）。</summary>
        public static string PersonKey(string name, string employeeNo)
        {
            string n = (name ?? string.Empty).Trim();
            string no = (employeeNo ?? string.Empty).Trim();
            return no.Length > 0 ? n + "|" + no : n;
        }

        /// <summary>统计版本去重键：任务编号 + 导出人；任务编号未识别时不合并（按文件隔离）。</summary>
        public static string DedupKey(ArchiveStatsEntry e)
        {
            if (e == null) return Guid.NewGuid().ToString("N");
            if (!e.TaskNoRecognized) return "unrecognized|" + (e.FilePath ?? string.Empty).ToUpperInvariant();
            string exporter = !string.IsNullOrWhiteSpace(e.ExporterUserId)
                ? "u:" + e.ExporterUserId
                : "n:" + (e.ExporterName ?? string.Empty) + "|" + (e.ExporterEmployeeNo ?? string.Empty);
            return e.TaskNo + "|" + exporter;
        }

        /// <summary>
        /// 完成率分母规则：有效分母 = 有效条目 − 不适用（不适用不计入分母，未记录计入分母但不计完成）。
        /// 有效分母 ≤ 0 时返回 null（显示「—」，不显示 0%）。
        /// </summary>
        public static int? CompletionRate(int active, int completed, int notApplicable)
        {
            int effective = active - Math.Max(0, notApplicable);
            if (effective <= 0) return null;
            return (int)Math.Round(completed * 100.0 / effective);
        }

        /// <summary>取排序键：优先导出时间（UTC 文本，格式固定可字典序比较），其次文件修改时间。</summary>
        public static string VersionSortKey(ArchiveStatsEntry e)
        {
            return (e.ExportTimeUtc ?? string.Empty) + "|" + e.FileTicks.ToString(CultureInfo.InvariantCulture);
        }

        private static string FirstField(List<KeyValuePair<string, string>> fields, params string[] keys)
        {
            if (fields == null) return null;
            foreach (var k in keys)
            {
                foreach (var kv in fields)
                {
                    if (string.Equals(kv.Key, k, StringComparison.Ordinal))
                    {
                        string v = (kv.Value ?? string.Empty).Trim();
                        if (v.Length > 0) return v;
                    }
                }
            }
            return null;
        }
    }

    /// <summary>归档集合的聚合结果（按阶段 2 口径去重与排除）。</summary>
    public sealed class ArchiveStatsAggregate
    {
        /// <summary>全部归档条目（含校验失败与解析失败，用于失败列表展示）。</summary>
        public List<ArchiveStatsEntry> All { get; set; }
        /// <summary>完整性与解析均通过、可参与统计的条目。</summary>
        public List<ArchiveStatsEntry> Trusted { get; set; }
        /// <summary>去重后实际计入统计的条目（同一任务+同一导出人只计最新一份）。</summary>
        public List<ArchiveStatsEntry> Counted { get; set; }
        /// <summary>因去重被排除的历史版本（明细仍可查）。</summary>
        public List<ArchiveStatsEntry> ExcludedByDedup { get; set; }
        /// <summary>完整性校验或解析失败、被排除出正常统计的条目（单独提示）。</summary>
        public List<ArchiveStatsEntry> Failed { get; set; }
        /// <summary>按任务编号取每个任务最新一份（人员执行统计防重复累计的口径）。</summary>
        public List<ArchiveStatsEntry> LatestPerTask { get; set; }

        // 视图层合计（Counted 求和；注意：同一任务不同导出人的视图累加，清单条目会按视图重复，展示层必须标注口径）
        public int ViewCount { get; set; }
        public int TotalActive { get; set; }
        public int TotalCompleted { get; set; }
        public int TotalNotCompleted { get; set; }
        public int TotalAbnormal { get; set; }
        public int TotalNotApplicable { get; set; }
        public int TotalNotRecorded { get; set; }
        public int? CompletionRate { get; set; }

        public ArchiveStatsAggregate()
        {
            All = new List<ArchiveStatsEntry>();
            Trusted = new List<ArchiveStatsEntry>();
            Counted = new List<ArchiveStatsEntry>();
            ExcludedByDedup = new List<ArchiveStatsEntry>();
            Failed = new List<ArchiveStatsEntry>();
            LatestPerTask = new List<ArchiveStatsEntry>();
        }
    }

    /// <summary>
    /// 归档统计服务（阶段 2）：把 .fclogx 归档转换为可信统计条目并按口径聚合。
    /// 只读原始归档文件；所有数据经 ArchiveVerifier 完整性校验；不引入当前工作台状态。
    /// </summary>
    public sealed class ArchiveStatisticsService
    {
        private readonly AppPaths _paths;
        private readonly TimeService _time;

        /// <summary>time 可为 null（ArchiveVerifier 内部对 null 时间服务有兜底）。</summary>
        public ArchiveStatisticsService(AppPaths paths, TimeService time = null)
        {
            _paths = paths;
            _time = time;
        }

        /// <summary>逐份读取并校验归档，生成统计条目；失败文件生成带原因的失败条目，不抛异常中断整批。</summary>
        public List<ArchiveStatsEntry> Build(IEnumerable<string> paths)
        {
            var result = new List<ArchiveStatsEntry>();
            if (paths == null) return result;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in paths)
            {
                if (string.IsNullOrWhiteSpace(raw)) continue;
                string path;
                try { path = Path.GetFullPath(raw); } catch { continue; }
                if (!File.Exists(path)) continue;
                if (!seen.Add(path)) continue;
                result.Add(BuildOne(path));
            }
            return result;
        }

        public ArchiveStatsEntry BuildOne(string path)
        {
            var entry = new ArchiveStatsEntry
            {
                FilePath = path,
                FileName = SafeFileName(path),
                FileTicks = FileTicks(path)
            };
            try
            {
                var rv = new ArchiveVerifier(_paths, _time).Verify(path);
                entry.IntegrityOk = rv.IntegrityOk;
                entry.IntegrityText = rv.IntegrityText ?? (rv.IntegrityOk ? "通过" : "失败");
                entry.SignatureStatus = rv.SignatureStatus;
                entry.SignatureText = rv.SignatureText;
                if (rv.Problems != null) entry.Problems.AddRange(rv.Problems);
                entry.FormatVersion = rv.FormatVersion;
                if (!rv.IntegrityOk)
                {
                    entry.Parsed = false;
                    return entry; // 校验失败：不解析载荷，不参与统计
                }

                var parseProblems = new List<string>();
                var task = Parse<ArchiveTaskPayload>(rv.TaskJson, "task.json", parseProblems);
                var checklist = Parse<ArchiveChecklistPayload>(rv.ChecklistJson, "checklist.json", parseProblems);
                var history = Parse<ArchiveHistoryPayload>(rv.HistoryJson, "history.json", parseProblems);
                var members = Parse<ArchiveMembersPayload>(rv.MembersJson, "members.json", parseProblems);
                var updates = Parse<ArchiveUpdatesPayload>(rv.UpdatesJson, "updates.json", parseProblems);
                var issues = Parse<ArchiveIssuesPayload>(rv.IssuesJson, "issues.json", parseProblems);
                if (parseProblems.Count > 0)
                {
                    entry.Parsed = false;
                    entry.Problems.AddRange(parseProblems);
                    return entry;
                }
                entry.Parsed = true; // 全部载荷解析成功，可参与统计

                // 归档身份（归档编号来自 manifest / task.json，不使用任务编号兜底）
                if (rv.Manifest != null)
                {
                    entry.ArchiveId = rv.Manifest.ArchiveId;
                    entry.ArchiveNo = rv.Manifest.ArchiveNo;
                    entry.ExporterUserId = rv.Manifest.ExportedBy != null ? rv.Manifest.ExportedBy.UserId : null;
                    entry.ExporterName = rv.Manifest.ExportedBy != null ? rv.Manifest.ExportedBy.Name : null;
                    entry.ExporterEmployeeNo = rv.Manifest.ExportedBy != null ? rv.Manifest.ExportedBy.EmployeeNo : null;
                    entry.ExportTimeUtc = rv.Manifest.ExportTimeUtc;
                    entry.ExportTimeText = rv.Manifest.ExportTimeText;
                }
                entry.TaskNo = !string.IsNullOrEmpty(rv.TaskNo) ? rv.TaskNo : (task != null ? task.TaskNo : null);
                entry.TaskName = !string.IsNullOrEmpty(rv.TaskName) ? rv.TaskName : (task != null ? task.TaskName : null);
                // 任务字段（项目/机台/产品型号）：用局部兼容解析读取（见 ParseTaskFieldsRaw 注释）
                var taskFields = ParseTaskFieldsRaw(rv.TaskJson);
                entry.ProjectName = ArchiveStatsRules.ProjectField(taskFields);
                entry.MachineName = ArchiveStatsRules.MachineField(taskFields);
                entry.MachineIdentity = ArchiveStatsRules.MachineIdentity(entry);
                entry.ProductModel = ArchiveStatsRules.ProductModelField(taskFields);
                if (task != null)
                    entry.ArchiveNo = !string.IsNullOrEmpty(task.ArchiveNo) ? task.ArchiveNo : entry.ArchiveNo;

                // 状态计数：优先 task.json Stats（导出人有效视图的权威快照），缺失时逐条解析 checklist
                entry.FromPayloadStats = task != null && task.Stats != null;
                if (entry.FromPayloadStats)
                {
                    var s = task.Stats;
                    entry.TotalItems = s.TotalItems;
                    entry.ActiveItems = s.ActiveItems;
                    entry.Completed = s.ActiveCompleted;
                    entry.NotCompleted = s.ActiveNotCompleted;
                    entry.Abnormal = s.ActiveAbnormal;
                    entry.NotApplicable = s.ActiveNotApplicable;
                    entry.NotRecorded = s.ActiveNotRecorded;
                }
                else if (checklist != null && checklist.Items != null)
                {
                    foreach (var it in checklist.Items)
                    {
                        if (it == null || !it.IsActive) continue;
                        entry.ActiveItems++;
                        switch ((it.StatusText ?? string.Empty).Trim())
                        {
                            case "完成": entry.Completed++; break;
                            case "未完成": entry.NotCompleted++; break;
                            case "异常": entry.Abnormal++; break;
                            case "不适用": entry.NotApplicable++; break;
                            default: entry.NotRecorded++; break;
                        }
                    }
                }

                // 记录计数
                if (history != null)
                {
                    entry.EventCount = history.Events != null ? history.Events.Count : 0;
                    entry.ReviewCount = history.Reviews != null ? history.Reviews.Count : 0;
                }
                entry.UpdateCount = updates != null && updates.Updates != null ? updates.Updates.Count : 0;
                if (issues != null && issues.Issues != null)
                {
                    entry.IssueCount = issues.Issues.Count;
                    entry.OpenIssueCount = issues.Issues.Count(i => i != null && !i.IsClosed);
                }

                // 实际执行人：只取检查项操作事件与复核事件的操作人（members.json 的参与人员含建任务/导入等非执行动作，不作为执行统计来源）。
                // 执行事件按 EventText 显示文本识别（ItemEventTypes.Display 输出固定）：「状态记录」「手动新增」为现场执行；
                // 「导入新增」（清单导入）、「条目修改」（内容修订）、「条目撤销」不算现场执行。宁可少计不误计。
                entry.HasMemberPayload = members != null;
                if (history != null)
                {
                    if (history.Events != null)
                    {
                        foreach (var ev in history.Events)
                        {
                            if (ev == null) continue;
                            if (!IsExecutionEvent(ev.EventText)) continue;
                            Touch(entry.Executors, ev.OperatorText, ev.TimeText);
                        }
                    }
                    if (history.Reviews != null)
                    {
                        foreach (var rw in history.Reviews)
                        {
                            if (rw == null) continue;
                            Touch(entry.Executors, rw.ReviewerText, rw.TimeText);
                        }
                    }
                    entry.Executors.Sort((a, b) => b.ActionCount.CompareTo(a.ActionCount));
                }
            }
            catch (Exception ex)
            {
                entry.IntegrityOk = false;
                entry.IntegrityText = "无法读取";
                entry.Parsed = false;
                entry.Problems.Add("读取归档失败：" + ex.Message);
            }
            return entry;
        }

        /// <summary>按阶段 2 口径聚合：排除失败 → 去重 → 合计。</summary>
        public ArchiveStatsAggregate Aggregate(List<ArchiveStatsEntry> entries, bool onlyLatest = true)
        {
            var agg = new ArchiveStatsAggregate();
            if (entries == null) return agg;
            agg.All = entries.ToList();
            agg.Trusted = entries.Where(e => e.IntegrityOk && e.Parsed).ToList();
            agg.Failed = entries.Where(e => !(e.IntegrityOk && e.Parsed)).ToList();

            if (onlyLatest)
            {
                var groups = agg.Trusted.GroupBy(e => e.DedupKey, StringComparer.Ordinal).ToList();
                foreach (var g in groups)
                {
                    var latest = g.OrderByDescending(ArchiveStatsRules.VersionSortKey).First();
                    agg.Counted.Add(latest);
                    if (g.Count() > 1) agg.ExcludedByDedup.AddRange(g.Where(e => !ReferenceEquals(e, latest)));
                }
            }
            else
            {
                agg.Counted = agg.Trusted.ToList();
            }

            // 按任务取最新（人员执行统计口径：同一任务的事件集在各导出视图相同，只取最新一份防重复累计）
            agg.LatestPerTask = agg.Trusted
                .Where(e => e.TaskNoRecognized)
                .GroupBy(e => e.TaskNo, StringComparer.Ordinal)
                .Select(g => g.OrderByDescending(ArchiveStatsRules.VersionSortKey).First())
                .ToList();

            agg.ViewCount = agg.Counted.Count;
            foreach (var e in agg.Counted)
            {
                agg.TotalActive += e.ActiveItems;
                agg.TotalCompleted += e.Completed;
                agg.TotalNotCompleted += e.NotCompleted;
                agg.TotalAbnormal += e.Abnormal;
                agg.TotalNotApplicable += e.NotApplicable;
                agg.TotalNotRecorded += e.NotRecorded;
            }
            agg.CompletionRate = ArchiveStatsRules.CompletionRate(agg.TotalActive, agg.TotalCompleted, agg.TotalNotApplicable);
            return agg;
        }

        /// <summary>合并人员执行记录（输入应为 LatestPerTask，避免同一任务多人导出导致重复累计）。</summary>
        public List<ArchiveStatsExecutor> MergeExecutors(IEnumerable<ArchiveStatsEntry> entries)
        {
            var map = new Dictionary<string, ArchiveStatsExecutor>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                if (e == null || !e.HasMemberPayload) continue;
                foreach (var x in e.Executors)
                {
                    ArchiveStatsExecutor cur;
                    if (!map.TryGetValue(x.IdentityKey, out cur))
                    {
                        cur = new ArchiveStatsExecutor
                        {
                            Name = x.Name,
                            EmployeeNo = x.EmployeeNo,
                            FirstActionText = x.FirstActionText,
                            LastActionText = x.LastActionText,
                            ActionCount = 0
                        };
                        map[x.IdentityKey] = cur;
                    }
                    cur.ActionCount += x.ActionCount;
                }
            }
            return map.Values.OrderByDescending(x => x.ActionCount).ToList();
        }

        /// <summary>是否为现场执行事件：「状态记录」「手动新增」；导入新增、条目修改、条目撤销及未知文本不算。</summary>
        private static bool IsExecutionEvent(string eventText)
        {
            string t = (eventText ?? string.Empty).Trim();
            return t == "状态记录" || t == "手动新增";
        }

        /// <summary>
        /// 局部兼容处理（存量缺陷 #KV-1）：JavaScriptSerializer 默认把 List&lt;KeyValuePair&lt;string,string&gt;&gt; 反序列化为
        /// 键值全空的条目，导致归档 task.json 的 TaskFields（项目/机台/产品型号）经强类型解析不可用。
        /// 本方法改用 Dictionary&lt;string,object&gt; 原始结构提取 TaskFields，仅用于统计服务，不改公共序列化机制。
        /// </summary>
        private static List<KeyValuePair<string, string>> ParseTaskFieldsRaw(string taskJson)
        {
            var fields = new List<KeyValuePair<string, string>>();
            if (string.IsNullOrEmpty(taskJson)) return fields;
            var root = JsonHelper.DeserializeDict(taskJson);
            object arr;
            if (root == null || !root.TryGetValue("TaskFields", out arr) || arr == null) return fields;
            var items = arr as System.Collections.IEnumerable;
            if (items == null) return fields;
            foreach (var it in items)
            {
                var d = it as Dictionary<string, object>;
                if (d == null) continue;
                object k, v;
                d.TryGetValue("Key", out k);
                d.TryGetValue("Value", out v);
                fields.Add(new KeyValuePair<string, string>(
                    k != null ? Convert.ToString(k) : string.Empty,
                    v != null ? Convert.ToString(v) : string.Empty));
            }
            return fields;
        }

        /// <summary>解析「姓名（工号）」操作人文本；解析失败时以原文为键，不猜测归属。</summary>
        internal static void Touch(List<ArchiveStatsExecutor> executors, string operatorText, string timeText)
        {
            string text = (operatorText ?? string.Empty).Trim();
            if (text.Length == 0) return;
            string name = text, employeeNo = string.Empty, key = text;
            int open = text.IndexOf('（'), close = text.LastIndexOf('）');
            if (open > 0 && close == text.Length - 1 && close > open)
            {
                name = text.Substring(0, open).Trim();
                employeeNo = text.Substring(open + 1, close - open - 1).Trim();
                key = ArchiveStatsRules.PersonKey(name, employeeNo);
            }
            var cur = executors.FirstOrDefault(x => ArchiveStatsRules.PersonKey(x.Name, x.EmployeeNo) == key);
            if (cur == null)
            {
                cur = new ArchiveStatsExecutor { Name = name, EmployeeNo = employeeNo, FirstActionText = timeText };
                executors.Add(cur);
            }
            cur.ActionCount++;
            if (!string.IsNullOrEmpty(timeText)) cur.LastActionText = timeText;
        }

        private T Parse<T>(string json, string label, List<string> problems) where T : class
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                return JsonHelper.Deserialize<T>(json);
            }
            catch (Exception ex)
            {
                problems.Add(label + " 解析失败：" + ex.Message);
                return null;
            }
        }

        private static long FileTicks(string path)
        {
            try { return File.GetLastWriteTimeUtc(path).Ticks; } catch { return 0; }
        }

        private static string SafeFileName(string path)
        {
            try { return Path.GetFileName(path); } catch { return path; }
        }
    }
}
