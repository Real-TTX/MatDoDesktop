using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using Microsoft.Win32;
using MatDo.Core.Infrastructure;
using MatDo.Core.Models;

namespace MatDo.Core.Business;

/// <summary>
/// The permission checks of the business layer. Every service calls them itself before it changes something, whatever
/// the UI shows or hides.
///
/// An administrator can restrict MatDo with machine policies (value 1 / true):
///   Windows: HKLM\SOFTWARE\Policies\MatDo (DWORD)
///   macOS:   a configuration profile for the domain info.schmoldt.matdo.desktop (/Library/Managed Preferences)
/// Policies:
///   LockConfiguration   settings and libraries are read-only (the libraries can still be used)
///   DisableCloud        no connection to the MatCloud (no cloud libraries, the definitions are not synced)
///   DisableUpdates      no update check, no update installation
///   DisableDelete       no task, project or label is deleted
///   DisableMatDo      no list on a MatDo server
///
/// Besides the policies every change of a library checks that the library may be changed at all (a read-only share, a library of a newer MatDo).
/// </summary>
public static class AccessPolicy
{
    public const string MacPolicyDomain = "info.schmoldt.matdo.desktop";

    private const string PolicyKeyPath = @"SOFTWARE\Policies\MatDo";

    private static readonly string MacPolicyFile = $"/Library/Managed Preferences/{MacPolicyDomain}.plist";

    private static Func<string, bool> _readPolicy = ReadMachinePolicy;

    private static (DateTime Written, Dictionary<string, bool> Values) _macPolicies = (DateTime.MinValue, []);

    public static bool IsConfigurationLocked => _readPolicy("LockConfiguration");

    public static bool IsCloudDisabled => _readPolicy("DisableCloud");

    public static bool AreUpdatesDisabled => _readPolicy("DisableUpdates");

    public static bool IsDeleteDisabled => _readPolicy("DisableDelete");

    public static bool IsMatDoDisabled => _readPolicy("DisableMatDo");

    public static void EnsureDeleteAllowed()
    {
        if (IsDeleteDisabled)
        {
            throw new BusinessException(T("Löschen wurde von einem Administrator deaktiviert (Richtlinie DisableDelete).", "Deleting was turned off by an administrator (policy DisableDelete)."));
        }
    }

    /// <summary>Whether a kind of library may be used on this computer (checked when saving and when opening).</summary>
    public static bool IsLibraryKindAllowed(LibraryKind kind) => kind != LibraryKind.MatDo || !IsMatDoDisabled;

    public static void EnsureLibraryKindAllowed(LibraryKind kind)
    {
        if (!IsLibraryKindAllowed(kind))
        {
            throw new BusinessException(T("Listen in MatDo wurden von einem Administrator deaktiviert (Richtlinie DisableMatDo).", "Lists in MatDo were turned off by an administrator (policy DisableMatDo)."), nameof(Library.Kind));
        }
    }

    /// <summary>The records of the library may be changed (not a read-only share).</summary>
    public static void EnsureLibraryWritable(bool canWrite, string libraryName)
    {
        if (!canWrite)
        {
            throw new BusinessException(F("Die Liste „{0}“ kann nur gelesen werden.", "The list “{0}” is read only.", libraryName));
        }
    }

    public static void EnsureConfigurationEditable()
    {
        if (IsConfigurationLocked)
        {
            throw new BusinessException(T("Die Einstellungen wurden von einem Administrator gesperrt (Richtlinie LockConfiguration).", "The settings were locked by an administrator (policy LockConfiguration)."));
        }
    }

    public static void EnsureCloudAllowed()
    {
        if (IsCloudDisabled)
        {
            throw new BusinessException(T("Die Cloud-Synchronisierung wurde von einem Administrator deaktiviert (Richtlinie DisableCloud).", "Cloud sync was turned off by an administrator (policy DisableCloud)."));
        }
    }

    public static void EnsureUpdatesAllowed()
    {
        if (AreUpdatesDisabled)
        {
            throw new BusinessException(T("Updates wurden von einem Administrator deaktiviert (Richtlinie DisableUpdates).", "Updates were turned off by an administrator (policy DisableUpdates)."));
        }
    }

    /// <summary>Tests replace the registry with their own answers.</summary>
    internal static void UsePolicyReaderForTests(Func<string, bool>? reader) => _readPolicy = reader ?? ReadMachinePolicy;

    private static bool ReadMachinePolicy(string name)
    {
        if (OperatingSystem.IsWindows())
        {
            return ReadWindowsPolicy(name);
        }

        return OperatingSystem.IsMacOS() && ReadMacPolicies().GetValueOrDefault(name);
    }

    [SupportedOSPlatform("windows")]
    private static bool ReadWindowsPolicy(string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        return key?.GetValue(name) is int value && value == 1;
    }

    /// <summary>The managed preferences are a (binary) plist; plutil turns it into JSON. Read again only after a change.</summary>
    private static Dictionary<string, bool> ReadMacPolicies()
    {
        var written = File.Exists(MacPolicyFile) ? File.GetLastWriteTimeUtc(MacPolicyFile) : DateTime.MinValue;
        if (written == _macPolicies.Written)
        {
            return _macPolicies.Values;
        }

        var values = new Dictionary<string, bool>();
        if (written != DateTime.MinValue)
        {
            try
            {
                var startInfo = new ProcessStartInfo("/usr/bin/plutil") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var argument in new[] { "-convert", "json", "-o", "-", MacPolicyFile })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using var process = Process.Start(startInfo)!;
                var json = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                using var document = JsonDocument.Parse(json);
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    values[property.Name] = property.Value.ValueKind == JsonValueKind.True ||
                                            (property.Value.ValueKind == JsonValueKind.Number && property.Value.GetInt32() == 1);
                }
            }
            catch (Exception exception) when (exception is IOException or JsonException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                Log.Warning($"Could not read the policies in {MacPolicyFile}: {exception.Message}");
            }
        }

        _macPolicies = (written, values);
        return values;
    }
}
