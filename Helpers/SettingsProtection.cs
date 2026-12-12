using System.Security.Cryptography;
using System.Text;

namespace EveningSelfStudyClock.Helpers;

/// <summary>插件设置页里可单独加锁的大板块。值按位存进 <see cref="Models.PluginSettings.ProtectedSections"/>。</summary>
[Flags]
public enum SettingsSection
{
    None = 0,
    ShowSwitches = 1 << 0,
    RecordParams = 1 << 1,
    Appearance = 1 << 2,
    Notify = 1 << 3,
    Migration = 1 << 4,
}

/// <summary>
/// 插件自己的设置密码：PBKDF2-SHA256 + 16 字节随机盐，存 hash 与 salt 的 Base64。
/// 只用于本地挡一下误改，不是高强度安全边界。
/// </summary>
public static class SettingsPassword
{
    public const int MinLength = 4;
    private const int Iterations = 100_000;
    private const int SaltBytes = 16;
    private const int HashBytes = 32;

    public static bool IsSet(string? hash) => !string.IsNullOrWhiteSpace(hash);

    public static (string Hash, string Salt) Create(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltBytes);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            Encoding.UTF8.GetBytes(password), salt, Iterations, HashAlgorithmName.SHA256, HashBytes);
        return (Convert.ToBase64String(hash), Convert.ToBase64String(salt));
    }

    public static bool Verify(string? password, string? hash, string? salt)
    {
        if (string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(hash) || string.IsNullOrWhiteSpace(salt))
            return false;
        try
        {
            var saltBytes = Convert.FromBase64String(salt);
            var expected = Convert.FromBase64String(hash);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(password), saltBytes, Iterations, HashAlgorithmName.SHA256, HashBytes);
            return CryptographicOperations.FixedTimeEquals(expected, actual);
        }
        catch
        {
            return false;
        }
    }
}
