using System;
using System.Collections.Generic;
using FieldCommissioningLog.Helpers;

namespace FieldCommissioningLog.Models
{
    /// <summary>§7.6 软件更新履历修改/补充历史的统一文本表达（界面与 PDF 共用）。</summary>
    public static class SoftwareUpdateHistoryFormatter
    {
        private static string Clean(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\r\n", " ").Replace("\r", " ").Replace("\n", " ").Trim();
        }

        private static Dictionary<string, string> ParseMap(string json)
        {
            var map = new Dictionary<string, string>();
            if (string.IsNullOrWhiteSpace(json)) return map;
            try
            {
                foreach (var kv in JsonHelper.DeserializeDict(json))
                    map[kv.Key] = kv.Value == null ? string.Empty : Convert.ToString(kv.Value);
            }
            catch
            {
            }
            return map;
        }

        public static string Format(SoftwareUpdateHistory h, Dictionary<string, User> users)
        {
            if (h == null) return string.Empty;
            string who = ItemContentFormatter.UserDisplay(users, h.OperatorUserId);
            var parts = new List<string>();
            parts.Add(TimeText.ToLocalDisplay(h.ChangedAtUtc));
            if (who.Length > 0) parts.Add(who);
            parts.Add(ItemChangeTypes.Display(h.ChangeType));
            var before = ParseMap(h.BeforeJson);
            var after = ParseMap(h.AfterJson);
            foreach (var k in (h.ChangedFields ?? string.Empty).Split(new[] { '、' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string o, n;
                before.TryGetValue(k, out o);
                after.TryGetValue(k, out n);
                parts.Add(k + "：" + Clean(o) + " → " + Clean(n));
            }
            if (!string.IsNullOrWhiteSpace(h.Supplement)) parts.Add("补充：" + Clean(h.Supplement));
            if (!string.IsNullOrWhiteSpace(h.Reason)) parts.Add("原因：" + Clean(h.Reason));
            if (h.IsTimeAnomaly) parts.Add("时间异常");
            return string.Join(" · ", parts);
        }

        public static string FormatAll(IList<SoftwareUpdateHistory> list, Dictionary<string, User> users)
        {
            if (list == null || list.Count == 0) return "无修改/补充记录";
            var lines = new List<string>();
            for (int i = 0; i < list.Count; i++) lines.Add((i + 1) + ". " + Format(list[i], users));
            return string.Join("\n", lines);
        }
    }
}
