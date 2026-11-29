using System.IO.Pipes;

using Microsoft.Extensions.Logging;

namespace Belarus.Launcher.Core.Services;

/// <summary>
/// Передаёт аргументы командной строки от второго экземпляра лаунчера уже запущенному.
/// Steam при принятии приглашения может запустить лаунчер заново с параметром
/// <c>+connect_lobby &lt;id&gt;</c>; без этого моста второй экземпляр просто завершается.
/// </summary>
public static class SingleInstanceBridge
{
    private const string PipeName = "Belarus.Launcher.Desktop.Args";
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private static readonly object SyncRoot = new();
    private static bool _serverStarted;

    public static event Action<string[]>? ArgumentsReceived;

    public static void StartServer(ILogger? logger)
    {
        lock (SyncRoot)
        {
            if (_serverStarted)
            {
                return;
            }

            _serverStarted = true;
        }

        _ = Task.Run(() => ServerLoopAsync(logger));
    }

    public static bool TrySendArguments(string[] arguments, ILogger? logger)
    {
        if (arguments.Length == 0)
        {
            return false;
        }

        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect((int) ConnectTimeout.TotalMilliseconds);

            using var writer = new StreamWriter(client);
            writer.Write(string.Join('\n', arguments));
            writer.Flush();

            logger?.LogInformation("Passed command line arguments to the running launcher instance: {Args}",
                string.Join(" ", arguments));
            return true;
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Failed to pass command line arguments to the running launcher instance");
            return false;
        }
    }

    private static async Task ServerLoopAsync(ILogger? logger)
    {
        while (true)
        {
            try
            {
                await using var server = new NamedPipeServerStream(
                    PipeName,
                    PipeDirection.In,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync().ConfigureAwait(false);

                using var reader = new StreamReader(server);
                var payload = await reader.ReadToEndAsync().ConfigureAwait(false);

                var arguments = payload.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (arguments.Length == 0)
                {
                    continue;
                }

                logger?.LogInformation("Received command line arguments from another launcher instance: {Args}",
                    string.Join(" ", arguments));

                ArgumentsReceived?.Invoke(arguments);
            }
            catch (Exception ex)
            {
                logger?.LogWarning(ex, "Single-instance bridge failed; retrying");
                await Task.Delay(1000).ConfigureAwait(false);
            }
        }
    }
}
