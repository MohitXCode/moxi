using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Moxi.App.Services;
using Moxi.App.ViewModels;
#if DEBUG
using Moxi.App.ViewModels.Settings;
#endif
using Moxi.App.Views;
using Moxi.Core.Behavior;
using Moxi.Core.Clipboard;
using Moxi.Core.Configuration;
using Moxi.Core.Media;
using Moxi.Core.Notch;
using Moxi.Core.Notes;
using Moxi.Core.Platform;
using Moxi.Core.Shelf;
using Moxi.Core.Shortcuts;
using Moxi.Core.Timer;
using Moxi.Core.Widgets;
using Moxi.Platform.Windows;
using Moxi.Platform.Windows.Clipboard;
using Moxi.Platform.Windows.Display;
using Moxi.Platform.Windows.Media;
using Moxi.Platform.Windows.Monitoring;
using Moxi.Platform.Windows.Notes;
using Moxi.Platform.Windows.Privacy;
using Moxi.Platform.Windows.Shelf;
using Moxi.Platform.Windows.Shortcuts;
using Moxi.Platform.Windows.Startup;
using Moxi.Platform.Windows.Timer;
using Moxi.Widgets.Calendar;
using Moxi.Widgets.Clipboard;
using Moxi.Widgets.Clock;
using Moxi.Widgets.Media;
using Moxi.Widgets.Monitoring;
using Moxi.Widgets.Notes;
using Moxi.Widgets.Shelf;
using Moxi.Widgets.Timer;

namespace Moxi.App;

public static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
#if DEBUG
        var isPreview = args.Contains("--preview-media", StringComparer.OrdinalIgnoreCase);
        var previewScenario = GetArgValue(args, "--preview-scenario");
        var previewTab = GetArgValue(args, "--preview-tab");
        var previewClipboardScenario = GetArgValue(args, "--preview-clipboard-scenario");
        var previewShelfScenario = GetArgValue(args, "--preview-shelf-scenario");
        var previewNotesScenario = GetArgValue(args, "--preview-notes-scenario");
        var previewTimerScenario = GetArgValue(args, "--preview-timer-scenario");
        var previewCalendarScenario = GetArgValue(args, "--preview-calendar-scenario");
        var previewMonitorScenario = GetArgValue(args, "--preview-monitor-scenario");
        var previewSettings = args.Contains("--preview-settings", StringComparer.OrdinalIgnoreCase);
        var previewSettingsSection = GetArgValue(args, "--preview-settings-section");
        var previewSettingsSearch = GetArgValue(args, "--preview-settings-search");
        var previewDiagFile = GetArgValue(args, "--preview-diag-file");
        var previewExpand = args.Contains("--preview-expand", StringComparer.OrdinalIgnoreCase);
        var previewPin = args.Contains("--preview-pin", StringComparer.OrdinalIgnoreCase);
#else
        const bool isPreview = false;
