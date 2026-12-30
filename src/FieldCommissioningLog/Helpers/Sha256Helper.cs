using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace FieldCommissioningLog.Helpers
{
    /// <summary>SHA-256 计算工具（文件 / 字节 / 文本）。</summary>
    public static class Sha256Helper
    {
        public static string ComputeFile(string path)
        {
            using (var sha = SHA256.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                return ToHex(sha.ComputeHash(fs));
            }
        }

        public static string ComputeBytes(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(bytes));
            }
        }

        public static string ComputeText(string text)
        {
            return ComputeBytes(Encoding.UTF8.GetBytes(text ?? string.Empty));
        }

        public static string ToHex(byte[] hash)
        {
            var sb = new StringBuilder(hash.Length * 2);
            foreach (var b in hash) sb.Append(b.ToString("x2"));
            return sb.ToString();
        }
    }
}
