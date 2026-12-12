using System.Diagnostics;

namespace HuiYi.CommandLine;

/// Starts the app in the background when a write command finds it not running.
internal static class AppLauncher
{
    /// How to start the app, or null when there is nothing to start (the tool then fails at once with exit 3).
    /// HUIYI_APP overrides the default location: an .app bundle, a .dll of a dev build, or an executable.
    public static Func<Task>? For(string? dataFolder)
    {
        var target = Environment.GetEnvironmentVariable("HUIYI_APP");
        if (string.IsNullOrWhiteSpace(target)) target = Default();
        if (target == null) return null;
        var path = target;
        return () => Task.Run(() => Start(path, dataFolder));
    }

    /// Windows: ..\HuiYi.exe next to cli\huiyi.exe. Mac: the .app three levels above Contents/MacOS/huiyi-cli.
    private static string? Default()
    {
        var self = Environment.ProcessPath;
        if (self == null) return null;
        if (OperatingSystem.IsMacOS())
        {
            var bundle = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(self)));
            return bundle != null && bundle.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && Directory.Exists(bundle)
                ? bundle : null;
        }
        var exe = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(self) ?? "", "..", "HuiYi.exe"));
        return File.Exists(exe) ? exe : null;
    }

    private static void Start(string path, string? data)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) throw new FileNotFoundException($"HUIYI_APP not found: {path}");
        var extra = data == null ? new List<string>() : ["--data", data];
        if (path.EndsWith(".app", StringComparison.OrdinalIgnoreCase) && OperatingSystem.IsMacOS())
        {
            Run("open", ["-g", "-a", path, "--args", "--background", .. extra], waitForExit: true);
        }
        else if (path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            Run("dotnet", [path, "--background", .. extra], waitForExit: false);
        }
        else
        {
            Run(path, ["--background", .. extra], waitForExit: false);
        }
    }

    private static void Run(string file, List<string> args, bool waitForExit)
    {
        var info = new ProcessStartInfo(file) { UseShellExecute = false, CreateNoWindow = true };
        // The app must outlive this tool and not share its terminal.
        info.RedirectStandardInput = info.RedirectStandardOutput = info.RedirectStandardError = !waitForExit;
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info) ?? throw new InvalidOperationException($"could not run {file}");
        if (!waitForExit) return;
        p.WaitForExit(10_000);
        if (p.HasExited && p.ExitCode != 0) throw new InvalidOperationException($"{file} exited with {p.ExitCode}");
    }
}
