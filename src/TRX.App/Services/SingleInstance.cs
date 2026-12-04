using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace TRX.App.Services;

/// <summary>
/// Um TRX por usuário (e por pasta de dados). Abrir um .torrent, um link magnet ou o próprio
/// app com o TRX já rodando (talvez escondido na bandeja) manda o pedido para ele e sai.
/// A conversa é por um named pipe local, que só o mesmo usuário consegue abrir.
/// </summary>
public sealed class SingleInstance : IDisposable
{
    /// <summary>Pedido vazio: só mostrar a janela.</summary>
    public const string ShowCommand = "--mostrar";

    /// <summary>"TRX --sair": fecha o TRX que está rodando, gravando tudo (como Sair na bandeja).</summary>
    public const string ExitCommand = "--sair";

    private readonly CancellationTokenSource _stop = new();

    private static string PipeName
    {
        get
        {
            // A pasta de dados entra no nome: um TRX de teste (TRX_DATA_DIR) não conversa com o de verdade.
            var key = Environment.UserName + "|" + Path.GetFullPath(App.DataDirectory).ToLowerInvariant();
            return "trx-torrent-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];
        }
    }

    /// <summary>Se já há um TRX rodando, entrega os argumentos a ele e devolve true.</summary>
    public static bool TrySendToRunning(IReadOnlyList<string> args)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out, PipeOptions.CurrentUserOnly);
            client.Connect(TimeSpan.FromMilliseconds(400));
            using var writer = new StreamWriter(client, new UTF8Encoding(false));
            if (args.Count == 0)
                writer.WriteLine(ShowCommand);
            foreach (var arg in args)
                writer.WriteLine(Path.Exists(arg) ? Path.GetFullPath(arg) : arg);
            writer.Flush();
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Atende quem abrir o TRX de novo. <paramref name="received"/> roda fora da thread da interface.</summary>
    public void Listen(Action<IReadOnlyList<string>> received)
    {
        _ = Task.Run(async () =>
        {
            while (!_stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(PipeName, PipeDirection.In, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(_stop.Token);
                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var lines = new List<string>();
                    while (lines.Count < 64 && await reader.ReadLineAsync(_stop.Token) is { } line)
                        if (line.Length is > 0 and < 8192)
                            lines.Add(line);
                    received(lines);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    // Cliente saiu no meio: espera o próximo.
                }
            }
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
