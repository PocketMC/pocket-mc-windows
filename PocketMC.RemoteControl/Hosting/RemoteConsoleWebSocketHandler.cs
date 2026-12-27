using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Http;
using PocketMC.Application.Interfaces;
using PocketMC.Application.Interfaces.Instances;
using PocketMC.Application.Services.Shell;
using PocketMC.Infrastructure.Instances;

namespace PocketMC.RemoteControl.Hosting;

public sealed class RemoteConsoleWebSocketHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly IServerLifecycleService _lifecycleService;
    private readonly ApplicationState? _applicationState;

    public RemoteConsoleWebSocketHandler(IServerLifecycleService lifecycleService, ApplicationState? applicationState = null)
    {
        _lifecycleService = lifecycleService;
        _applicationState = applicationState;
    }

    public async Task HandleAsync(HttpContext context, Guid instanceId, Func<bool>? isAuthorized = null)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Expected a WebSocket request.");
            return;
        }

        var process = _lifecycleService.GetProcess(instanceId);
        if (process == null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsync("Instance is not running.");
            return;
        }

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        var authorizationTask = Task.Run(async () =>
        {
            try
            {
                while (!cts.IsCancellationRequested)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), cts.Token);
                    if (isAuthorized != null && !isAuthorized()) { cts.Cancel(); socket.Abort(); break; }
                }
            }
            catch (OperationCanceledException) { }
        });

        var channel = Channel.CreateBounded<(string type, string line)>(new BoundedChannelOptions(500)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

        // The real process keeps command provenance for both history and live console output.
        // Generic IServerProcess implementations cannot establish it; preserve their raw feed.
        void OnOutput(string line) => channel.Writer.TryWrite(("stdout", line));
        void OnError(string line) => channel.Writer.TryWrite(("stderr", line));
        void WriteConsoleLine(string type, ServerProcess.ConsoleOutputLine output)
        {
            if (output.IsPeriodicPoll && (_applicationState?.Settings.HidePeriodicListPolling ?? true)) return;
            channel.Writer.TryWrite((type, output.Text));
        }
        void OnConsoleOutput(ServerProcess.ConsoleOutputLine output) => WriteConsoleLine(output.IsError ? "stderr" : "stdout", output);
        var typedProcess = process as ServerProcess;
        if (typedProcess != null)
        {
            // Keep the remote history bound at the prior 5,000 raw-line tail; replay
            // and live subscription share one lock so no lines are missed or duplicated.
            typedProcess.SubscribeConsoleOutput(OnConsoleOutput, 5000, line => WriteConsoleLine("history", line));
        }
        else
        {
            foreach (string line in process.OutputBuffer.ToArray()) channel.Writer.TryWrite(("history", line));
            process.OnOutputLine += OnOutput;
            process.OnErrorLine += OnError;
        }

        var sendTask = Task.Run(async () =>
        {
            try
            {
                while (await channel.Reader.WaitToReadAsync(cts.Token))
                {
                    while (channel.Reader.TryRead(out var msg))
                    {
                        if (socket.State != WebSocketState.Open || (isAuthorized != null && !isAuthorized()))
                        { cts.Cancel(); socket.Abort(); return; }

                        byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
                            new
                            {
                                type = msg.type,
                                line = msg.line,
                                timestampUtc = DateTimeOffset.UtcNow
                            },
                            JsonOptions);

                        await socket.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, cts.Token);
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch { }
        });

        try
        {
            byte[] buffer = new byte[1024];
            while (socket.State == WebSocketState.Open && !cts.IsCancellationRequested)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, cts.Token);
                if (result.CloseStatus.HasValue)
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (WebSocketException) when (cts.IsCancellationRequested) { }
        finally
        {
            if (typedProcess != null) typedProcess.UnsubscribeConsoleOutput(OnConsoleOutput);
            else
            {
                process.OnOutputLine -= OnOutput;
                process.OnErrorLine -= OnError;
            }
            channel.Writer.TryComplete();
            cts.Cancel();
            await sendTask;
            await authorizationTask;

            if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var closeTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try { await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Closing", closeTimeout.Token); }
                catch (OperationCanceledException) { socket.Abort(); }
            }
        }
    }
}
