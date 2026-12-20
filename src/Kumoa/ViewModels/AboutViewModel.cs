using System.Diagnostics;
using System.Reflection;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Services;

namespace Kumoa.ViewModels;

/// <summary>Standalone About page: app version, links, license and local data location.</summary>
public sealed partial class AboutViewModel
{
    private readonly AppServices _services;

    public AboutViewModel(AppServices services)
    {
        _services = services;
    }

    public string VersionText
    {
        get
        {
            var version = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                ?? Assembly.GetExecutingAssembly().GetName().Version?.ToString()
                ?? "1.0";
            var plus = version.IndexOf('+');
            return plus >= 0 ? version[..plus] : version;
        }
    }

    public string DataDirectoryPath => _services.Paths.RootDirectory;

    public const string RepositoryUrl = "https://github.com/whynbnb/Kumoa";

    [RelayCommand]
    private void OpenRepository()
    {
        try
        {
            Process.Start(new ProcessStartInfo(RepositoryUrl) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Opening the repository is best effort.
        }
    }

    [RelayCommand]
    private void OpenDataFolder()
    {
        try
        {
            var path = _services.Paths.RootDirectory;
            Directory.CreateDirectory(path);
            var startInfo = OperatingSystem.IsMacOS()
                ? new ProcessStartInfo("open", [path])
                : OperatingSystem.IsWindows()
                    ? new ProcessStartInfo("explorer.exe", [path])
                    : new ProcessStartInfo("xdg-open", [path]);
            startInfo.UseShellExecute = true;
            Process.Start(startInfo);
        }
        catch (Exception)
        {
            // Opening the data folder is best effort.
        }
    }
}
