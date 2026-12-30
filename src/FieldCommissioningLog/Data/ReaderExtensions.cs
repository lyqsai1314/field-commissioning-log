using System;
using System.Data.SQLite;

namespace FieldCommissioningLog.Data
{
    public static class ReaderExtensions
    {
        public static string S(this SQLiteDataReader r, string col)
        {
            var v = r[col];
            return v == DBNull.Value ? string.Empty : Convert.ToString(v);
        }

        public static int I(this SQLiteDataReader r, string col)
        {
            var v = r[col];
            return v == DBNull.Value ? 0 : Convert.ToInt32(v);
        }

        public static int? NI(this SQLiteDataReader r, string col)
        {
            var v = r[col];
            return v == DBNull.Value ? (int?)null : Convert.ToInt32(v);
        }

        public static long L(this SQLiteDataReader r, string col)
        {
            var v = r[col];
            return v == DBNull.Value ? 0L : Convert.ToInt64(v);
        }

        public static bool B(this SQLiteDataReader r, string col)
        {
            var v = r[col];
            return v != DBNull.Value && Convert.ToInt32(v) != 0;
        }
    }
}
