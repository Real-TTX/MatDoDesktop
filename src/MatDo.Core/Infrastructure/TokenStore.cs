using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace MatDo.Core.Infrastructure;

/// <summary>
/// Keeps secrets (the device token of the cloud, the passwords of SMB shares) where only this user can read them: Windows DPAPI (the protected value lives in
/// settings.json), macOS Keychain (generic password "info.schmoldt.matdo.desktop.cloud"). No secret ever goes into a log
/// or onto a command line, which every process of the computer may read (<see cref="MacKeychain"/>).
/// </summary>
internal static class TokenStore
{
    private const string KeychainService = "info.schmoldt.matdo.desktop.cloud";
    private static readonly byte[] Entropy = "MatDo.Cloud.DeviceToken"u8.ToArray();

    /// <summary>ThixDo's names (MatDo until 0.1.8): a secret it stored is read with them when MatDo's do not open it (LegacyInstallation).</summary>
    private const string OldKeychainService = "info.schmoldt.thixdo.cloud";
    private static readonly byte[] OldEntropy = "ThixDo.Cloud.DeviceToken"u8.ToArray();

    private static readonly Dictionary<string, string> TestTokens = [];
    private static bool _useTestStore;

    /// <summary>Stores the token; returns the value to keep in the settings (Windows) or an empty string (Keychain).</summary>
    public static string Save(string account, string token)
    {
        if (_useTestStore)
        {
            TestTokens[account] = token;
            return "test";
        }

        if (OperatingSystem.IsWindows())
        {
            return Convert.ToBase64String(Protect(token));
        }

        if (OperatingSystem.IsMacOS())
        {
            MacKeychain.OfThisUser.Save(KeychainService, account, token);
            return "";
        }

        if (OperatingSystem.IsLinux())
        {
            Business.LinuxApp.SaveSecret(KeychainService, account, token);
            return "";
        }

        return Convert.ToBase64String(Encoding.UTF8.GetBytes(token));
    }

    public static string? Read(string account, string protectedValue)
    {
        if (_useTestStore)
        {
            return TestTokens.GetValueOrDefault(account);
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                return protectedValue.Length == 0 ? null : Unprotect(Convert.FromBase64String(protectedValue));
            }

            if (OperatingSystem.IsMacOS())
            {
                return MacKeychain.OfThisUser.Read(KeychainService, OldKeychainService, account);
            }

            if (OperatingSystem.IsLinux())
            {
                return Business.LinuxApp.ReadSecret(KeychainService, account);
            }

            return protectedValue.Length == 0 ? null : Encoding.UTF8.GetString(Convert.FromBase64String(protectedValue));
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or InvalidOperationException or IOException)
        {
            Log.Warning($"The device token could not be read: {exception.GetType().Name}");
            return null;
        }
    }

    /// <summary>Linux: the secret is there, but its keyring is closed (a computer that signs in without a password). Never asks.</summary>
    public static bool IsLocked(string account) => OperatingSystem.IsLinux() && !_useTestStore && Business.LinuxApp.IsSecretLocked(KeychainService, account);

    /// <summary>Linux: a closed keyring asks for its password beside the thread of the window, which does not wait in <see cref="Read"/> after that.</summary>
    public static Task UnlockAsync(string account) => OperatingSystem.IsLinux() && !_useTestStore ? Business.LinuxApp.UnlockAsync(KeychainService, account) : Task.CompletedTask;

    public static void Delete(string account)
    {
        if (_useTestStore)
        {
            TestTokens.Remove(account);
            return;
        }

        if (OperatingSystem.IsLinux())
        {
            Business.LinuxApp.DeleteSecret(KeychainService, account);
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            try
            {
                MacKeychain.OfThisUser.Delete(KeychainService, account);
            }
            catch (InvalidOperationException exception)
            {
                Log.Warning($"A secret could not be removed: {exception.Message}");
            }
        }
    }

    internal static void UseMemoryForTests(bool enabled)
    {
        _useTestStore = enabled;
        TestTokens.Clear();
    }

    [SupportedOSPlatform("windows")]
    private static byte[] Protect(string token) =>
        ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.CurrentUser);

    /// <summary>MatDo's entropy, else ThixDo's (a value of ThixDo taken over with its data folder stays readable as it is).</summary>
    [SupportedOSPlatform("windows")]
    private static string Unprotect(byte[] data)
    {
        try
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser));
        }
        catch (CryptographicException)
        {
            return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, OldEntropy, DataProtectionScope.CurrentUser));
        }
    }

    /// <summary>Tests: a value protected the way ThixDo did.</summary>
    [SupportedOSPlatform("windows")]
    internal static string ProtectAsThixDoForTests(string secret) =>
        Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), OldEntropy, DataProtectionScope.CurrentUser));

    /// <summary>Tests: reads a protected value as on Windows, also when the store is in memory.</summary>
    [SupportedOSPlatform("windows")]
    internal static string UnprotectForTests(string protectedValue) => Unprotect(Convert.FromBase64String(protectedValue));

}