#endif

        var appPaths = isPreview ? null : new WindowsAppPaths();
        using var singleInstance = isPreview ? null : new SingleInstanceGuard(appPaths);
        if (singleInstance is not null && !singleInstance.IsPrimaryInstance)
        {
            return;
        }

        using var host = Host.CreateDefaultBuilder(args)
            .ConfigureServices(services => ConfigureServices(services, isPreview, appPaths,
#if DEBUG
                args,
                previewScenario,
                previewMonitorScenario
#else
                null,
                null,
                null
#endif
            ))
            .Build();

        host.Start();

        try
        {
            var app = host.Services.GetRequiredService<App>();
            app.InitializeComponent();
            var settingsSvcEarly = host.Services.GetRequiredService<MoxiSettingsService>();
            var initialSettings = settingsSvcEarly.EnsureLoadedAsync().GetAwaiter().GetResult();
            var mainWindow = host.Services.GetRequiredService<MainWindow>();
            app.MainWindow = mainWindow;
            if (!isPreview && initialSettings.Behavior.StartHiddenInTray)
            {
                // Create the native window handle and schedule async initialization on the WPF dispatcher
                // so app.Run() pumps immediately without blocking or deadlocking on async I/O.
                _ = new System.Windows.Interop.WindowInteropHelper(mainWindow).EnsureHandle();
                _ = mainWindow.Dispatcher.InvokeAsync(
                    async () =>
                    {
                        try
                        {
                            await mainWindow.EnsureInitializedAsync();
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException)
                        {
                            System.Diagnostics.Trace.TraceError($"Hidden startup initialization failed: {ex.GetType().Name}");
                            if (!mainWindow.IsVisible)
                            {
                                mainWindow.Show();
                            }
                        }
                    },
                    System.Windows.Threading.DispatcherPriority.Normal);
            }
            else
            {
                mainWindow.Show();
            }

#if DEBUG
            if (isPreview)
            {
                var vm = host.Services.GetRequiredService<NotchViewModel>();
                if (!string.IsNullOrEmpty(previewClipboardScenario)
                    && host.Services.GetRequiredService<IClipboardService>() is Preview.PreviewClipboardService previewClip)
                {
                    previewClip.SeedScenario(vm.Clipboard, previewClipboardScenario);
                }

                if (!string.IsNullOrEmpty(previewShelfScenario))
                {
                    Preview.PreviewShellFileService.SeedScenario(vm.Shelf, previewShelfScenario);
                }

                if (!string.IsNullOrEmpty(previewNotesScenario))
                {
                    var previewNoteStore = host.Services.GetRequiredService<INoteStore>() as Preview.PreviewNoteStore;
                    Preview.PreviewNoteStore.SeedScenarioAsync(vm.Notes, previewNotesScenario, previewNoteStore).GetAwaiter().GetResult();
                }

                if (!string.IsNullOrEmpty(previewTimerScenario))
                {
                    var engine = host.Services.GetRequiredService<FocusTimerEngine>();
                    Preview.PreviewFocusTimerStore.SeedScenario(engine, vm.Timer, previewTimerScenario);
                }

                if (!string.IsNullOrEmpty(previewCalendarScenario))
                {
                    ApplyPreviewCalendarScenario(vm.Calendar, previewCalendarScenario);
                    // Re-apply after OnWindowLoaded finishes LoadSettingsAsync so default settings.json does not overwrite preview options.
                    mainWindow.Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        () => ApplyPreviewCalendarScenario(vm.Calendar, previewCalendarScenario));
                }

                if (!string.IsNullOrEmpty(previewMonitorScenario))
                {
                    vm.Monitor.ApplySnapshot(Preview.PreviewSystemMetricsProvider.CreateScenario(previewMonitorScenario));
                }

                if (string.Equals(previewTab, "clipboard", StringComparison.OrdinalIgnoreCase))
                {
                    vm.ActiveTab = NotchTab.Clipboard;
                }
                else if (string.Equals(previewTab, "shelf", StringComparison.OrdinalIgnoreCase))
                {
                    vm.ActiveTab = NotchTab.Shelf;
                }
                else if (string.Equals(previewTab, "notes", StringComparison.OrdinalIgnoreCase))
                {
                    vm.ActiveTab = NotchTab.Notes;
                }
                else if (string.Equals(previewTab, "timer", StringComparison.OrdinalIgnoreCase))
                {
                    vm.ActiveTab = NotchTab.Timer;
                }
                else if (string.Equals(previewTab, "calendar", StringComparison.OrdinalIgnoreCase))
                {
                    vm.ActiveTab = NotchTab.Calendar;
                }
                else if (string.Equals(previewTab, "monitor", StringComparison.OrdinalIgnoreCase))
                {
                    vm.ActiveTab = NotchTab.Monitor;
                }
                else if (string.Equals(previewTab, "media", StringComparison.OrdinalIgnoreCase))
                {
                    vm.ActiveTab = NotchTab.Media;
                }
                else if (string.Equals(previewTab, "home", StringComparison.OrdinalIgnoreCase))
                {
                    vm.ActiveTab = NotchTab.Home;
                }

                if (previewPin)
                {
                    vm.StateMachine.TogglePin();
                }
                else if (previewExpand)
                {
                    vm.StateMachine.RequestExpand();
                }

                if (previewSettings)
                {
                    var settingsSvc = host.Services.GetRequiredService<SettingsWindowService>();
                    var section = previewSettingsSection?.Trim().ToLowerInvariant() switch
                    {
                        "about" => SettingsSectionId.About,
                        "appearance" => SettingsSectionId.Appearance,
                        "widgets" => SettingsSectionId.Widgets,
                        "behavior" => SettingsSectionId.Behavior,
                        "shortcuts" => SettingsSectionId.Shortcuts,
                        "privacy" => SettingsSectionId.Privacy,
                        _ => SettingsSectionId.General,
                    };
                    var sw = settingsSvc.Show(section);
                    if (!string.IsNullOrEmpty(previewSettingsSearch))
                    {
                        sw.ViewModel.SearchText = previewSettingsSearch;
                    }

                    ApplyPreviewAppearanceFlags(args, sw.ViewModel.Appearance);
                    mainWindow.Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        () =>
                        {
                            ApplyPreviewAppearanceFlags(args, sw.ViewModel.Appearance);
                            if (args.Contains("--preview-reset-confirm", StringComparer.OrdinalIgnoreCase))
                            {
                                if (section == SettingsSectionId.Widgets)
                                {
                                    sw.ViewModel.Widgets.IsResetConfirmationVisible = true;
                                }
                                else
                                {
                                    sw.ViewModel.Appearance.IsResetConfirmationVisible = true;
                                }

                                sw.ScrollContentToBottom();
                            }

                            if (args.Contains("--preview-fail-save", StringComparer.OrdinalIgnoreCase))
                            {
                                if (section == SettingsSectionId.Widgets)
                                {
                                    sw.ViewModel.Widgets.HideWidgetCommand.Execute(WidgetLayoutSettings.CalendarWidgetId);
                                    _ = sw.ViewModel.Widgets.FlushPendingAsync();
                                }
                                else
                                {
                                    sw.ViewModel.Appearance.CollapsedWidth = 220;
                                    _ = sw.ViewModel.Appearance.FlushPendingAsync();
                                }
                            }

                            if (args.Contains("--preview-primary-full", StringComparer.OrdinalIgnoreCase))
                            {
                                _ = sw.ViewModel.Widgets.TryReorderOrMove(WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Primary);
                            }

                            if (args.Contains("--preview-clipboard-hidden-active", StringComparer.OrdinalIgnoreCase))
                            {
                                var clipVm = host.Services.GetRequiredService<ClipboardViewModel>();
                                clipVm.EnableCommand.Execute(null);
                                sw.ScrollContentToBottom();
                            }

                            if (args.Contains("--preview-clipboard-hidden-paused", StringComparer.OrdinalIgnoreCase))
                            {
                                var clipVm = host.Services.GetRequiredService<ClipboardViewModel>();
                                clipVm.EnableCommand.Execute(null);
                                clipVm.TogglePauseCommand.Execute(null);
                                sw.ScrollContentToBottom();
                            }

                            if (args.Contains("--preview-clipboard-erase-confirm", StringComparer.OrdinalIgnoreCase))
                            {
                                var clipVm = host.Services.GetRequiredService<ClipboardViewModel>();
                                clipVm.EnableCommand.Execute(null);
                                sw.ViewModel.Widgets.RequestDisableClipboardCommand.Execute(null);
                                sw.ScrollContentToBottom();
                            }

                            if (args.Contains("--preview-scroll-bottom", StringComparer.OrdinalIgnoreCase))
                            {
                                sw.ScrollContentToBottom();
                            }

                            if (args.Contains("--preview-focus", StringComparer.OrdinalIgnoreCase))
                            {
                                sw.FocusSearchBoxForPreview();
                            }
                        });
                }

                if (!string.IsNullOrEmpty(previewDiagFile))
                {
                    var reqW = GetArgValue(args, "--preview-width") ?? "default";
                    var reqH = GetArgValue(args, "--preview-height") ?? "default";
                    var reqR = GetArgValue(args, "--preview-radius") ?? "default";
                    var expectExpanded = previewExpand || previewPin;
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    void WriteWhenSettled()
                    {
                        var settled = !mainWindow.IsAnimating
                            && (!expectExpanded || vm.StateMachine.IsExpandedOrExpanding && vm.StateMachine.CurrentState is NotchState.Expanded or NotchState.Pinned);
                        if (!settled && DateTime.UtcNow < deadline)
                        {
                            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
                            timer.Tick += (_, _) =>
                            {
                                timer.Stop();
                                WriteWhenSettled();
                            };
                            timer.Start();
                            return;
                        }

                        try
                        {
                            mainWindow.UpdateLayout();
                            var line = $"requested={reqW}x{reqH} r={reqR};{mainWindow.GetGeometryDiagnostics()}";
                            System.IO.File.WriteAllText(previewDiagFile, line);
                        }
                        catch
                        {
                            // Debug-only diagnostic write.
                        }
                    }

                    mainWindow.Dispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                        WriteWhenSettled);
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

    private static void ConfigureServices(IServiceCollection services, bool isPreview, WindowsAppPaths? appPaths, string[]? args, string? previewScenario, string? previewMonitorScenario)
    {
        if (appPaths is not null)
        {
            services.AddSingleton<IAppPaths>(appPaths);
        }
        else
        {
            services.AddSingleton<IAppPaths, WindowsAppPaths>();
        }

        services.AddSingleton<IPlatformWindowService, WindowsPlatformWindowService>();
        services.AddSingleton<ISettingsStore>(provider =>
        {
#if DEBUG
            if (isPreview)
            {
                return CreatePreviewSettingsStore(args ?? []);
            }
#endif
            var paths = provider.GetRequiredService<IAppPaths>();
            return new JsonSettingsStore(paths.SettingsFilePath);
        });
        services.AddSingleton<MoxiSettingsService>();
        services.AddSingleton<ThemeService>();
        if (appPaths?.IsSandboxed == true)
        {
            services.AddSingleton<IStartupService, SandboxedStartupService>();
            services.AddSingleton<IShortcutRegistrationService, SandboxedShortcutService>();
        }
        else
        {
            services.AddSingleton<IStartupService, WindowsStartupService>();
            services.AddSingleton<IShortcutRegistrationService, WindowsHotkeyService>();
        }

        services.AddSingleton<IFullscreenService, WindowsFullscreenService>();
        services.AddSingleton<IDiagnosticEnvironmentProvider, WindowsDiagnosticInfoProvider>();
        services.AddSingleton<IDataFileDialogService, WindowsFileDialogService>();
        services.AddSingleton(provider =>
        {
            var paths = provider.GetRequiredService<IAppPaths>();
            var noteStore = provider.GetRequiredService<INoteStore>();
            var timerStore = provider.GetRequiredService<IFocusTimerStore>();
            var notesPath = noteStore is WindowsNoteStore wns
                ? wns.FilePath
                : System.IO.Path.Combine(paths.ConfigDirectory, "notes", "notes.dat");
            var timerPath = timerStore is WindowsFocusTimerStore wts
                ? wts.FilePath
                : System.IO.Path.Combine(paths.ConfigDirectory, "timer.json");

            return new DataManagementService(
                provider.GetRequiredService<MoxiSettingsService>(),
                provider.GetRequiredService<ClipboardViewModel>(),
                provider.GetRequiredService<ShelfViewModel>(),
                provider.GetRequiredService<NotesViewModel>(),
                provider.GetRequiredService<TimerViewModel>(),
                provider.GetRequiredService<IDiagnosticEnvironmentProvider>(),
                provider.GetRequiredService<IDataFileDialogService>(),
                provider.GetRequiredService<IClipboardService>(),
                provider.GetRequiredService<IStartupService>(),
                provider.GetRequiredService<IShortcutRegistrationService>(),
                paths.SettingsFilePath,
                notesPath,
                timerPath);
        });
        services.AddSingleton(provider => new SettingsWindowService(
            provider.GetRequiredService<MoxiSettingsService>(),
            provider.GetRequiredService<ThemeService>(),
            provider.GetRequiredService<ClipboardViewModel>(),
            provider.GetRequiredService<IStartupService>(),
            provider.GetRequiredService<IPlatformWindowService>(),
            provider.GetRequiredService<IShortcutRegistrationService>(),
            provider.GetRequiredService<DataManagementService>()));

#if DEBUG
        if (isPreview)
        {
            services.AddSingleton<IMediaSessionService>(_ => new Preview.PreviewMediaSessionService(previewScenario));
            services.AddSingleton<IClipboardService, Preview.PreviewClipboardService>();
            services.AddSingleton<IShellFileService, Preview.PreviewShellFileService>();
            services.AddSingleton<INoteStore, Preview.PreviewNoteStore>();
            services.AddSingleton<IFocusTimerStore, Preview.PreviewFocusTimerStore>();
            services.AddSingleton(_ => new SystemMonitorViewModel(new Preview.PreviewSystemMetricsProvider(previewMonitorScenario)));
        }
        else
        {
            services.AddSingleton<IMediaSessionService, WindowsMediaSessionService>();
            services.AddSingleton<IClipboardService, WindowsClipboardService>();
            services.AddSingleton<IShellFileService, WindowsShellFileService>();
            services.AddSingleton<INoteStore>(provider =>
            {
                var paths = provider.GetRequiredService<IAppPaths>();
                return new WindowsNoteStore(System.IO.Path.Combine(paths.ConfigDirectory, "notes", "notes.dat"));
            });
            services.AddSingleton<IFocusTimerStore>(provider =>
            {
                var paths = provider.GetRequiredService<IAppPaths>();
                return new WindowsFocusTimerStore(System.IO.Path.Combine(paths.ConfigDirectory, "timer.json"));
            });
            services.AddSingleton(_ => new SystemMonitorViewModel(new WindowsSystemMetricsProvider()));
        }
#else
        services.AddSingleton<IMediaSessionService, WindowsMediaSessionService>();
        services.AddSingleton<IClipboardService, WindowsClipboardService>();
        services.AddSingleton<IShellFileService, WindowsShellFileService>();
        services.AddSingleton<INoteStore>(provider =>
        {
            var paths = provider.GetRequiredService<IAppPaths>();
            return new WindowsNoteStore(System.IO.Path.Combine(paths.ConfigDirectory, "notes", "notes.dat"));
        });
        services.AddSingleton<IFocusTimerStore>(provider =>
        {
            var paths = provider.GetRequiredService<IAppPaths>();
            return new WindowsFocusTimerStore(System.IO.Path.Combine(paths.ConfigDirectory, "timer.json"));
        });
        services.AddSingleton(_ => new SystemMonitorViewModel(new WindowsSystemMetricsProvider()));
#endif

        services.AddSingleton<ClipboardHistory>();
        services.AddSingleton<FileShelf>();
        services.AddSingleton<FileIconProvider>();
        services.AddSingleton<NoteBook>();
        services.AddSingleton<FocusTimerEngine>();
        services.AddSingleton<TimerNotificationService>();
        services.AddSingleton<NotchStateMachine>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<GlobalHotkeyService>();
        services.AddSingleton<DisplayPowerMonitor>();

        services.AddSingleton<IMoxiWidget, MediaWidgetDescriptor>();
        services.AddSingleton<IMoxiWidget, ClockWidgetDescriptor>();
        services.AddSingleton<IMoxiWidget, ClipboardWidgetDescriptor>();
        services.AddSingleton<IMoxiWidget, ShelfWidgetDescriptor>();
        services.AddSingleton<IMoxiWidget, NotesWidgetDescriptor>();
        services.AddSingleton<IMoxiWidget, TimerWidgetDescriptor>();
        services.AddSingleton<IMoxiWidget, CalendarWidgetDescriptor>();
        services.AddSingleton<IMoxiWidget, SystemMonitorWidgetDescriptor>();
        services.AddSingleton<WidgetRegistry>();

        services.AddSingleton<MediaViewModel>();
        services.AddSingleton<ClipboardViewModel>();
        services.AddSingleton<NotesViewModel>();
        services.AddSingleton(provider => new TimerViewModel(
            provider.GetRequiredService<FocusTimerEngine>(),
            provider.GetRequiredService<IFocusTimerStore>(),
            TimeProvider.System,
            provider.GetRequiredService<TimerNotificationService>().NotifyPhaseCompleted));
        services.AddSingleton(provider => new CalendarViewModel(
            provider.GetRequiredService<MoxiSettingsService>(),
            TimeProvider.System));
        services.AddSingleton(provider => new ShelfViewModel(
            provider.GetRequiredService<FileShelf>(),
            provider.GetRequiredService<IShellFileService>(),
            provider.GetRequiredService<FileIconProvider>().GetIcon));
        services.AddSingleton<NotchViewModel>();
        services.AddSingleton<MainWindow>();
        services.AddSingleton<App>();
    }

