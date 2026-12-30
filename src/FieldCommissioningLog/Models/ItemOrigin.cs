using System;
using System.Collections.Generic;
using System.Linq;
using FieldCommissioningLog.Helpers;

namespace FieldCommissioningLog.Models
{
    /// <summary>
    /// §7.5 来源基线：Excel/文档导入或现场个人新增时的初始内容快照。
    /// 写入 task_items.origin_json 后，普通编辑/状态/撤销均不得改写它；
    /// 后续补充或修订只新增 item_changes（个人变更/补充记录）。
    /// </summary>
    public sealed class ItemOrigin
    {
        public const string TypeImport = "Import";
        public const string TypeManual = "Manual";

        public static readonly string[] FieldOrder =
        {
            "检查编号", "检查项目", "分类", "岗位", "检查标准", "是否必做", "排序", "默认备注"
        };

        /// <summary>Import（Excel/归档导入）或 Manual（个人新增）。</summary>
        public string OriginType { get; set; }
        public string Source { get; set; }
        public string BatchId { get; set; }
        public int BatchSeq { get; set; }
        public string BatchMode { get; set; }
        public string SourceFileName { get; set; }
        public string SourceFileSha256 { get; set; }
        public string ImportTimeUtc { get; set; }
        public int ImportTimeOffsetMin { get; set; }
        public string ImportedBy { get; set; }
        public string ArchiveId { get; set; }
        public Dictionary<string, string> Values { get; set; }

        public static Dictionary<string, string> SnapshotOf(TaskItem it)
        {
            if (it == null) throw new ArgumentNullException(nameof(it));
            return Snapshot(it.CheckCode, it.ItemName, it.Category, it.Post, it.CheckStandard, it.IsRequired, it.SortOrder, it.DefaultRemark);
        }

        public static Dictionary<string, string> Snapshot(string checkCode, string itemName, string category, string post,
            string checkStandard, bool isRequired, int sortOrder, string defaultRemark)
        {
            return new Dictionary<string, string>
            {
                { "检查编号", checkCode ?? string.Empty },
                { "检查项目", itemName ?? string.Empty },
                { "分类", category ?? string.Empty },
                { "岗位", post ?? string.Empty },
                { "检查标准", checkStandard ?? string.Empty },
                { "是否必做", isRequired ? "是" : "否" },
                { "排序", sortOrder.ToString() },
                { "默认备注", defaultRemark ?? string.Empty }
            };
        }

        /// <summary>导入基线：来源文件/批次/导入时间/导入人 + 原始字段值。</summary>
        public static ItemOrigin FromImport(ImportBatch batch, int batchSeq, User user, TimeCredit credit,
            TaskItem item, string archiveId)
        {
            if (batch == null) throw new ArgumentNullException(nameof(batch));
            return new ItemOrigin
            {
                OriginType = TypeImport,
                Source = ItemSources.Excel,
                BatchId = batch.BatchId ?? string.Empty,
                BatchSeq = batchSeq,
                BatchMode = batch.Mode ?? string.Empty,
                SourceFileName = batch.SourceFileName ?? string.Empty,
                SourceFileSha256 = batch.SourceFileSha256 ?? string.Empty,
                ImportTimeUtc = credit.UtcText,
                ImportTimeOffsetMin = credit.OffsetMinutes,
                ImportedBy = user != null ? user.UserId : (batch.OperatorUserId ?? string.Empty),
                ArchiveId = archiveId ?? string.Empty,
                Values = SnapshotOf(item)
            };
        }

        /// <summary>个人新增基线：创建者 + 创建时间 + 初始字段值。</summary>
        public static ItemOrigin FromManual(User user, TimeCredit credit, TaskItem item)
        {
            if (user == null) throw new ArgumentNullException(nameof(user));
            return new ItemOrigin
            {
                OriginType = TypeManual,
                Source = ItemSources.Manual,
                ImportTimeUtc = credit.UtcText,
                ImportTimeOffsetMin = credit.OffsetMinutes,
                ImportedBy = user.UserId,
                Values = SnapshotOf(item)
            };
        }

        public string ToJson()
        {
            return JsonHelper.Serialize(this);
        }

        public static ItemOrigin Parse(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try
            {
                var o = JsonHelper.Deserialize<ItemOrigin>(json);
                if (o == null) return null;
                if (o.Values == null) o.Values = new Dictionary<string, string>();
                if (string.IsNullOrEmpty(o.OriginType))
                    o.OriginType = o.Source == ItemSources.Manual ? TypeManual : TypeImport;
                return o;
            }
            catch
            {
                return null;
            }
        }

        public bool IsManual
        {
            get { return string.Equals(OriginType, TypeManual, StringComparison.OrdinalIgnoreCase); }
        }
    }

