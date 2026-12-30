using System.Web.Script.Serialization;

namespace FieldCommissioningLog.Helpers
{
    /// <summary>轻量 JSON 序列化（System.Web.Extensions / JavaScriptSerializer）。</summary>
    public static class JsonHelper
    {
        private static JavaScriptSerializer Create()
        {
            return new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
        }

        public static string Serialize(object value)
        {
            return Create().Serialize(value);
        }

        public static T Deserialize<T>(string json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            return Create().Deserialize<T>(json);
        }

        public static System.Collections.Generic.Dictionary<string, object> DeserializeDict(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new System.Collections.Generic.Dictionary<string, object>();
            return Create().Deserialize<System.Collections.Generic.Dictionary<string, object>>(json) ?? new System.Collections.Generic.Dictionary<string, object>();
        }
    }
}
