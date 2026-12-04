using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using TRX.Core.Updates;

namespace TRX.App.Services;

/// <summary>
/// Procura versões novas no GitHub, baixa o instalador conferido e, quando o usuário pedir,
/// fecha o app e roda o instalador ("fechar para atualizar").
/// </summary>
public sealed class UpdateService
{
    public const string WindowsInstaller = "TRX-Torrent-Setup-x64.exe";
    public const string LinuxPackage = "trx-torrent_amd64.deb";
    public const string LinuxInstallDir = "/opt/trx-torrent";

    private readonly UpdateClient _client;
    private readonly string _downloadDir;

    public UpdateService(HttpClient http, string dataDirectory)
    {
        Repository = typeof(UpdateService).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "TrxRepository")?.Value ?? "";
        _client = new UpdateClient(http, Repository, UpdateKey.PublicKeyPem)
        {
            // Para testar com um GitHub falso local. A assinatura continua valendo: sem a chave privada
            // do projeto, nada que venha daqui é instalado.
            ApiBase = Environment.GetEnvironmentVariable("TRX_UPDATE_API") is { Length: > 0 } api
                      && Uri.TryCreate(api, UriKind.Absolute, out var uri) ? uri : new Uri("https://api.github.com/"),
        };
        _downloadDir = Path.Combine(dataDirectory, "updates");
    }

    public string Repository { get; }

    public static Version CurrentVersion { get; } = ReadVersion();

    public Uri ReleasesPage => new($"https://github.com/{Repository}/releases");

    /// <summary>O nome do instalador desta plataforma, ou null se aqui só dá para atualizar à mão.</summary>
    public static string? AssetName
    {
        get
        {
            if (RuntimeInformation.OSArchitecture != Architecture.X64)
                return null;
            if (OperatingSystem.IsWindows())
                return WindowsInstaller;
            // Só o pacote .deb sabe se instalar sozinho; quem usa o .tar.gz atualiza à mão.
            if (OperatingSystem.IsLinux() && AppContext.BaseDirectory.TrimEnd('/').Equals(LinuxInstallDir, StringComparison.Ordinal)
                && File.Exists("/usr/bin/dpkg"))
                return LinuxPackage;
            return null;
        }
    }

    /// <summary>Chamado quando o instalador está pronto e o usuário pediu para fechar e atualizar.</summary>
    public event Action<string>? CloseForUpdateRequested;

    public Task<ReleaseInfo?> CheckAsync(CancellationToken cancellationToken = default)
        => string.IsNullOrEmpty(Repository) ? Task.FromResult<ReleaseInfo?>(null) : _client.CheckAsync(CurrentVersion, cancellationToken);

    public Task<string> DownloadAsync(ReleaseInfo release, IProgress<double> progress, CancellationToken cancellationToken)
        => _client.DownloadVerifiedAsync(release, AssetName ?? throw new UpdateException("Esta instalação não se atualiza sozinha."),
            _downloadDir, progress, cancellationToken);

    public void RequestCloseForUpdate(string installer) => CloseForUpdateRequested?.Invoke(installer);

    /// <summary>
    /// Roda o instalador depois que o app gravou tudo. No Windows, o Inno Setup instala em silêncio
    /// e abre o TRX de novo; no Linux, um script espera o app sair, instala o .deb (pede a senha) e reabre.
    /// </summary>
    public static void LaunchInstaller(string installer)
    {
        if (OperatingSystem.IsWindows())
        {
            Process.Start(new ProcessStartInfo(installer)
            {
                // /RELAUNCH=1 é lido pelo [Run] do instalador para reabrir o app no fim; /NORESTARTAPPLICATIONS
                // evita que o Restart Manager abra uma segunda cópia.
                Arguments = "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /NORESTARTAPPLICATIONS /RELAUNCH=1",
                UseShellExecute = true, // pede elevação (UAC) se o instalador precisar
            });
            return;
        }

        var script = Path.Combine(Path.GetDirectoryName(installer)!, "install-update.sh");
        File.WriteAllText(script, $$"""
            #!/bin/sh
            # Espera o TRX fechar, instala a versão nova e abre de novo.
            while kill -0 {{Environment.ProcessId}} 2>/dev/null; do sleep 0.5; done
            pkexec /usr/bin/dpkg -i '{{installer.Replace("'", "'\\''")}}'
            setsid {{LinuxInstallDir}}/TRX >/dev/null 2>&1 &
            """.Replace("\r\n", "\n"));
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        Process.Start(new ProcessStartInfo("/bin/sh", [script]) { UseShellExecute = false });
    }

    /// <summary>Apaga instaladores velhos (de atualizações já feitas).</summary>
    public void CleanOldDownloads()
    {
        try
        {
            if (Directory.Exists(_downloadDir))
                Directory.Delete(_downloadDir, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Pode estar em uso pelo instalador que acabou de rodar; fica para a próxima.
        }
    }

    private static Version ReadVersion()
    {
        var text = typeof(UpdateService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        return (text is null ? null : ReleaseInfo.ParseVersion(text))
               ?? typeof(UpdateService).Assembly.GetName().Version ?? new Version(0, 1, 0);
    }
}
