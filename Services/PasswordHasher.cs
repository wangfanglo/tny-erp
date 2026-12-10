using System;
using System.Security.Cryptography;

namespace TNYERP.Services
{
    /// <summary>员工登录密码：PBKDF2-SHA256 + 随机盐，只保存盐和哈希，不落明文。</summary>
    public static class PasswordHasher
    {
        private const int SaltBytes = 16;
        private const int HashBytes = 32;
        private const int Iterations = 100_000;

        public static (string Hash, string Salt) Create(string password)
        {
            if (password == null) throw new ArgumentNullException(nameof(password));
            byte[] salt = new byte[SaltBytes];
            RandomNumberGenerator.Fill(salt);
            byte[] hash = Derive(password, salt);
            return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
        }

        public static bool Verify(string password, string hash, string salt)
        {
            if (string.IsNullOrEmpty(password) || string.IsNullOrEmpty(hash) || string.IsNullOrEmpty(salt))
                return false;

            try
            {
                byte[] expected = Convert.FromBase64String(hash);
                byte[] saltBytes = Convert.FromBase64String(salt);
                byte[] actual = Derive(password, saltBytes);
                return CryptographicOperations.FixedTimeEquals(expected, actual);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        private static byte[] Derive(string password, byte[] salt)
        {
            using var pbkdf2 = new Rfc2898DeriveBytes(password, salt, Iterations, HashAlgorithmName.SHA256);
            return pbkdf2.GetBytes(HashBytes);
        }
    }
}
