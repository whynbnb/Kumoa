using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Kumoa.Services;
using Kumoa.ViewModels;
using Kumoa.Views;

namespace Kumoa;

public partial class App : Application
{
    /// <summary>Command line arguments captured before Avalonia starts.</summary>
    public static string[] StartupArgs { get; set; } = [];

    private MainWindow? _mainWindow;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new AppServices(this);
            services.Initialize();
            var initialLinks = services.Repository.GetLinksAsync().GetAwaiter().GetResult();
            var initialFolders = services.Repository.GetFoldersAsync().GetAwaiter().GetResult();
            var initialVirtualFolders = services.Repository.GetVirtualFoldersAsync().GetAwaiter().GetResult();
            var viewModel = new MainViewModel(services, initialLinks, initialFolders, initialVirtualFolders);
            var window = new MainWindow(services, viewModel);
            desktop.MainWindow = window;
            _mainWindow = window;

            // Compress snapshots created by older versions in the background so large legacy
            // snapshot folders shrink without delaying startup.
            _ = Task.Run(async () =>
            {
                try
                {
                    await services.Backup.MigrateLegacySnapshotsAsync();
                }
                catch (Exception)
                {
                    // Migration is best effort; legacy .json snapshots remain fully supported.
                }
            });

            // Optional shortcuts:
            //   Kumoa --settings [general|providers|network|github|config|about]  opens a settings tab / About
            //   Kumoa --add-link                                            opens the add-link dialog
            //   Kumoa --manage [overview|backup|cleanup|linkcleanup|trash|imports|sync|foldersync]  opens the data manager
            var settingsTab = ResolveSettingsTab(StartupArgs);
            var addLink = StartupArgs.Contains("--add-link", StringComparer.OrdinalIgnoreCase);
            var manage = StartupArgs.Contains("--manage", StringComparer.OrdinalIgnoreCase);
            var manageTab = ResolveManageTab(StartupArgs);
            if (settingsTab is not null || addLink || manage)
            {
                window.Opened += async (_, _) =>
                {
                    if (settingsTab == "about")
                    {
                        await window.ShowAboutDialogAsync();
                    }
                    else if (settingsTab is not null)
                    {
                        var dialog = new SettingsWindow(services, settingsTab);
                        await dialog.ShowDialog(window);
                    }

                    if (addLink)
                        await window.ShowAddLinkDialogAsync();

                    if (manage)
                        await window.ShowManagerDialogAsync(manageTab);
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private async void OnAboutMenuClick(object? sender, EventArgs e)
    {
        if (_mainWindow is not null)
            await _mainWindow.ShowAboutDialogAsync();
    }

    private async void OnSettingsMenuClick(object? sender, EventArgs e)
    {
        if (_mainWindow is not null)
            await _mainWindow.OpenSettingsFromMenuAsync("general");
    }

    private static string ResolveManageTab(string[] args)
    {
        var index = Array.IndexOf(args, "--manage");
        if (index < 0)
            return "overview";
        var candidate = index + 1 < args.Length ? args[index + 1].ToLowerInvariant() : "overview";
        if (candidate is "folder-sync" or "librarysync" or "library-sync")
            candidate = "foldersync";
        return candidate is "overview" or "backup" or "cleanup" or "linkcleanup" or "trash" or "imports" or "sync" or "foldersync"
            ? candidate
            : "overview";
    }

    private static string? ResolveSettingsTab(string[] args)
    {
        var index = Array.IndexOf(args, "--settings");
        if (index < 0)
            return null;
        var candidate = index + 1 < args.Length ? args[index + 1].ToLowerInvariant() : "providers";
        return candidate is "general" or "providers" or "network" or "github" or "config" or "about" ? candidate : "providers";
    }
}
