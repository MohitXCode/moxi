using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moxi.App.ViewModels;
using Moxi.App.Views;
using Moxi.Core.Configuration;
using Moxi.Core.Media;
using Moxi.Core.Notch;
using Moxi.Core.Platform;
using Moxi.Core.Widgets;
using Moxi.Platform.Windows;
using Moxi.Platform.Windows.Media;
using Moxi.Widgets.Clock;
using Moxi.Widgets.Media;

namespace Moxi.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
#if DEBUG
        var isPreview = args.Contains("--preview-media", StringComparer.OrdinalIgnoreCase);
        var previewScenario = GetArgValue(args, "--preview-scenario");
        var previewExpand = args.Contains("--preview-expand", StringComparer.OrdinalIgnoreCase);
        var previewPin = args.Contains("--preview-pin", StringComparer.OrdinalIgnoreCase);
#else
        const bool isPreview = false;
#endif

        using var singleInstance = isPreview ? null : new SingleInstanceGuard();
        if (singleInstance is not null && !singleInstance.IsPrimaryInstance)
        {
            return;
        }

        using var host = Host.CreateDefaultBuilder(args)
            .ConfigureServices(services => ConfigureServices(services, isPreview,
#if DEBUG
                previewScenario
#else
                null
#endif
            ))
            .Build();

        host.Start();

        try
        {
            var app = host.Services.GetRequiredService<App>();
            app.InitializeComponent();
            var mainWindow = host.Services.GetRequiredService<MainWindow>();
            app.MainWindow = mainWindow;
            mainWindow.Show();

#if DEBUG
            if (isPreview)
            {
                var vm = host.Services.GetRequiredService<NotchViewModel>();
                if (previewPin)
                {
                    vm.StateMachine.TogglePin();
                }
                else if (previewExpand)
                {
                    vm.StateMachine.RequestExpand();
                }
            }
#endif

            app.Run();
        }
        finally
        {
            host.StopAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        }
    }

    private static void ConfigureServices(IServiceCollection services, bool isPreview, string? previewScenario)
    {
        services.AddSingleton<IAppPaths, WindowsAppPaths>();
        services.AddSingleton<IPlatformWindowService, WindowsPlatformWindowService>();
        services.AddSingleton<ISettingsStore>(provider =>
        {
            var paths = provider.GetRequiredService<IAppPaths>();
            return new JsonSettingsStore(paths.SettingsFilePath);
        });

#if DEBUG
        if (isPreview)
        {
            services.AddSingleton<IMediaSessionService>(_ => new Preview.PreviewMediaSessionService(previewScenario));
        }
        else
        {
            services.AddSingleton<IMediaSessionService, WindowsMediaSessionService>();
        }
#else
        services.AddSingleton<IMediaSessionService, WindowsMediaSessionService>();
#endif

        services.AddSingleton<NotchStateMachine>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<GlobalHotkeyService>();
        services.AddSingleton<DisplayPowerMonitor>();

        services.AddSingleton<IMoxiWidget, MediaWidgetDescriptor>();
        services.AddSingleton<IMoxiWidget, ClockWidgetDescriptor>();
        services.AddSingleton<WidgetRegistry>();

        services.AddSingleton<MediaViewModel>();
        services.AddSingleton<NotchViewModel>();
        services.AddSingleton<MainWindow>();
        services.AddSingleton<App>();
    }

#if DEBUG
    private static string? GetArgValue(string[] args, string key)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }
#endif
}
