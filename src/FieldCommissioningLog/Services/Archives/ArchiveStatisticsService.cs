using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FieldCommissioningLog.Helpers;
using FieldCommissioningLog.Models;

namespace FieldCommissioningLog.Services
{
    /// <summary>归档中识别出的实际执行人（来自 history.json 中的现场执行事件与复核事件）。</summary>
    public sealed class ArchiveStatsExecutor
    {
        public string Name { get; set; }
        public string EmployeeNo { get; set; }
        public int ActionCount { get; set; }
        public int StatusCompleted { get; set; }
        public int StatusNotCompleted { get; set; }
        public int StatusAbnormal { get; set; }
        public int StatusNotApplicable { get; set; }
        public int StatusNotRecorded { get; set; }
        public string FirstActionText { get; set; }
        public string LastActionText { get; set; }
        /// <summary>人员识别键：姓名 + 工号（工号缺失时仅姓名，不与其他同名者合并）。</summary>
        public string IdentityKey { get { return ArchiveStatsRules.PersonKey(Name, EmployeeNo); } }
    }

    /// <summary>可追溯到原归档的实际执行/复核事件。</summary>
    public sealed class ArchiveStatsExecutionRecord
    {
        public string PersonKey { get; set; }
        public string PersonName { get; set; }
        public string EmployeeNo { get; set; }
        public string ActionType { get; set; }
        public string CheckCode { get; set; }
        public string ItemName { get; set; }
        public string StatusText { get; set; }
        public string TimeText { get; set; }
        public string Remark { get; set; }
        public string FilePath { get; set; }
        public string TaskNo { get; set; }
        public string MachineIdentity { get; set; }
        public string MachineName { get; set; }
        public string ProjectName { get; set; }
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
        /// <summary>已携带签名但未通过完整验证（无效/不受信任/过期/验证失败）：隔离出正常统计层，不与可信来源混计。</summary>
        public bool HasSignatureRisk { get { return ArchiveStatsRules.IsSignatureRisk(SignatureStatus); } }
        public List<string> Problems { get; set; }
        /// <summary>必需载荷（task/checklist/history）解析成功；缺失/为空/JSON null 均视为结构不完整（false 时不参与统计）。</summary>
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
        /// <summary>机台组合识别键；任务编号或机台标识缺失时按归档文件隔离。</summary>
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
        public List<ArchiveStatsExecutionRecord> ExecutionRecords { get; set; }
        /// <summary>归档中保留的问题记录详情（含处理过程与复测/关闭信息），用于机台体检追溯。</summary>
        public List<ReportIssueRow> Issues { get; set; }
        /// <summary>归档中的软件更新明细，用于机台维度追踪版本变化。</summary>
        public List<ReportUpdateRow> Updates { get; set; }
        /// <summary>members.json 是否存在且解析成功（false 时人员统计标注“人员信息不完整”）。</summary>
        public bool HasMemberPayload { get; set; }

        public ArchiveStatsEntry()
        {
            Problems = new List<string>();
            Executors = new List<ArchiveStatsExecutor>();
            ExecutionRecords = new List<ArchiveStatsExecutionRecord>();
            Issues = new List<ReportIssueRow>();
            Updates = new List<ReportUpdateRow>();
        }

        /// <summary>统计版本去重键（同一机台任务 + 同一导出人只计最新一份；任务编号或机台标识缺失时按文件隔离）。</summary>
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

        /// <summary>机台组合识别键：任务编号 + 机台文本；任一身份字段缺失时按归档文件隔离，不自动合并。</summary>
        public static string MachineIdentity(ArchiveStatsEntry e)
        {
            if (e == null) return "archive|（空条目）";
            // 缺少任务编号或机台标识时，无法证明两份归档属于同一台设备；按归档文件身份隔离。
            if (!e.TaskNoRecognized || string.IsNullOrWhiteSpace(e.MachineName)
                || string.Equals(e.MachineName, NoMachine, StringComparison.Ordinal))
                return "archive|" + ArchiveFileIdentity(e);
            return "machine|" + e.TaskNo.Trim().ToUpperInvariant() + "|" + e.MachineName.Trim().ToUpperInvariant();
        }

        private static string ArchiveFileIdentity(ArchiveStatsEntry e)
        {
            string identity = !string.IsNullOrWhiteSpace(e.FilePath) ? e.FilePath
                : (!string.IsNullOrWhiteSpace(e.ArchiveId) ? e.ArchiveId : e.FileName);
            return (identity ?? string.Empty).Trim().ToUpperInvariant();
        }