#if DEBUG
    private sealed class PreviewSettingsStore : ISettingsStore
    {
        private MoxiSettings _settings;
        private readonly bool _failSaves;

        public PreviewSettingsStore(MoxiSettings initial, bool failSaves = false)
        {
            _settings = initial;
            _failSaves = failSaves;
        }

        public Task<MoxiSettings> LoadAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(_settings);

        public Task SaveAsync(MoxiSettings settings, CancellationToken cancellationToken = default)
        {
            if (_failSaves)
            {
                throw new System.IO.IOException("Simulated preview save failure");
            }

            _settings = settings;
            return Task.CompletedTask;
        }
    }

    private static ISettingsStore CreatePreviewSettingsStore(string[] args)
    {
        if (args.Contains("--preview-readonly", StringComparer.OrdinalIgnoreCase))
        {
            // Exercise the real production JsonSettingsStore.LastLoadState future-schema read-only recovery path.
            var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "moxi-preview-readonly");
            System.IO.Directory.CreateDirectory(tempDir);
            var tempPath = System.IO.Path.Combine(tempDir, "settings.json");
            System.IO.File.WriteAllText(tempPath, "{\"SchemaVersion\": 999, \"Theme\": \"Dark\"}");
            return new JsonSettingsStore(tempPath);
        }

        var baseSettings = new MoxiSettings();
        var appearance = baseSettings.Appearance;

        var theme = GetArgValue(args, "--preview-theme");
        if (!string.IsNullOrEmpty(theme))
        {
            baseSettings = baseSettings with { Theme = SettingsValidator.NormalizeTheme(theme) };
        }

        var accent = GetArgValue(args, "--preview-accent");
        if (!string.IsNullOrEmpty(accent) && AppearanceValidator.TryNormalizeHex(accent, out var normAccent))
        {
            appearance = appearance with { AccentColorHex = normAccent };
        }

        var bg = GetArgValue(args, "--preview-bg");
        if (!string.IsNullOrEmpty(bg) && AppearanceValidator.TryNormalizeHex(bg, out var normBg))
        {
            appearance = appearance with { NotchBackgroundHex = normBg };
        }

        if (int.TryParse(GetArgValue(args, "--preview-width"), out var w))
        {
            appearance = appearance with { CollapsedWidth = w };
        }

        if (int.TryParse(GetArgValue(args, "--preview-height"), out var h))
        {
            appearance = appearance with { CollapsedHeight = h };
        }

        if (int.TryParse(GetArgValue(args, "--preview-radius"), out var r))
        {
            appearance = appearance with { CollapsedCornerRadius = r };
        }

        var motion = GetArgValue(args, "--preview-motion");
        if (!string.IsNullOrEmpty(motion))
        {
            appearance = appearance with { MotionMode = AppearanceValidator.NormalizeMotionMode(motion) };
        }

        var failSaves = args.Contains("--preview-fail-save", StringComparer.OrdinalIgnoreCase);
        if (args.Contains("--preview-widgets-custom", StringComparer.OrdinalIgnoreCase))
        {
            var customWidgets = new WidgetLayoutSettings
            {
                Entries =
                [
                    new(WidgetLayoutSettings.HomeWidgetId, WidgetPlacement.Primary, 0),
                    new(WidgetLayoutSettings.CalendarWidgetId, WidgetPlacement.Primary, 10),
                    new(WidgetLayoutSettings.TimerWidgetId, WidgetPlacement.Primary, 20),
                    new(WidgetLayoutSettings.MonitorWidgetId, WidgetPlacement.Primary, 30),
                    new(WidgetLayoutSettings.MediaWidgetId, WidgetPlacement.More, 40),
                    new(WidgetLayoutSettings.NotesWidgetId, WidgetPlacement.More, 50),
                    new(WidgetLayoutSettings.ShelfWidgetId, WidgetPlacement.More, 60),
                    new(WidgetLayoutSettings.ClipboardWidgetId, WidgetPlacement.Hidden, 70),
                ],
                DefaultWidgetId = args.Contains("--preview-default-calendar", StringComparer.OrdinalIgnoreCase)
                    ? WidgetLayoutSettings.CalendarWidgetId
                    : WidgetLayoutSettings.AutomaticDefaultWidget,
                AutoShowActiveMedia = !args.Contains("--preview-auto-media-off", StringComparer.OrdinalIgnoreCase),
            };
            baseSettings = baseSettings with { Widgets = WidgetLayoutValidator.Normalize(customWidgets) };
        }

        return new PreviewSettingsStore(
            SettingsValidator.Normalize(baseSettings with { Appearance = appearance }),
            failSaves: failSaves);
    }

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

    private static void ApplyPreviewAppearanceFlags(string[] args, AppearanceSettingsViewModel vm)
    {
        var theme = GetArgValue(args, "--preview-theme");
        if (!string.IsNullOrEmpty(theme))
        {
            vm.Theme = SettingsValidator.NormalizeTheme(theme);
        }

        var accent = GetArgValue(args, "--preview-accent");
        if (!string.IsNullOrEmpty(accent))
        {
            vm.AccentHexInput = accent;
        }

        var bg = GetArgValue(args, "--preview-bg");
        if (!string.IsNullOrEmpty(bg))
        {
            vm.BackgroundHexInput = bg;
        }

        if (int.TryParse(GetArgValue(args, "--preview-width"), out var w))
        {
            vm.CollapsedWidth = w;
        }

        if (int.TryParse(GetArgValue(args, "--preview-height"), out var h))
        {
            vm.CollapsedHeight = h;
        }

        if (int.TryParse(GetArgValue(args, "--preview-radius"), out var r))
        {
            vm.CollapsedCornerRadius = r;
        }

        var motion = GetArgValue(args, "--preview-motion");
        if (!string.IsNullOrEmpty(motion))
        {
            vm.MotionMode = AppearanceValidator.NormalizeMotionMode(motion);
        }

        if (args.Contains("--preview-expanded-preview", StringComparer.OrdinalIgnoreCase))
        {
            vm.IsPreviewExpanded = true;
        }

        if (args.Contains("--preview-reset-confirm", StringComparer.OrdinalIgnoreCase))
        {
            vm.IsResetConfirmationVisible = true;
        }

        if (args.Contains("--preview-invalid-hex", StringComparer.OrdinalIgnoreCase))
        {
            vm.AccentHexInput = "not-hex";
        }
    }

    private static void ApplyPreviewCalendarScenario(CalendarViewModel vm, string scenario)
    {
        switch (scenario.Trim().ToLowerInvariant())
        {
            case "leap":
                vm.ApplySettings(new MoxiSettings { CalendarFirstDayOfWeek = "Monday" });
                vm.SetDisplayDate(2024, 2, new DateOnly(2024, 2, 29));
                break;
            case "weeks":
                vm.ApplySettings(new MoxiSettings { CalendarFirstDayOfWeek = "Monday", CalendarShowWeekNumbers = true });
                vm.SetDisplayDate(2026, 12, new DateOnly(2026, 12, 21));
                break;
            case "future":
                vm.SetDisplayDate(2026, 12, vm.Today.AddDays(5));
                break;
            case "sunday":
                vm.ApplySettings(new MoxiSettings { CalendarFirstDayOfWeek = "Sunday" });
                break;
            case "preferences":
                vm.IsPreferencesOpen = true;
                break;
            default:
                vm.ApplySettings(new MoxiSettings { CalendarFirstDayOfWeek = "Monday" });
                break;
        }
    }
