using System.Reflection;
using System.Text;

namespace HuiYi.CommandLine;

/// A command that ends with an exit code and a one-line reason on stderr.
internal sealed class ExitException(int code, string message) : Exception(message)
{
    public int Code { get; } = code;
}

internal static class Program
{
    private static readonly HashSet<string> ReadCommands = new(StringComparer.Ordinal)
    {
        "list", "show", "transcript", "notes", "search", "todos", "groups", "templates", "export", "audio",
    };

    private static readonly HashSet<string> AppCommands = new(StringComparer.Ordinal)
    {
        "status", "start", "stop", "follow", "notes.generate", "ask", "translate", "import", "transcribe", "rename", "move",
        "archive", "restore", "delete", "todo.done", "todo.undone", "group.create", "group.rename", "group.delete",
    };

    public static async Task<int> Main(string[] args)
    {
        try { Console.OutputEncoding = new UTF8Encoding(false); }
        catch (IOException) { }
        // The tool only reads the data folder and talks to the app: it must not write the app's debug log.
        Log.Disabled = true;
        var p = CliArgs.Parse(args);
        if (p.Error != null) return Fail(CliExitCodes.Usage, p.Error + " (try `huiyi help`)");
        if (p.Command == "version" || (p.Command == "" && p.Has("version"))) return Version();
        if (p.Command is "help" or "")
        {
            var topic = p.Positional.Count > 0 ? p.Positional[0] : "";
            Console.Out.WriteLine(Help.For(topic));
            return p.Command == "" && !p.Has("help") ? CliExitCodes.Usage : 0;
        }
        var known = ReadCommands.Contains(p.Command) || AppCommands.Contains(p.Command);
        if (!known) return Fail(CliExitCodes.Usage, $"unknown command '{p.Command}' (try `huiyi help`)");
        if (p.Has("help"))
        {
            Console.Out.WriteLine(Help.For(p.Command));
            return 0;
        }
        var roaming = CliPaths.Roaming(p.Value("data"));
        Paths.Roaming = roaming;
        var cli = new CliRun(p, roaming, p.Value("data") is { } d ? Path.GetFullPath(d) : null);
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        try
        {
            return ReadCommands.Contains(p.Command) ? cli.RunRead() : await cli.RunApp(cts.Token);
        }
        catch (ExitException e)
        {
            return Fail(e.Code, e.Message);
        }
        catch (OperationCanceledException)
        {
            return p.Command == "follow" ? 0 : CliExitCodes.Failed;
        }
        catch (IOException e) when (ReadCommands.Contains(p.Command) && e.Message.Contains("pipe", StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }
    }

    private static int Version()
    {
        var v = typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0";
        Console.Out.WriteLine("huiyi " + v.Split('+')[0]);
        return 0;
    }

    private static int Fail(int code, string message)
    {
        Console.Error.WriteLine("huiyi: " + message);
        return code;
    }
}

/// Exit codes of the tool, the same numbers as the channel's.
internal static class CliExitCodes
{
    public const int Failed = 1;
    public const int Usage = 2;
    public const int Unreachable = 3;
    public const int NotFound = 4;
}
