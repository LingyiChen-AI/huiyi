using System.Text.Json;
using HuiYi.Cli;

namespace HuiYi.CommandLine;

/// The commands that go through the running app.
internal sealed partial class CliRun
{
    private static readonly string[] TranscribeFormats = ["txt", "srt", "vtt", "json"];

    private bool progressShown;

    /// Runs one of the commands that need the app. A write command never touches the data folder itself.
    public async Task<int> RunApp(CancellationToken ct)
    {
        var (wire, args) = Build();
        var printed = new HashSet<string>();
        var pending = new Dictionary<string, JsonElement>();
        CliMessage? final = null;
        void OnMessage(CliMessage m)
        {
            switch (m.Kind)
            {
                case "progress": ShowProgress(m); break;
                case "log": EndProgress(); Console.Error.WriteLine("huiyi: " + m.Text); break;
                case "line": OnLine(m, printed, pending); break;
                default: final = m; break;
            }
        }
        var client = new CliClient(roaming, AppLauncher.For(dataGiven));
        var code = await client.RunAsync(new CliRequest(wire, args), OnMessage, ct);
        EndProgress();
        if (final == null) return code;
        if (final.Kind == "error") return ReportError(final, code);
        if (p.Command == "follow")
        {
            foreach (var l in pending.Values) PrintLine(l);
            return code;
        }
        Print(final.Data ?? default);
        return code;
    }

    private int ReportError(CliMessage m, int code)
    {
        var text = m.Text ?? "failed";
        if (code == CliExitCodes.Unreachable && text == "HuiYi is not running")
            text += " and no app was found to start (set HUIYI_APP to its path)";
        Console.Error.WriteLine("huiyi: " + text);
        if (m.Data is { ValueKind: JsonValueKind.Object } d && d.TryGetProperty("candidates", out var list))
            foreach (var c in list.EnumerateArray())
                Console.Error.WriteLine($"  {Str(c, "id")}\t{Str(c, "title")}");
        return code;
    }

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? "" : "";

    private (string Wire, Dictionary<string, JsonElement> Args) Build()
    {
        var a = new Dictionary<string, object?>();
        var pos = p.Positional;
        string Need(int i, string what) => i < pos.Count ? pos[i] : throw Usage($"missing {what} (try `huiyi {p.Command} --help`)");
        string wire = p.Command;
        switch (p.Command)
        {
            case "status": case "stop": break;
            case "start":
                if (p.Value("resume") is { } resume) a["id"] = resume;
                break;
            case "follow":
                if (p.Has("from-start")) a["fromStart"] = true;
                break;
            case "notes.generate":
                wire = "notes.generate";
                a["id"] = Need(0, "meeting id");
                if (p.Value("template") is { } t) a["template"] = t;
                if (p.Has("no-wait")) a["noWait"] = true;
                TranscriptFormat(["md", "txt", "json"], "md");
                break;
            case "ask":
                if (p.Value("group") is { } g)
                {
                    a["group"] = g;
                    a["question"] = Need(0, "question");
                }
                else
                {
                    a["id"] = Need(0, "meeting id");
                    a["question"] = Need(1, "question");
                }
                break;
            case "translate":
                a["text"] = Need(0, "text");
                a["to"] = p.Value("to") is { } to ? to : null;
                if (p.Value("from") is { } from) a["from"] = from;
                break;
            case "import":
                a["file"] = MediaSource(Need(0, "file or link"));
                if (p.Has("keep-audio")) a["keepAudio"] = true;
                if (p.Value("group") is { } ig) a["group"] = ig;
                if (p.Value("title") is { } title) a["title"] = title;
                if (p.Has("notes")) a["notes"] = true;
                break;
            case "transcribe":
                a["file"] = Path.GetFullPath(Need(0, "file"));
                TranscriptFormat(TranscribeFormats, "txt");
                break;
            case "rename":
                a["id"] = Need(0, "meeting id");
                a["title"] = string.Join(" ", pos.Skip(1)) is { Length: > 0 } joined ? joined : throw Usage("missing title");
                break;
            case "move":
                a["ids"] = Ids();
                a["group"] = p.Value("group") is { } mg ? (mg.Equals("none", StringComparison.OrdinalIgnoreCase) ? "" : mg)
                    : throw Usage("move needs --group G (or --group none)");
                break;
            case "archive": case "restore":
                a["ids"] = Ids();
                break;
            case "delete":
                if (!p.Has("yes")) throw Usage("delete removes meetings and their recordings; add --yes to confirm");
                a["ids"] = Ids();
                a["yes"] = true;
                break;
            case "todo.done": case "todo.undone":
                wire = "todo";
                a["id"] = Need(0, "meeting id");
                if (!int.TryParse(Need(1, "to-do index"), out var index) || index < 1) throw Usage("INDEX must be a whole number from 1");
                a["index"] = index;
                a["done"] = p.Command == "todo.done";
                break;
            case "group.create":
                a["name"] = Need(0, "group name");
                break;
            case "group.rename":
                a["group"] = Need(0, "group");
                a["name"] = Need(1, "new name");
                break;
            case "group.delete":
                a["group"] = Need(0, "group");
                break;
        }
        var args = a.Where(kv => kv.Value != null).ToDictionary(kv => kv.Key, kv => JsonSerializer.SerializeToElement(kv.Value));
        return (wire, args);
    }