    /// <summary>
    /// §7.5 来源基线与个人变更的统一文本表达（界面、PDF、XLSX 共用同一口径）。
    /// </summary>
    public static class ItemContentFormatter
    {
        public const string EmptyOriginText = "（无基线记录）";

        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        public static string UserDisplay(Dictionary<string, User> users, string userId)
        {
            User u;
            if (userId == null || users == null || !users.TryGetValue(userId, out u)) return string.Empty;
            return u.Name + "（" + u.EmployeeNo + "）";
        }

        /// <summary>把 8 个内容字段按固定顺序拼成“键=值；…”，只列非空字段（是否必做始终列出）。</summary>
        public static string DescribeValues(Dictionary<string, string> values)
        {
            if (values == null) return string.Empty;
            var parts = new List<string>();
            foreach (var k in ItemOrigin.FieldOrder)
            {
                string v;
                if (!values.TryGetValue(k, out v)) continue;
                v = Clean(v);
                if (v.Length == 0 && k != "是否必做") continue;
                parts.Add(k + "=" + v);
            }
            return string.Join("；", parts);
        }

        /// <summary>来源基线文本：导入批次/文件/时间/导入人 + 原文；个人新增则显示创建者与初始值。</summary>
        public static string FormatOrigin(ItemOrigin origin, Dictionary<string, User> users)
        {
            if (origin == null) return EmptyOriginText;
            string who = UserDisplay(users, origin.ImportedBy);
            string when = TimeText.ToLocalDisplay(origin.ImportTimeUtc);
            if (origin.IsManual)
            {
                return "个人新增基线 · 创建者 " + (who.Length > 0 ? who : "（未知账号）") + " · " + when
                       + " · 初始值：" + DescribeValues(origin.Values);
            }
            string batch = string.IsNullOrEmpty(origin.BatchId) ? "—" : origin.BatchId.Substring(0, Math.Min(8, origin.BatchId.Length));
            var parts = new List<string>();
            parts.Add("来源基线（导入原文）");
            parts.Add("批次 " + batch + (origin.BatchSeq > 0 ? "（第 " + origin.BatchSeq + " 批" + (string.IsNullOrEmpty(origin.BatchMode) ? "" : " · " + ImportModes.Display(origin.BatchMode)) + "）" : ""));
            if (!string.IsNullOrEmpty(origin.ArchiveId)) parts.Add("归档 " + origin.ArchiveId);
            parts.Add("文件 " + (string.IsNullOrEmpty(origin.SourceFileName) ? "—" : origin.SourceFileName));
            parts.Add("导入时间 " + (when.Length > 0 ? when : "—"));
            parts.Add("导入人 " + (who.Length > 0 ? who : "—"));
            return string.Join(" · ", parts) + " · 原文：" + DescribeValues(origin.Values);
        }

        private static Dictionary<string, string> ParseMap(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new Dictionary<string, string>();
            try
            {
                var raw = JsonHelper.DeserializeDict(json);
                var map = new Dictionary<string, string>();
                foreach (var kv in raw) map[kv.Key] = kv.Value == null ? string.Empty : Convert.ToString(kv.Value);
                return map;
            }
            catch
            {
                return new Dictionary<string, string>();
            }
        }

        /// <summary>把 before_json / after_json 完整快照转成“键=值；…”文本。</summary>
        public static string DescribeSnapshotJson(string json)
        {
            return DescribeValues(ParseMap(json));
        }

        /// <summary>单条个人变更/补充记录：时间 · 操作人 · 类型 · 字段旧值→新值 · 补充 · 原因。</summary>
        public static string FormatChange(ItemChangeRecord ch, Dictionary<string, User> users)
        {
            if (ch == null) return string.Empty;
            string who = UserDisplay(users, ch.OperatorUserId);
            var parts = new List<string>();
            parts.Add(TimeText.ToLocalDisplay(ch.ChangedAtUtc));
            if (who.Length > 0) parts.Add(who);
            parts.Add(ItemChangeTypes.Display(ch.ChangeType));
            var before = ParseMap(ch.BeforeJson);
            var after = ParseMap(ch.AfterJson);
            var fields = (ch.ChangedFields ?? string.Empty).Split(new[] { '、' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var k in fields)
            {
                string o, n;
                before.TryGetValue(k, out o);
                after.TryGetValue(k, out n);
                parts.Add(k + "：" + Clean(o) + " → " + Clean(n));
            }
            if (!string.IsNullOrWhiteSpace(ch.Supplement)) parts.Add("补充：" + Clean(ch.Supplement));
            if (!string.IsNullOrWhiteSpace(ch.Reason)) parts.Add("原因：" + Clean(ch.Reason));
            if (ch.IsTimeAnomaly) parts.Add("时间异常");
            return string.Join(" · ", parts);
        }

        public static string FormatChanges(IList<ItemChangeRecord> changes, Dictionary<string, User> users)
        {
            if (changes == null || changes.Count == 0) return "无个人变更/补充记录";
            var lines = new List<string>();
            for (int i = 0; i < changes.Count; i++)
            {
                lines.Add((i + 1) + ". " + FormatChange(changes[i], users));
            }
            return string.Join("\n", lines);
        }
    }
}
