using Avalonia.Headless.XUnit;
using MatDesktop;
using MatDo.Core.Infrastructure;

namespace MatDo.UiTests;

/// <summary>
/// The take-over of ThixDo (LegacyInstallation with MatDesktop's MatLegacyInstall): ThixDo's names, its data folder moved with thixdo.db as matdo.db, a test run never
/// taking anything over, and a secret ThixDo protected read by MatDo. Every place is a folder of the test; nothing real is touched.
/// </summary>
public sealed class LegacyInstallationTests : IDisposable
{
    private readonly TestData _data = new();

    public void Dispose() => _data.Dispose();

    [AvaloniaFact]
    public void The_old_names_are_thixdos()
    {
        Assert.Equal("ThixDo", LegacyInstallation.Names.OldProduct);
        Assert.Equal("MatDo", LegacyInstallation.Names.NewProduct);
        Assert.Equal("info.schmoldt.thixdo", LegacyInstallation.Names.OldBundleId);
        Assert.Equal("matdo.db", LegacyInstallation.Names.FileRenames["thixdo.db"]);
        Assert.Equal("matdo.db", Path.GetFileName(AppPaths.DatabaseFile));
    }

    [AvaloniaFact]
    public void ThixDos_data_folder_becomes_matdos()
    {
        var places = MatLegacyPlaces.ForTests(LegacyInstallation.Names, Path.Combine(_data.Folder, "legacy"));
        Directory.CreateDirectory(Path.Combine(places.DataDirectory, "libraries", "0f"));
        File.WriteAllText(Path.Combine(places.DataDirectory, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(places.DataDirectory, "thixdo.db"), "db");
        File.WriteAllText(Path.Combine(places.DataDirectory, "thixdo.db-shm"), "shm");
        var target = Path.Combine(_data.Folder, "new-data");

        var legacy = new MatLegacyInstall(LegacyInstallation.Names, target, places);
        Assert.Equal(MatLegacyAdoption.Adopted, legacy.AdoptData(Path.GetFileName(AppPaths.SettingsFile), Path.GetFileName(AppPaths.DatabaseFile)));
        Assert.Equal("db", File.ReadAllText(Path.Combine(target, "matdo.db")));
        Assert.True(File.Exists(Path.Combine(target, "matdo.db-shm")));
        Assert.True(Directory.Exists(Path.Combine(target, "libraries", "0f")));
    }

    [AvaloniaFact]
    public void A_run_with_its_own_data_folder_takes_nothing_over()
    {
        Assert.True(AppPaths.HasOverride);
        Assert.False(LegacyInstallation.AppliesTo(Path.Combine(_data.Folder, "MatDo.exe")));
        Assert.True(LegacyInstallation.TakeOver(Path.Combine(_data.Folder, "MatDo.exe")));
    }

    [AvaloniaFact]
    public void A_secret_thixdo_protected_is_read()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var old = TokenStore.ProtectAsThixDoForTests("geheim");
        Assert.Equal("geheim", TokenStore.UnprotectForTests(old));
    }
}
