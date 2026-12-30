using System;
using System.Security.Cryptography;

namespace FieldCommissioningLog.Services
{
    public sealed class PasswordHashResult
    {
        public string HashBase64 { get; set; }
        public string SaltBase64 { get; set; }
        public int Iterations { get; set; }
        public string Algorithm { get; set; }
    }

    /// <summary>
    /// PBKDF2-HMAC-SHA256 密码哈希（显式 HashAlgorithmName.SHA256，独立随机盐，参数入库可升级）。
    /// 绝不保存明文密码，绝不把密码写入日志。
    /// </summary>
    /// <summary>本地日常访问隔离用密码规则：恰好 6 位数字。不是强身份认证，密码仍以 PBKDF2 哈希保存。</summary>
    public static class PasswordPolicy
    {
        public const int PinLength = 6;
        public const string RuleText = "6 位数字";

        public static bool IsValidPin(string password)
        {
            if (password == null || password.Length != PinLength) return false;
            for (int i = 0; i < password.Length; i++)
            {
                if (password[i] < '0' || password[i] > '9') return false;
            }
            return true;
        }
    }

    public static class PasswordHasher
    {
        public const string AlgorithmName = "PBKDF2-HMAC-SHA256";
        public const int DefaultIterations = 100000;
        public const int SaltSize = 16;
        public const int HashSize = 32;

        public static PasswordHashResult Hash(string password, int iterations = DefaultIterations)
        {
            if (password == null) throw new ArgumentNullException(nameof(password));
            byte[] salt = new byte[SaltSize];
            using (var rng = new RNGCryptoServiceProvider()) rng.GetBytes(salt);
            byte[] derived = Derive(password, salt, iterations);
            return new PasswordHashResult
            {
                HashBase64 = Convert.ToBase64String(derived),
                SaltBase64 = Convert.ToBase64String(salt),
                Iterations = iterations,
                Algorithm = AlgorithmName
            };
        }

        public static byte[] Derive(string password, byte[] salt, int iterations)
        {
            using (var kdf = new Rfc2898DeriveBytes(password, salt, iterations, HashAlgorithmName.SHA256))
            {
                return kdf.GetBytes(HashSize);
            }
        }

        public static bool Verify(string password, string saltBase64, string hashBase64, int iterations)
        {
            if (password == null || string.IsNullOrEmpty(saltBase64) || string.IsNullOrEmpty(hashBase64)) return false;
            try
            {
                byte[] salt = Convert.FromBase64String(saltBase64);
                byte[] expected = Convert.FromBase64String(hashBase64);
                byte[] actual = Derive(password, salt, iterations);
                return FixedTimeEquals(actual, expected);
            }
            catch
            {
                return false;
            }
        }

        private static bool FixedTimeEquals(byte[] a, byte[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            int diff = 0;
            for (int i = 0; i < a.Length; i++) diff |= a[i] ^ b[i];
            return diff == 0;
        }
    }
}
