using AsbExplorer;
using Microsoft.Extensions.DependencyInjection;
using Terminal.Gui;
using AsbExplorer.Services;
using AsbExplorer.Views;
using AsbExplorer.Themes;

// Set up DI
var services = new ServiceCollection();
services.AddSingleton<ConnectionStore>();
services.AddSingleton<ConnectionClients>();
services.AddSingleton<FavoritesStore>();
services.AddSingleton<SettingsStore>();
services.AddSingleton<MessageFormatter>();
services.AddSingleton<ServiceBusConnectionService>();
services.AddSingleton<MessagePeekService>();
services.AddSingleton<IMessageRequeueService, MessageRequeueService>();
services.AddSingleton<ColumnConfigService>();
services.AddSingleton<ApplicationPropertyScanner>();
services.AddSingleton<MessageExportService>();
services.AddSingleton<MainWindow>();

if (args is ["--startup-smoke"])
{
    // Validate the packaged service graph and native SQLite dependency without
    // constructing profile stores, opening broker connections or starting the TUI.
    await using var smokeProvider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true });
    using var database = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
    database.Open();
    Console.WriteLine("Startup OK");
    return 0;
}

if (args.Length != 0)
{
    Console.OutputEncoding = new System.Text.UTF8Encoding(false);
    await using var cliProvider = services.BuildServiceProvider();
    return await CommandLine.RunAsync(args, cliProvider.GetRequiredService<ConnectionStore>(),
        cliProvider.GetRequiredService<ConnectionClients>(), Console.Out, Console.Error);
}

var provider = services.BuildServiceProvider();

// Load data BEFORE Application.Init() to avoid sync context deadlock
var favoritesStore = provider.GetRequiredService<FavoritesStore>();
var connectionStore = provider.GetRequiredService<ConnectionStore>();
var settingsStore = provider.GetRequiredService<SettingsStore>();
await favoritesStore.LoadAsync();
await connectionStore.LoadAsync();
await settingsStore.LoadAsync();

// Suppress Terminal.Gui config warnings about $schema property
ConfigurationManager.ThrowOnJsonErrors = false;

Application.Init(driver: null, driverName: "NetDriver");  // NetDriver for better resize + async support

// Set Ctrl+Q as the quit key (v2 default is Esc)
Application.QuitKey = Key.Q.WithCtrl;

try
{
    // Apply saved theme
    var theme = SolarizedTheme.GetScheme(settingsStore.Settings.Theme);
    Colors.ColorSchemes["Base"] = theme;
    Colors.ColorSchemes["Dialog"] = theme;
    Colors.ColorSchemes["Menu"] = theme;
    Colors.ColorSchemes["Error"] = theme;

    var mainWindow = provider.GetRequiredService<MainWindow>();
    mainWindow.ColorScheme = theme;
    mainWindow.Add(mainWindow.StatusBar);
    mainWindow.LoadInitialData();
    Application.Run(mainWindow);
}
finally
{
    Application.Shutdown();

    if (provider is IAsyncDisposable asyncDisposable)
    {
        await asyncDisposable.DisposeAsync();
    }
}

return 0;
