using System;
using System.Collections.Generic;
using System.Data.SQLite;

namespace FieldCommissioningLog.Data
{
    /// <summary>
    /// SQLite 连接工厂。约定：
    /// 1) 每次 Open() 都执行 PRAGMA foreign_keys = ON;
    /// 2) 写操作通过 Write() 包裹在单个事务中（成功提交，异常回滚）；
    /// 3) 全部 SQL 使用参数化查询。
    /// </summary>
    public sealed class Db
    {
        public string DbPath { get; private set; }
        public string ConnectionString { get; private set; }

        public Db(string dbPath)
        {
            if (string.IsNullOrWhiteSpace(dbPath)) throw new ArgumentException("数据库路径为空", nameof(dbPath));
            DbPath = dbPath;
            ConnectionString = "Data Source=" + dbPath + ";Version=3;";
        }

        public SQLiteConnection Open()
        {
            var conn = new SQLiteConnection(ConnectionString);
            conn.Open();
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA foreign_keys = ON;";
                cmd.ExecuteNonQuery();
            }
            using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "PRAGMA busy_timeout = 5000;";
                cmd.ExecuteNonQuery();
            }
            return conn;
        }

        public T Read<T>(Func<SQLiteConnection, T> action)
        {
            using (var conn = Open()) return action(conn);
        }

        public void Read(Action<SQLiteConnection> action)
        {
            using (var conn = Open()) action(conn);
        }

        /// <summary>单事务写操作。任何异常都会完整回滚并继续抛出。</summary>
        public T Write<T>(Func<SQLiteConnection, SQLiteTransaction, T> action)
        {
            using (var conn = Open())
            using (var tx = conn.BeginTransaction())
            {
                try
                {
                    var result = action(conn, tx);
                    tx.Commit();
                    return result;
                }
                catch
                {
                    try { tx.Rollback(); } catch { /* 保留原始异常 */ }
                    throw;
                }
            }
        }

        public void Write(Action<SQLiteConnection, SQLiteTransaction> action)
        {
            Write<object>((c, t) => { action(c, t); return null; });
        }
    }

    /// <summary>参数化 SQL 小工具。</summary>
    public static class Sql
    {
        public static SQLiteCommand Command(SQLiteConnection conn, SQLiteTransaction tx, string sql, params (string Name, object Value)[] ps)
        {
            var cmd = conn.CreateCommand();
            cmd.CommandText = sql;
            if (tx != null) cmd.Transaction = tx;
            if (ps != null)
            {
                foreach (var p in ps) cmd.Parameters.AddWithValue(p.Name, p.Value ?? DBNull.Value);
            }
            return cmd;
        }

        public static int Exec(SQLiteConnection conn, SQLiteTransaction tx, string sql, params (string Name, object Value)[] ps)
        {
            using (var cmd = Command(conn, tx, sql, ps)) return cmd.ExecuteNonQuery();
        }

        public static object Scalar(SQLiteConnection conn, SQLiteTransaction tx, string sql, params (string Name, object Value)[] ps)
        {
            using (var cmd = Command(conn, tx, sql, ps))
            {
                var v = cmd.ExecuteScalar();
                return v == DBNull.Value ? null : v;
            }
        }

        public static string Str(SQLiteConnection conn, SQLiteTransaction tx, string sql, params (string Name, object Value)[] ps)
        {
            var v = Scalar(conn, tx, sql, ps);
            return v == null ? string.Empty : Convert.ToString(v);
        }

        public static long Long(SQLiteConnection conn, SQLiteTransaction tx, string sql, params (string Name, object Value)[] ps)
        {
            var v = Scalar(conn, tx, sql, ps);
            return v == null ? 0L : Convert.ToInt64(v);
        }

        public static int Int(SQLiteConnection conn, SQLiteTransaction tx, string sql, params (string Name, object Value)[] ps)
        {
            var v = Scalar(conn, tx, sql, ps);
            return v == null ? 0 : Convert.ToInt32(v);
        }

        public static List<T> Query<T>(SQLiteConnection conn, SQLiteTransaction tx, string sql, Func<SQLiteDataReader, T> map, params (string Name, object Value)[] ps)
        {
            var list = new List<T>();
            using (var cmd = Command(conn, tx, sql, ps))
            using (var reader = cmd.ExecuteReader())
            {
                while (reader.Read()) list.Add(map(reader));
            }
            return list;
        }
    }

    /// <summary>schema_meta 键值存储。</summary>
    public static class MetaStore
    {
        public static string Get(SQLiteConnection conn, SQLiteTransaction tx, string key)
        {
            var v = Sql.Scalar(conn, tx, "SELECT value FROM schema_meta WHERE key = @k;", ("@k", key));
            return v == null ? null : Convert.ToString(v);
        }

        public static void Set(SQLiteConnection conn, SQLiteTransaction tx, string key, string value)
        {
            Sql.Exec(conn, tx,
                "INSERT INTO schema_meta(key, value) VALUES(@k, @v) " +
                "ON CONFLICT(key) DO UPDATE SET value = excluded.value;",
                ("@k", key), ("@v", value));
        }
    }
}
