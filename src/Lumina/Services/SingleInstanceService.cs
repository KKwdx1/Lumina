using System.IO;
using System.IO.Pipes;
using System.Text;

namespace Lumina.Services;

public sealed class SingleInstanceService : IDisposable
{
    private const string PipeName = "Lumina_MediaPlayer_SingleInstance_v1";
    private const string MutexName = "Global\\Lumina_MediaPlayer_Primary_v1";

    private Mutex? _mutex;
    private CancellationTokenSource? _cts;

    public bool IsPrimaryInstance { get; private set; }
    public event Action<string>? FileReceived;

    public bool TryAcquirePrimary()
    {
        _mutex = new Mutex(true, MutexName, out bool createdNew);
        IsPrimaryInstance = createdNew;
        if (createdNew)
        {
            StartServer();
        }
        return createdNew;
    }

    public static bool TryForwardToPrimary(string? pathToOpen)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(800);
            using var writer = new StreamWriter(client, Encoding.UTF8) { AutoFlush = true };
            writer.WriteLine(pathToOpen ?? "");
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void StartServer()
    {
        _cts = new CancellationTokenSource();
        var token = _cts.Token;

        Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(token);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var line = await reader.ReadLineAsync(token);
                    if (line is not null)
                    {
                        FileReceived?.Invoke(line);
                    }
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    await Task.Delay(150, token).ConfigureAwait(false);
                }
            }
        }, token);
    }

    public void Dispose()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        if (IsPrimaryInstance)
        {
            try { _mutex?.ReleaseMutex(); } catch { }
        }
        _mutex?.Dispose();
    }
}