        /// <summary>人员识别键：姓名 + 工号；无工号时仅按姓名（不与其他来源合并，展示时标注）。</summary>
        public static string PersonKey(string name, string employeeNo)
        {
            string n = (name ?? string.Empty).Trim();
            string no = (employeeNo ?? string.Empty).Trim();
            return no.Length > 0 ? n + "|" + no : n;
        }

        /// <summary>统计版本去重键：任务编号 + 机台文本 + 导出人；任一身份字段缺失时按文件隔离。</summary>
        public static string DedupKey(ArchiveStatsEntry e)
        {
            if (e == null) return "archive|（空条目）";
            // 任务编号、机台标识或导出人身份缺失时不猜测版本关系，逐份归档独立计数。
            bool hasMachineIdentity = !string.IsNullOrWhiteSpace(e.MachineName)
                && !string.Equals(e.MachineName, NoMachine, StringComparison.Ordinal);
            bool hasExporterIdentity = !string.IsNullOrWhiteSpace(e.ExporterUserId)
                || !string.IsNullOrWhiteSpace(e.ExporterName)
                || !string.IsNullOrWhiteSpace(e.ExporterEmployeeNo);
            if (!e.TaskNoRecognized || !hasMachineIdentity || !hasExporterIdentity)
                return "archive|" + ArchiveFileIdentity(e);
            string exporter = !string.IsNullOrWhiteSpace(e.ExporterUserId)
                ? "u:" + e.ExporterUserId
                : "n:" + (e.ExporterName ?? string.Empty) + "|" + (e.ExporterEmployeeNo ?? string.Empty);
            return e.TaskNo.Trim().ToUpperInvariant() + "|" + exporter + "|" + e.MachineName.Trim().ToUpperInvariant();
        }

