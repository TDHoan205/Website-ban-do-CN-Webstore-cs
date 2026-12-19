using System.Security.Cryptography;
using System.Text;

namespace Webstore.Models.Security
{
    /// <summary>
    /// Hash mật khẩu bằng PBKDF2-SHA256 (chuẩn khuyến nghị, có key stretching chống brute-force).
    /// Định dạng lưu DB: pbkdf2-sha256$&lt;iterations&gt;$&lt;salt-base64&gt;$&lt;hash-base64&gt;
    /// Vẫn xác thực được hash cũ dạng "salt:SHA256hex" và báo hiệu cần nâng cấp (rehash).
    /// </summary>
    public static class PasswordHasher
    {
        private const string Prefix = "pbkdf2-sha256";
        private const int DefaultIterations = 100_000;
        private const int SaltSize = 16;
        private const int KeySize = 32;

        public static string HashPassword(string password)
        {
            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var key = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password), salt, DefaultIterations, HashAlgorithmName.SHA256, KeySize);
            return $"{Prefix}${DefaultIterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(key)}";
        }

        /// <summary>Kiểm tra mật khẩu. <paramref name="needsRehash"/> = true nếu hash cũ cần được nâng cấp.</summary>
        public static bool Verify(string password, string storedHash, out bool needsRehash)
        {
            needsRehash = false;
            if (string.IsNullOrEmpty(storedHash)) return false;

            if (storedHash.StartsWith(Prefix + "$", StringComparison.Ordinal))
            {
                var parts = storedHash.Split('$');
                if (parts.Length != 4) return false;
                if (!int.TryParse(parts[1], out var iterations) || iterations <= 0) return false;
                var salt = Convert.FromBase64String(parts[2]);
                var expected = Convert.FromBase64String(parts[3]);

                var actual = Rfc2898DeriveBytes.Pbkdf2(
                    Encoding.UTF8.GetBytes(password), salt, iterations, HashAlgorithmName.SHA256, expected.Length);

                var ok = CryptographicOperations.FixedTimeEquals(actual, expected);
                if (ok && iterations < DefaultIterations) needsRehash = true;
                return ok;
            }

            // Legacy: "salt:SHA256hex" - vẫn cho đăng nhập nhưng phải rehash ngay
            if (storedHash.Contains(':'))
            {
                var parts = storedHash.Split(':');
                if (parts.Length == 2)
                {
                    var salt = parts[0];
                    using var sha = SHA256.Create();
                    var hash = sha.ComputeHash(Encoding.UTF8.GetBytes(password + ":" + salt));
                    var expected = Convert.FromHexString(parts[1]);
                    if (CryptographicOperations.FixedTimeEquals(hash, expected))
                    {
                        needsRehash = true;
                        return true;
                    }
                }
            }

            // Không chấp nhận mật khẩu lưu dạng plain text
            return false;
        }

        public static bool Verify(string password, string storedHash) => Verify(password, storedHash, out _);
    }
}