#endif

    private sealed class SandboxedStartupService : IStartupService
    {
        private bool _enabled;

        public StartupRegistrationResult GetState() =>
            new(true, _enabled ? StartupRegistrationState.Enabled : StartupRegistrationState.Disabled, "Sandboxed profile.");

        public StartupRegistrationResult SetEnabled(bool enabled)
        {
            _enabled = enabled;
            return new StartupRegistrationResult(true, _enabled ? StartupRegistrationState.Enabled : StartupRegistrationState.Disabled, "Sandboxed profile.");
        }
    }

    private sealed class SandboxedShortcutService : IShortcutRegistrationService
    {
        private readonly Dictionary<ShortcutAction, ShortcutRegistrationStatus> _statuses = [];

        public event EventHandler<ShortcutAction>? ShortcutPressed { add { } remove { } }

        public IReadOnlyDictionary<ShortcutAction, ShortcutRegistrationStatus> Statuses => _statuses;

        public ShortcutRegistrationStatus ApplyBinding(ShortcutBinding binding)
        {
            var status = new ShortcutRegistrationStatus(
                binding.Action,
                OperationSucceeded: true,
                IsRegistered: binding.IsAssigned && binding.Gesture is not null,
                EffectiveGesture: binding.Gesture,
                RequestedGesture: binding.Gesture,
                NativeErrorCode: 0,
                ErrorMessage: null);
            _statuses[binding.Action] = status;
            return status;
        }

        public IReadOnlyList<ShortcutRegistrationStatus> ApplyAll(ShortcutSettings settings)
        {
            var list = new List<ShortcutRegistrationStatus>(4);
            foreach (ShortcutAction action in Enum.GetValues<ShortcutAction>())
            {
                list.Add(ApplyBinding(settings.GetBinding(action)));
            }

            return list;
        }

        public string GetDisplayGesture(ShortcutAction action) =>
            _statuses.TryGetValue(action, out var s) && s.EffectiveGesture is { } g ? g.DisplayText : string.Empty;

        public void Dispose()
        {
        }
    }
}
