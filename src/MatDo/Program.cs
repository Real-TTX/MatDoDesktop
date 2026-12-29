using Avalonia;
using Avalonia.Controls;
using MatDesktop;

namespace MatDo;

internal static class Program
{
    /// <summary>
    /// One program for everything (App decides): the application and - on Windows - its setup.
    /// The application ends only through "Beenden" (tray / menu bar), not when its window closes.
    /// </summary>
    [STAThread]
    public static int Main(string[] args)
    {
        // A restart (the language of the settings): wait until the old process has ended, so this one is the first instance.
        args = MatDesktop.MatRestart.WaitForPrevious(args);

        // First of all: no error ends MatDo without a report (and on Windows a message box).
        var isSnapshot = args.Contains(Snapshot.Argument);
        MatDo.Core.Infrastructure.ProblemReports.Install(showMessageBox: !args.Contains(SelfTest.Argument) && !isSnapshot);

        // The self test and the snapshots work in a fresh folder of their own (before anything reads the data folder).
        if (args.Contains(SelfTest.Argument) || isSnapshot)
        {
            Environment.SetEnvironmentVariable(MatDo.Core.Infrastructure.AppPaths.DataDirectoryVariable,
                Path.Combine(Path.GetTempPath(), isSnapshot ? "matdo-snapshot" : "matdo-self-test", Guid.NewGuid().ToString("N")));
        }

        // The snapshots draw the windows headless: no screen, no tray, no shortcut, no single-instance check.
        if (isSnapshot)
        {
            return Snapshot.Run(args);
        }

        // A Mac opens no window while its display sleeps (Avalonia cannot start): the start waits until somebody wakes it.
        MatDesktop.MatDisplay.WaitUntilOn(args);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Also used by the XAML previewer.</summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .UseMatFonts()
            // A window app with a menu bar icon: in the Dock while it runs (a click on it shows the window again).
            // macOS: DisableDefaultApplicationMenuItems leaves out Avalonia's English items of the menu of the program, MatAppMenu gives it its own in German
            // (ausblenden, beenden …); not UseMatAppMenu(): Avalonia keeps only the last options of a type
            .With(new MacOSPlatformOptions { ShowInDock = true, DisableDefaultApplicationMenuItems = true })
            .With(new Win32PlatformOptions { OverlayPopups = true })
            .LogToTrace();
}
