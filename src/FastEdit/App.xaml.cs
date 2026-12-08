using System.Windows;
using System.Diagnostics;
using FastEdit.Helpers;
using FastEdit.Infrastructure;
using FastEdit.Services;
using FastEdit.Services.Interfaces;
using FastEdit.ViewModels;
using FastEdit.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace FastEdit;

public partial class App : Application
{
    private IHost? _host;
    private SingleInstanceIpc? _singleInstanceIpc;

    public static IServiceProvider Services { get; private set; } = null!;

    /// <summary>Command-line file paths passed to the app (e.g. from Explorer "Open with").</summary>
    public static IReadOnlyList<string> StartupFiles { get; private set; } = Array.Empty<string>();
    public static StartupArguments StartupArgs { get; private set; } = StartupArguments.Empty;
    public static bool HasAnotherRunningInstance { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        HasAnotherRunningInstance = DetectAnotherRunningInstance();

        var parsedArgs = StartupArgumentsParser.Parse(e.Args);
        StartupArgs = parsedArgs;
        StartupFiles = parsedArgs.ExistingFiles;

        var profilePath = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "FastEdit");
        var ipc = new SingleInstanceIpc(profilePath);

        if (!parsedArgs.ForceNewWindow &&
            HasAnotherRunningInstance &&
            ipc.TryForwardArguments(e.Args ?? Array.Empty<string>()))
        {
            ipc.Dispose();
            Shutdown();
            return;
        }

        _singleInstanceIpc = ipc;

        // Global exception handlers with persistent crash logs
        DispatcherUnhandledException += (s, args) =>
        {
            Trace.TraceError($"Unhandled UI exception: {args.Exception}");
            var logPath = CrashLogWriter.Write(args.Exception, "UI");

            if (CrashLogWriter.IsFatal(args.Exception))
            {
                args.Handled = false;
                return;
            }

            var detail = logPath != null
                ? $"{args.Exception.Message}\n\nDetails were written to:\n{logPath}"
                : args.Exception.Message;
            MessageBox.Show(detail, "FastEdit Error", MessageBoxButton.OK, MessageBoxImage.Error);
            args.Handled = true;
        };

        AppDomain.CurrentDomain.UnhandledException += (s, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                Trace.TraceError($"Unhandled domain exception: {ex}");
                CrashLogWriter.Write(ex, "AppDomain");
            }
        };

        _host = Host.CreateDefaultBuilder()
            .ConfigureServices((context, services) =>
            {
                // Core services
                services.AddSingleton<SettingsService>();
                services.AddSingleton<ISettingsService>(
                    sp => sp.GetRequiredService<SettingsService>());
                services.AddSingleton<IShutdownSessionStore>(
                    sp => sp.GetRequiredService<SettingsService>());
                services.AddSingleton<IThemeService, ThemeService>();
                services.AddSingleton<IFileService, FileService>();
                services.AddSingleton<IFileSystemService, FileSystemService>();
                services.AddSingleton<IDialogService, DialogService>();
                services.AddSingleton<ITextToolsService, TextToolsService>();
                services.AddSingleton<AutoSaveService>();
                services.AddSingleton<IAutoSaveService>(sp => sp.GetRequiredService<AutoSaveService>());
                services.AddSingleton<IWorkspaceService, WorkspaceService>();
                services.AddSingleton<IMacroService, MacroService>();
                services.AddSingleton<IDispatcherService, WpfDispatcherService>();
                services.AddSingleton<IProcessService, ProcessService>();
                services.AddTransient<IFileWatcherService, FileWatcherService>();
                services.AddSingleton<IUpdateService, UpdateService>();
                services.AddSingleton<IGitService, GitService>();
                services.AddSingleton<IKeyBindingService, KeyBindingService>();
                services.AddSingleton<IShellIntegrationService, ShellIntegrationService>();
                services.AddSingleton<ILineFilterService, LineFilterService>();
                services.AddSingleton<DocumentSessionCoordinator>();

                // Factories
                services.AddSingleton<IEditorTabFactory, EditorTabFactory>();
                services.AddSingleton<ICommandRunnerFactory, CommandRunnerFactory>();

                // ViewModels
                services.AddSingleton<MainViewModel>();
                services.AddSingleton<FileTreeViewModel>();
                services.AddTransient<EditorTabViewModel>();
                services.AddTransient<FindInFilesViewModel>();

                // Views
                services.AddSingleton<MainWindow>();
            })
            .Build();

        Services = _host.Services;

        // Register custom syntax highlighting definitions
        SyntaxHighlightingRegistrar.RegisterAll();

        // Apply saved theme from settings
        var settingsService = Services.GetRequiredService<ISettingsService>();
        var themeService = Services.GetRequiredService<IThemeService>();
        themeService.ApplyTheme(settingsService.ThemeName);

        // Start main window
        var mainWindow = Services.GetRequiredService<MainWindow>();
        mainWindow.Show();

        // Listen for files/folders forwarded from subsequent launches
        _singleInstanceIpc?.StartListening(incomingArgs =>
            mainWindow.HandleExternalLaunchArguments(incomingArgs));

        // Start auto-save service
        var autoSave = Services.GetRequiredService<AutoSaveService>();
        var mainVm = Services.GetRequiredService<MainViewModel>();
        autoSave.SetEntryProvider(() => mainVm.GetAutoSaveEntries());
        autoSave.IntervalSeconds = settingsService.AutoSaveIntervalSeconds;
        autoSave.Start();
    }

    private static bool DetectAnotherRunningInstance()
    {
        using var currentProcess = Process.GetCurrentProcess();

        foreach (var process in Process.GetProcessesByName(currentProcess.ProcessName))
        {
            using (process)
            {
                if (process.Id == currentProcess.Id)
                {
                    continue;
                }

                try
                {
                    if (!process.HasExited && process.MainWindowHandle != IntPtr.Zero)
                    {
                        return true;
                    }
                }
                catch (InvalidOperationException ex)
                {
                    Trace.TraceWarning("Failed to inspect running FastEdit process '{0}': {1}", process.Id, ex.Message);
                }
            }
        }

        return false;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _singleInstanceIpc?.Dispose();
        _singleInstanceIpc = null;

        var autoSave = Services?.GetService<AutoSaveService>();
        autoSave?.Stop();
        autoSave?.MarkCleanShutdown();

        _host?.Dispose();
        base.OnExit(e);
    }
}