        /// <summary>
        /// 签名状态分层（阶段 2 口径）：已携带签名但未通过完整验证（无效/证书不受信任/证书过期/验证失败）
        /// → 归档隔离出正常统计层（SignatureRisk），不得与可信来源混计；
        /// 未提供签名（NotProvided，当前允许使用）与签名有效（Valid）→ 正常统计层，仅在界面标注签名状态。
        /// </summary>
        public static bool IsSignatureRisk(string signatureStatus)
        {
            return signatureStatus == ArchiveSignatureStatus.Invalid
                || signatureStatus == ArchiveSignatureStatus.Untrusted
                || signatureStatus == ArchiveSignatureStatus.Expired
                || signatureStatus == ArchiveSignatureStatus.Error;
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

        private static string NormalizeFieldKey(string value)
        {
            return (value ?? string.Empty).Trim()
                .Replace(" ", string.Empty)
                .Replace("\t", string.Empty)
                .Replace("　", string.Empty)
                .Replace("／", "/");
        }

        private static string FirstField(List<KeyValuePair<string, string>> fields, params string[] keys)
        {
            if (fields == null) return null;
            foreach (var k in keys)
            {
                foreach (var kv in fields)
                {
                    if (string.Equals(NormalizeFieldKey(kv.Key), NormalizeFieldKey(k), StringComparison.OrdinalIgnoreCase))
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
        /// <summary>完全可信：完整性通过、必需载荷解析成功、无签名风险（未签名或签名有效）→ 参与正常统计。</summary>
        public List<ArchiveStatsEntry> Trusted { get; set; }
        /// <summary>签名风险层：完整性通过、载荷可解析，但已携带签名且验签未通过（无效/不受信任/过期/验证失败）。
        /// 哈希完整性通过只证明内容未被改动，不证明来源身份；该层与可信来源分开，不计入正常统计。</summary>
        public List<ArchiveStatsEntry> SignatureRisk { get; set; }
        /// <summary>去重后实际计入统计的条目（同一任务+机台+导出人只计最新一份）。</summary>
        public List<ArchiveStatsEntry> Counted { get; set; }
        /// <summary>因去重被排除的历史版本（明细仍可查）。</summary>
        public List<ArchiveStatsEntry> ExcludedByDedup { get; set; }
        /// <summary>完整性校验或解析失败、被排除出正常统计的条目（单独提示）。</summary>
        public List<ArchiveStatsEntry> Failed { get; set; }
        /// <summary>按任务编号+机台取每台机最新一份（人员执行统计防重复累计的口径）。</summary>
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
            SignatureRisk = new List<ArchiveStatsEntry>();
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

                // 载荷分层（阶段 2 口径）：
                // 必需载荷 task/checklist/history —— 缺失、为空或 JSON null 都视为结构不完整（Parsed=false，进失败层）；
                // 可选载荷 members/updates/issues —— 缺失按兼容规则处理（计数按 0 / 人员信息标注不完整），其余统计继续。
                var parseProblems = new List<string>();
                var optionalNotes = new List<string>();
                var task = Parse<ArchiveTaskPayload>(rv.TaskJson, "task.json", parseProblems, true);
                var checklist = Parse<ArchiveChecklistPayload>(rv.ChecklistJson, "checklist.json", parseProblems, true);
                var history = Parse<ArchiveHistoryPayload>(rv.HistoryJson, "history.json", parseProblems, true);
                var members = Parse<ArchiveMembersPayload>(rv.MembersJson, "members.json", parseProblems, false);
                var updates = Parse<ArchiveUpdatesPayload>(rv.UpdatesJson, "updates.json", parseProblems, false);
                var issues = Parse<ArchiveIssuesPayload>(rv.IssuesJson, "issues.json", parseProblems, false);
                if (parseProblems.Count > 0)
                {
                    entry.Parsed = false;
                    entry.Problems.AddRange(parseProblems);
                    return entry;
                }
                entry.Parsed = true; // 必需载荷全部解析成功，可参与统计
                if (members == null) optionalNotes.Add("members.json 缺失或为空：人员信息按不完整处理，其余统计继续");
                if (updates == null) optionalNotes.Add("updates.json 缺失或为空：软件更新记录按 0 条处理");
                if (issues == null) optionalNotes.Add("issues.json 缺失或为空：问题记录按 0 条处理");
                entry.Problems.AddRange(optionalNotes);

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
                entry.Updates = updates != null && updates.Updates != null ? updates.Updates.Where(u => u != null).ToList() : new List<ReportUpdateRow>();
                entry.UpdateCount = entry.Updates.Count;
                if (issues != null && issues.Issues != null)
                {
                    // 明细与汇总必须使用同一份过滤后的记录，避免空元素被计入问题总数却无法在追踪表中查看。
                    entry.Issues = issues.Issues.Where(i => i != null).ToList();
                    entry.IssueCount = entry.Issues.Count;
                    entry.OpenIssueCount = entry.Issues.Count(i => !i.IsClosed);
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
                            string status = StatusAfterChange(ev.StatusChangeText);
                            Touch(entry.Executors, ev.OperatorText, ev.TimeText, status);
                            entry.ExecutionRecords.Add(CreateExecutionRecord(entry, ev.OperatorText, ev.EventText,
                                ev.Code, ev.Name, status, ev.TimeText, ev.Remark));
                        }
                    }
                    if (history.Reviews != null)
                    {
                        foreach (var rw in history.Reviews)
                        {
                            if (rw == null) continue;
                            Touch(entry.Executors, rw.ReviewerText, rw.TimeText);
                            entry.ExecutionRecords.Add(CreateExecutionRecord(entry, rw.ReviewerText, "验收复核",
                                rw.Code, rw.Name, rw.ResultText, rw.TimeText, rw.Remark));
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

        /// <summary>按阶段 2 口径聚合：签名分层 → 排除失败 → 去重 → 合计。</summary>
        public ArchiveStatsAggregate Aggregate(List<ArchiveStatsEntry> entries, bool onlyLatest = true)
        {
            var agg = new ArchiveStatsAggregate();
            if (entries == null) return agg;
            agg.All = entries.ToList();
            // 分层规则：完整性失败或必需载荷缺失 → Failed；签名已携带但验签未通过 → SignatureRisk（隔离，不与可信来源混计）；
            // 其余（未签名或签名有效）→ Trusted，参与正常统计。哈希完整性通过 ≠ 来源身份可信，两层分开。
            agg.Trusted = entries.Where(e => e.IntegrityOk && e.Parsed && !e.HasSignatureRisk).ToList();
            agg.SignatureRisk = entries.Where(e => e.IntegrityOk && e.Parsed && e.HasSignatureRisk).ToList();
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

            // 人员执行统计口径：按机台组合（任务编号+机台文本）取最新一份。
            // 同一任务编号出现在不同机台（单机单装复用编号）时各机台事件集相互独立，必须都保留，不得按任务编号合并丢失；
            // 同一机台任务的多导出视图事件集相同，只取最新一份防重复累计。
            agg.LatestPerTask = agg.Trusted
                .GroupBy(e => e.MachineIdentity, StringComparer.Ordinal)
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

        /// <summary>合并人员执行记录（输入应为 LatestPerTask，避免同一任务多人导出导致重复累计）。
        /// 时间聚合：最早/最近执行时间取各归档记录中的最小/最大值（时间文本为定宽 yyyy-MM-dd HH:mm:ss，字典序即时间序）。</summary>
        public List<ArchiveStatsExecutor> MergeExecutors(IEnumerable<ArchiveStatsEntry> entries)
        {
            var map = new Dictionary<string, ArchiveStatsExecutor>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                if (e == null || e.Executors == null) continue; // members.json 是可选载荷，执行人以 history.json 实际事件为准
                foreach (var x in e.Executors)
                {
                    if (x == null || string.IsNullOrWhiteSpace(x.IdentityKey)) continue;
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
                    cur.FirstActionText = EarlierTime(cur.FirstActionText, x.FirstActionText);
                    cur.LastActionText = LaterTime(cur.LastActionText, x.LastActionText);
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

        private static ArchiveStatsExecutionRecord CreateExecutionRecord(ArchiveStatsEntry entry, string operatorText,
            string actionType, string checkCode, string itemName, string statusText, string timeText, string remark)
        {
            string text = (operatorText ?? string.Empty).Trim();
            string name = text;
            string employeeNo = string.Empty;
            int open = text.IndexOf('（'), close = text.LastIndexOf('）');
            if (open > 0 && close == text.Length - 1 && close > open)
            {
                name = text.Substring(0, open).Trim();
                employeeNo = text.Substring(open + 1, close - open - 1).Trim();
            }
            return new ArchiveStatsExecutionRecord
            {
                PersonKey = ArchiveStatsRules.PersonKey(name, employeeNo),
                PersonName = name,
                EmployeeNo = employeeNo,
                ActionType = actionType,
                CheckCode = checkCode,
                ItemName = itemName,
                StatusText = statusText,
                TimeText = timeText,
                Remark = remark,
                FilePath = entry.FilePath,
                TaskNo = entry.TaskNo,
                MachineIdentity = entry.MachineIdentity,
                MachineName = entry.MachineName,
                ProjectName = entry.ProjectName
            };
        }

        /// <summary>解析「姓名（工号）」操作人文本；解析失败时以原文为键，不猜测归属。</summary>
        internal static void Touch(List<ArchiveStatsExecutor> executors, string operatorText, string timeText, string statusText = null)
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
                cur = new ArchiveStatsExecutor { Name = name, EmployeeNo = employeeNo };
                executors.Add(cur);
            }
            cur.ActionCount++;
            switch ((statusText ?? string.Empty).Trim())
            {
                case "完成": cur.StatusCompleted++; break;
                case "未完成": cur.StatusNotCompleted++; break;
                case "异常": cur.StatusAbnormal++; break;
                case "不适用": cur.StatusNotApplicable++; break;
                case "未记录": cur.StatusNotRecorded++; break;
            }
            // 事件按遍历顺序到达，首末时间按时间文本比较维护（不依赖遍历顺序）；空时间不参与比较
            cur.FirstActionText = EarlierTime(cur.FirstActionText, timeText);
            cur.LastActionText = LaterTime(cur.LastActionText, timeText);
        }

        private static string StatusAfterChange(string statusChangeText)
        {
            if (string.IsNullOrWhiteSpace(statusChangeText)) return null;
            int arrow = statusChangeText.LastIndexOf("→", StringComparison.Ordinal);
            if (arrow < 0) return null;
            string value = statusChangeText.Substring(arrow + 1).Trim();
            switch (value)
            {
                case "完成":
                case "未完成":
                case "异常":
                case "不适用":
                case "未记录":
                    return value;
                default:
                    return null;
            }
        }

        /// <summary>取较早的时间文本（定宽 yyyy-MM-dd HH:mm:ss 字典序即时间序；空值视为未知，返回另一个值）。</summary>
        private static string EarlierTime(string a, string b)
        {
            if (string.IsNullOrEmpty(a)) return b;
            if (string.IsNullOrEmpty(b)) return a;
            return string.CompareOrdinal(a, b) <= 0 ? a : b;
        }

        /// <summary>取较晚的时间文本（定宽 yyyy-MM-dd HH:mm:ss 字典序即时间序；空值视为未知，返回另一个值）。</summary>
        private static string LaterTime(string a, string b)
        {
            if (string.IsNullOrEmpty(a)) return b;
            if (string.IsNullOrEmpty(b)) return a;
            return string.CompareOrdinal(a, b) >= 0 ? a : b;
        }

        /// <summary>
        /// 解析单个载荷 JSON。required=true 时：内容缺失/为空/JSON null（反序列化得 null）都记录为问题，
        /// 使必需载荷不完整的归档进入失败层而不是被当成解析成功。
        /// </summary>
        private T Parse<T>(string json, string label, List<string> problems, bool required) where T : class
        {
            if (string.IsNullOrWhiteSpace(json))
            {
                if (required) problems.Add(label + " 缺失或为空（归档结构不完整）");
                return null;
            }
            try
            {
                var value = JsonHelper.Deserialize<T>(json);
                if (value == null && required) problems.Add(label + " 内容为空（JSON null），归档结构不完整");
                return value;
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
