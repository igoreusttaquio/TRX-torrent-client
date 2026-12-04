using Avalonia;
using System;
using System.Linq;

namespace TRX.App;

sealed class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        // Já tem um TRX aberto (talvez na bandeja): entrega o .torrent ou magnet a ele e sai.
        if (Services.SingleInstance.TrySendToRunning(args))
            return;
        if (args.Contains(Services.SingleInstance.ExitCommand))
            return; // nada rodando para fechar
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