    private static ExitException Usage(string message) => new(CliExitCodes.Usage, message);

    private List<string> Ids()
    {
        if (p.Positional.Count == 0) throw Usage("missing meeting ids");
        return p.Positional.ToList();
    }

    /// A link stays as it is; a file path becomes absolute here, because the app's working folder is not ours.
    private static string MediaSource(string file)
    {
        if (Uri.TryCreate(file, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps))
            return file;
        return Path.GetFullPath(file);
    }

    private void ShowProgress(CliMessage m)
    {
        if (Console.IsErrorRedirected || m.Data is not { ValueKind: JsonValueKind.Number } n) return;
        Console.Error.Write($"\r{(int)Math.Round(n.GetDouble() * 100)}%  ");
        progressShown = true;
    }

    private void EndProgress()
    {
        if (!progressShown) return;
        Console.Error.Write("\r      \r");
        progressShown = false;
    }

    private void OnLine(CliMessage m, HashSet<string> printed, Dictionary<string, JsonElement> pending)
    {
        if (m.Data is not { } line) return;
        if (AsJson)
        {
            Out(line.GetRawText());
            return;
        }
        var id = Str(line, "id");
        if (line.TryGetProperty("final", out var f) && f.ValueKind == JsonValueKind.True)
        {
            pending.Remove(id);
            if (printed.Add(id)) PrintLine(line);
        }
        else if (!printed.Contains(id))
        {
            pending[id] = line.Clone();
        }
    }

    private static void PrintLine(JsonElement l)
    {
        var t = l.TryGetProperty("t", out var tv) && tv.ValueKind == JsonValueKind.Number ? tv.GetDouble() : 0;
        Out($"[{TranscriptExport.Clock(t)}] {Str(l, "speaker")}: {Str(l, "src")}");
        if (Str(l, "dst") is { Length: > 0 } dst) Out("    " + dst);
    }

    /// Prints a command's result: the whole JSON with --json, else the short text for that command.
    private void Print(JsonElement data)
    {
        if (AsJson)
        {
            Out(data.ValueKind == JsonValueKind.Undefined ? "{}" : CliFormat.Json(data));
            return;
        }
        switch (p.Command)
        {
            case "status": PrintStatus(data); break;
            case "start": case "stop": Out(Str(data, "id")); break;
            case "follow": break;
            case "notes.generate": PrintGeneratedNotes(data); break;
            case "ask": Out(Str(data, "answer")); break;
            case "translate": Out(Str(data, "text")); break;
            case "import": Out(Str(data, "id")); break;
            case "transcribe": PrintTranscription(data); break;
            case "rename": Out($"renamed {Str(data, "id")}"); break;
            case "move": Out($"moved {Count(data, "ids")} meeting(s)"); break;
            case "archive": Out($"archived {Count(data, "ids")} meeting(s)"); break;
            case "restore": Out($"restored {Count(data, "ids")} meeting(s)"); break;
            case "delete": Out($"deleted {Count(data, "deleted")} meeting(s)"); break;
            case "todo.done": case "todo.undone":
                Out($"{Str(data, "id")}#{p.Positional[1]} {(p.Command == "todo.done" ? "done" : "open")}: {Str(data, "text")}");
                break;
            case "group.create": Out($"{Str(data, "id")}\t{Str(data, "name")}"); break;
            case "group.rename": Out($"renamed group {Str(data, "id")} to {Str(data, "name")}"); break;
            default: Out($"deleted group {Str(data, "name")}"); break;
        }
    }

    private static int Count(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array
            ? v.GetArrayLength() : 0;

    private static void PrintStatus(JsonElement d)
    {
        var listening = d.TryGetProperty("listening", out var l) && l.ValueKind == JsonValueKind.True;
        Out($"HuiYi {Str(d, "version")} is running");
        Out(listening ? "listening: yes" : "listening: no");
        if (Str(d, "liveId") is { Length: > 0 } id) Out($"meeting: {id}\t{Str(d, "liveTitle")}");
    }

    private void PrintGeneratedNotes(JsonElement d)
    {
        if (d.TryGetProperty("started", out var started) && started.ValueKind == JsonValueKind.True)
        {
            Out($"started {Str(d, "id")}");
            return;
        }
        var s = Meeting(Str(d, "id"));
        // The app has just written the notes; show the app's own copy rather than whatever is on disk by now.
        if (d.TryGetProperty("notes", out var n) && n.ValueKind == JsonValueKind.Object)
            s.Notes = n.Deserialize<MeetingNotes>(HuiYi.Json.Options);
        Console.Out.Write(CliFormat.Notes(s, TranscriptFormat(["md", "txt", "json"], "md")));
    }

    private void PrintTranscription(JsonElement d)
    {
        var s = d.Deserialize<Session>(HuiYi.Json.Options) ?? new Session();
        Console.Out.Write(CliFormat.Transcript(s, TranscriptFormat(TranscribeFormats, "txt")));
    }
}
