using System.IO.Pipes;

namespace HuiYi.Cli;

/// The app's end of the channel: accepts connections from the `huiyi` tool, many at once (a `follow` stays open while
/// other commands come and go), reads one request from each and answers it through CliCommands.
public sealed class CliServer : IAsyncDisposable
{
    /// How long to wait for the tool to hang up after the final message, so it reads every line before the pipe goes.
    private static readonly TimeSpan HangUpWait = TimeSpan.FromSeconds(2);

    private readonly CliCommands commands;
    private readonly string channel;
    private readonly CancellationTokenSource shutdown = new();
    private readonly object gate = new();
    private readonly HashSet<Stream> pipes = [];
    private readonly HashSet<Task> connections = [];
    private Task? acceptLoop;
    private bool disposed;

    /// `roamingFolder` names the channel (Paths.Roaming by default, the folder the app keeps its meetings in).
    public CliServer(ICliApp app, string? roamingFolder = null)
    {
        commands = new CliCommands(app);
        channel = CliProtocol.ChannelName(roamingFolder ?? Paths.Roaming);
    }

    /// Starts accepting connections. Calling it again does nothing.
    public void Start()
    {
        lock (gate)
        {
            if (disposed || acceptLoop != null) return;
            acceptLoop = Task.Run(() => AcceptLoop(shutdown.Token));
        }
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream pipe;
            try
            {
                pipe = new NamedPipeServerStream(channel, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            }
            catch (IOException e)
            {
                // Another copy of the app already owns the channel, or the system is short of handles: try again later.
                Log.Debug($"cli: channel unavailable {e.GetType().Name}");
                try { await Task.Delay(TimeSpan.FromSeconds(1), ct); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            if (!Track(pipe)) return;
            try
            {
                await pipe.WaitForConnectionAsync(ct);
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or IOException)
            {
                Untrack(pipe);
                await pipe.DisposeAsync();
                if (ct.IsCancellationRequested) return;
                continue;
            }
            var task = Task.Run(() => Serve(pipe, ct));
            lock (gate) connections.Add(task);
            _ = task.ContinueWith(t => { lock (gate) connections.Remove(t); }, TaskScheduler.Default);
        }
    }

    private bool Track(Stream pipe)
    {
        lock (gate)
        {
            if (!disposed) return pipes.Add(pipe);
        }
        pipe.Dispose();
        return false;
    }

    private void Untrack(Stream pipe)
    {
        lock (gate) pipes.Remove(pipe);
    }

    /// One connection: read the request, run it, send its messages one line at a time, hang up.
    private async Task Serve(NamedPipeServerStream pipe, CancellationToken appCt)
    {
        using var connection = CancellationTokenSource.CreateLinkedTokenSource(appCt);
        var reader = new StreamReader(pipe, CliProtocol.Utf8, false, 4096, leaveOpen: true);
        var writer = new StreamWriter(pipe, CliProtocol.Utf8, 4096, leaveOpen: true) { NewLine = "\n" };
        var sendGate = new SemaphoreSlim(1, 1);
        var ended = false;

        void Cancel()
        {
            try { connection.Cancel(); }
            catch (ObjectDisposedException) { }
        }

        // Messages come from the command and from event handlers (follow): one line at a time, nothing after the end.
        async Task Send(CliMessage m)
        {
            await sendGate.WaitAsync();
            try
            {
                if (ended) return;
                await writer.WriteLineAsync(CliProtocol.Write(m));
                await writer.FlushAsync();
                if (m.IsFinal) ended = true;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                // The tool went away: stop the command.
                ended = true;
                Cancel();
            }
            finally
            {
                sendGate.Release();
            }
        }

        try
        {
            var request = CliProtocol.ReadRequest(await reader.ReadLineAsync(connection.Token));
            // The tool writes nothing after its request; reading on notices when it hangs up (Ctrl+C on `follow`).
            var hangUp = WatchHangUp(reader, Cancel, connection.Token);
            if (request == null)
            {
                await Send(CliMessage.Fail(CliExit.Usage, "bad request"));
            }
            else
            {
                try
                {
                    await commands.Run(request, Send, connection.Token);
                }
                catch (OperationCanceledException) when (connection.IsCancellationRequested)
                {
                    // The tool hung up or the app is closing: there is no one to tell.
                }
                catch (Exception e)
                {
                    Log.Debug($"cli: {request.Command} failed {e.GetType().Name}");
                    await Send(CliMessage.Fail(CliExit.Failed, "internal error: " + e.GetType().Name));
                }
            }
            if (!ended && !appCt.IsCancellationRequested) await Send(CliMessage.Fail(CliExit.Failed, "no result"));
            await Task.WhenAny(hangUp, Task.Delay(HangUpWait, appCt)).ContinueWith(_ => { }, TaskScheduler.Default);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The tool or the app went away mid-request.
        }
        finally
        {
            Untrack(pipe);
            await pipe.DisposeAsync();
            reader.Dispose();
            sendGate.Dispose();
        }
    }

    private static Task WatchHangUp(StreamReader reader, Action hungUp, CancellationToken ct) => Task.Run(async () =>
    {
        try
        {
            while (await reader.ReadLineAsync(ct) != null) { }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException) { }
        hungUp();
    });

    /// Stops accepting and closes every open connection without a final message: the tool reports "app closed".
    public async ValueTask DisposeAsync()
    {
        Task? loop;
        Stream[] open;
        Task[] running;
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            loop = acceptLoop;
            open = pipes.ToArray();
            pipes.Clear();
        }
        shutdown.Cancel();
        foreach (var p in open)
        {
            try { await p.DisposeAsync(); }
            catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        }
        if (loop != null) await loop;
        lock (gate) running = connections.ToArray();
        await Task.WhenAll(running).ContinueWith(_ => { }, TaskScheduler.Default);
        shutdown.Dispose();
    }
}
