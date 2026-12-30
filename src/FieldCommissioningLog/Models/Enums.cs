using System;

namespace FieldCommissioningLog.Models
{
    /// <summary>检查项四态（数据库存英文代码，界面显示中文）。</summary>
    public static class ItemStatus
    {
        public const string Completed = "Completed";
        public const string NotCompleted = "NotCompleted";
        public const string Abnormal = "Abnormal";
        public const string NotApplicable = "NotApplicable";

        public static readonly string[] All = { Completed, NotCompleted, Abnormal, NotApplicable };

        public static string Display(string status)
        {
            switch (status)
            {
                case Completed: return "完成";
                case NotCompleted: return "未完成";
                case Abnormal: return "异常";
                case NotApplicable: return "不适用";
                default: return "未记录";
            }
        }

        public static bool IsValid(string status)
        {
            return Array.IndexOf(All, status) >= 0;
        }
    }

    public static class ImportModes
    {
        public const string NewTask = "NewTask";
        public const string AppendImport = "AppendImport";
        public const string ReplaceList = "ReplaceList";

        public static string Display(string mode)
        {
            switch (mode)
            {
                case NewTask: return "新建任务";
                case AppendImport: return "新增导入";
                case ReplaceList: return "替换清单";
                default: return mode ?? string.Empty;
            }
        }
    }

    public static class ItemEventTypes
    {
        public const string ImportAdd = "ImportAdd";
        public const string ManualAdd = "ManualAdd";
        public const string StatusChange = "StatusChange";
        public const string Edit = "Edit";
        public const string Void = "Void";

        public static string Display(string type)
        {
            switch (type)
            {
                case ImportAdd: return "导入新增";
                case ManualAdd: return "手动新增";
                case StatusChange: return "状态记录";
                case Edit: return "条目修改";
                case Void: return "撤销条目";
                default: return type ?? string.Empty;
            }
        }
    }

    public static class ItemSources
    {
        public const string Excel = "Excel";
        public const string Manual = "Manual";

        public static string Display(string source)
        {
            switch (source)
            {
                case Manual: return "现场手动新增";
                case Excel: return "Excel 导入";
                default: return source ?? string.Empty;
            }
        }
    }

    /// <summary>§7.5 个人变更/补充记录类型。</summary>
    public static class ItemChangeTypes
    {
        public const string Revision = "Revision";
        public const string Supplement = "Supplement";

        public static string Display(string type)
        {
            switch (type)
            {
                case Revision: return "个人修订";
                case Supplement: return "个人补充";
                default: return type ?? string.Empty;
            }
        }
    }

    public static class ReviewResults
    {
        public const string Pass = "Pass";
        public const string Fail = "Fail";

        public static string Display(string result)
        {
            switch (result)
            {
                case Pass: return "通过";
                case Fail: return "不通过";
                default: return result ?? string.Empty;
            }
        }
    }

    /// <summary>草稿上下文标识。</summary>
    public static class DraftContexts
    {
        public const string ItemStatus = "item_status";
        public const string ManualItem = "manual_item";
        public const string SoftwareUpdate = "software_update";
        public const string Issue = "issue";
    }

    public static class IssueActions
    {
        public const string Found = "Found";
        public const string Process = "Process";
        public const string Attachment = "Attachment";
        public const string Retest = "Retest";
        public const string Close = "Close";

        public static string Display(string action)
        {
            switch (action)
            {
                case Found: return "发现";
                case Process: return "处理";
                case Attachment: return "附件";
                case Retest: return "复测";
                case Close: return "关闭";
                default: return action ?? string.Empty;
            }
        }
    }

    /// <summary>时间凭据：一次写操作统一读取的 UTC 时间、本地偏移与时区异常标记。</summary>
    public struct TimeCredit
    {
        public DateTime UtcNow;
        public int OffsetMinutes;
        public bool IsAnomaly;

        public string UtcText
        {
            get { return TimeText.ToUtcText(UtcNow); }
        }
    }

    /// <summary>UTC 时间文本格式（固定长度、可按字典序排序）。</summary>
    public static class TimeText
    {
        public const string Format = "yyyy-MM-ddTHH:mm:ss.fffZ";

        public static string ToUtcText(DateTime utc)
        {
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToString(Format, System.Globalization.CultureInfo.InvariantCulture);
        }

        public static DateTime ParseUtc(string text)
        {
            if (string.IsNullOrEmpty(text)) return DateTime.MinValue;
            DateTime dt;
            if (DateTime.TryParseExact(text, Format, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out dt))
            {
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }
            if (DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out dt))
            {
                return DateTime.SpecifyKind(dt, DateTimeKind.Utc);
            }
            return DateTime.MinValue;
        }

        /// <summary>转为本地时间显示（界面统一显示现场本地时间）。</summary>
        public static string ToLocalDisplay(string utcText)
        {
            if (string.IsNullOrEmpty(utcText)) return string.Empty;
            var utc = ParseUtc(utcText);
            if (utc == DateTime.MinValue) return utcText;
            return utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string ToLocalDisplay(DateTime utc)
        {
            if (utc == DateTime.MinValue || utc == DateTime.MaxValue) return string.Empty;
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        }

        public static string ToLocalDateTimeText(DateTime utc)
        {
            return DateTime.SpecifyKind(utc, DateTimeKind.Utc).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
