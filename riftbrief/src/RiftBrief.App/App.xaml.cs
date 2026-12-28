using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using RiftBrief.App.Services;
using RiftBrief.App.ViewModels;
using RiftBrief.Core.Ai;
using RiftBrief.Core.Cache;
using RiftBrief.Core.Config;
using RiftBrief.Core.DataDragon;
using RiftBrief.Core.Engine;
using RiftBrief.Core.Engine.RolePrediction;
using RiftBrief.Core.Knowledge;
using RiftBrief.Core.Lcu;
using RiftBrief.Core.Mocks;
using RiftBrief.Core.PostGame;
using RiftBrief.Core.PreScoring;

namespace RiftBrief.App;

public partial class App : System.Windows.Application
{
    private ServiceProvider? _serviceProvider;
    private ILogger<App>? _logger;
    private SingleInstanceGuard? _instanceGuard;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        RegisterGlobalExceptionHandlers();

        // Mock runs are for development and may run next to the installed app.
        var mockIndex = ParseMockArg(e.Args);
        if (mockIndex is null)
        {
            _instanceGuard = new SingleInstanceGuard();
            if (!_instanceGuard.IsFirstInstance)
            {
                _instanceGuard.ShowRunningInstance();
                Shutdown();
                return;
            }
        }

        MainViewModel viewModel;
        try
        {
            viewModel = ComposeAndShow();
        }
        catch (Exception ex)
        {
            // Without a window or tray icon the process would be invisible and block every later start.
            _logger?.LogCritical(ex, "RiftBrief could not start.");
            System.Windows.MessageBox.Show(
                $"RiftBrief konnte nicht starten. Häufige Ursache ist ein Fehler in einer Datei im Ordner config.\n\n{ex.Message}",
                "RiftBrief",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        if (mockIndex is null)
        {
            var logger = _logger!;
            _ = Task.Run(() => CompanionAppLauncher.StartIfNeeded(CompanionAppLauncher.BananaSmitePath, logger));
        }

        try
        {
            await viewModel.StartAsync(mockIndex);
        }
        catch (Exception ex)
        {
            _logger?.LogError(ex, "Error during RiftBrief startup.");
        }
    }

    private MainViewModel ComposeAndShow()
    {
        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();
        _logger = _serviceProvider.GetRequiredService<ILogger<App>>();

        var mainWindow = _serviceProvider.GetRequiredService<MainWindow>();
        var viewModel = _serviceProvider.GetRequiredService<MainViewModel>();
        var trayService = _serviceProvider.GetRequiredService<TrayIconService>();

        trayService.ShowWindowRequested += () => Dispatcher.Invoke(mainWindow.ShowFromTray);
        trayService.TestMockRequested += idx => Dispatcher.Invoke(() => _ = viewModel.RunMockAsync(idx));
        trayService.ReloadPatchRequested += () => Dispatcher.Invoke(() => _ = viewModel.ReloadPatchCacheAsync());
        trayService.ExitRequested += () => Dispatcher.Invoke(() => ExitGracefully(mainWindow));
        trayService.Initialize();

        MainWindow = mainWindow;
        mainWindow.ShowWithoutStealingFocus();

        _instanceGuard?.OnShowRequested(() => Dispatcher.InvokeAsync(mainWindow.ShowFromTray));
        return viewModel;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _serviceProvider?.Dispose();
        _instanceGuard?.Dispose();
        base.OnExit(e);
    }

    private void ExitGracefully(MainWindow mainWindow)
    {
        mainWindow.AllowClose = true;
        mainWindow.Close();
        Shutdown();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(builder =>
        {
            builder.AddDebug();
            builder.SetMinimumLevel(LogLevel.Information);
        });

        services.AddSingleton(_ => new ConfigLoader());
        services.AddSingleton(sp => sp.GetRequiredService<ConfigLoader>().LoadAppSettings());

        services.AddSingleton<IDataDragonService>(sp =>
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            return new DataDragonSyncService(http, sp.GetRequiredService<ILogger<DataDragonSyncService>>());
        });

        services.AddSingleton<IChampionProfileCatalog>(sp =>
            ChampionProfileCatalog.LoadFromConfigDirectory(sp.GetRequiredService<ConfigLoader>().ConfigDirectory));
        services.AddSingleton(sp =>
            MatchupOverridesCatalog.LoadOptionalFromConfigDirectory(sp.GetRequiredService<ConfigLoader>().ConfigDirectory));
        services.AddSingleton(_ => new LocalKnowledgeProvider());
        services.AddSingleton<IKnowledgeProvider>(sp => sp.GetRequiredService<LocalKnowledgeProvider>());
        services.AddSingleton<IKnowledgeSyncService>(sp =>
        {
            var knowledgeProvider = sp.GetRequiredService<LocalKnowledgeProvider>();
            return new KnowledgeSyncService(
                sp.GetRequiredService<ILogger<KnowledgeSyncService>>(),
                onKnowledgeUpdated: knowledgeProvider.InvalidateCache);
        });

        services.AddSingleton(sp =>
        {
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            var profiles = sp.GetRequiredService<IChampionProfileCatalog>();
            var profilesVersion = string.IsNullOrWhiteSpace(profiles.SchemaVersion) ? "1.0.0" : profiles.SchemaVersion;
            return new CoreCacheSyncService(
                http,
                sp.GetRequiredService<ILogger<CoreCacheSyncService>>(),
                profilesVersion: profilesVersion);
        });
        services.AddSingleton<ICoreDataCache>(sp => sp.GetRequiredService<CoreCacheSyncService>());
        services.AddSingleton<IChampionPickRateProvider>(sp => sp.GetRequiredService<CoreCacheSyncService>());
        services.AddSingleton<IRolePredictionEngine, RolePredictionEngine>();
        services.AddSingleton<MatchPreScorer>();

        services.AddSingleton<ILcuConnectionProvider, LcuLockfileProvider>();
        services.AddSingleton<ILcuRankProvider, LcuRankProvider>();
        services.AddSingleton<ILcuGameflowProvider, LcuGameflowProvider>();
        services.AddSingleton<ChampSelectStateMachine>();
        services.AddSingleton<MatchSessionCoordinator>();
        services.AddSingleton<LcuWebSocketWatcher>();
        services.AddSingleton<LiveClientGameWatcher>();
        services.AddSingleton<DraftContextBuilder>();
        services.AddSingleton<MockDraftLoader>();

        services.AddSingleton<IBriefingCoachClient>(sp =>
        {
            var handler = new SocketsHttpHandler
            {
                PooledConnectionLifetime = TimeSpan.FromMinutes(10),
                ConnectTimeout = TimeSpan.FromMilliseconds(1500)
            };
            var http = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            return new GeminiCoachClient(
                http,
                sp.GetRequiredService<ConfigLoader>(),
                sp.GetRequiredService<ILogger<GeminiCoachClient>>(),
                sp.GetRequiredService<IKnowledgeProvider>());
        });

        services.AddSingleton(sp => new PatchHintService(sp.GetRequiredService<ConfigLoader>().LoadChampionPool()));
        services.AddSingleton<IRiftReviewRunner>(sp => new RiftReviewRunner(
            sp.GetRequiredService<AppSettings>().RiftReview.Directory,
            sp.GetRequiredService<ILogger<RiftReviewRunner>>()));
        services.AddSingleton(sp => new PostGameReviewService(
            sp.GetRequiredService<MatchSessionCoordinator>(),
            sp.GetRequiredService<ILcuGameflowProvider>(),
            sp.GetRequiredService<IRiftReviewRunner>(),
            new PendingReviewStore(),
            sp.GetRequiredService<AppSettings>().Region,
            sp.GetRequiredService<ILogger<PostGameReviewService>>()));

        services.AddSingleton<WindowStateService>();
        services.AddSingleton<TrayIconService>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();
    }

    private static int? ParseMockArg(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (string.Equals(arg, "--mock", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Length && int.TryParse(args[i + 1], out var nextIndex))
                {
                    return Math.Max(1, nextIndex);
                }

                return 1;
            }

            if (arg.StartsWith("--mock=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(arg[7..], out var eqIndex))
            {
                return Math.Max(1, eqIndex);
            }
        }

        return null;
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += OnDomainUnhandledException;
        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        _logger?.LogError(e.Exception, "Unhandled UI exception.");
        e.Handled = true;
    }

    private void OnDomainUnhandledException(object sender, UnhandledExceptionEventArgs e)
    {
        if (e.ExceptionObject is Exception ex)
        {
            _logger?.LogCritical(ex, "Unhandled AppDomain exception.");
        }
    }

    private void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
    {
        _logger?.LogWarning(e.Exception, "Unobserved task exception.");
        e.SetObserved();
    }
}
