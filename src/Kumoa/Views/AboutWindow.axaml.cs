using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

/// <summary>Standalone About page, separate from settings and configuration backup.</summary>
public partial class AboutWindow : Window
{
    // Parameterless constructor for the XAML designer.
    public AboutWindow()
    {
        InitializeComponent();
    }

    public AboutWindow(AppServices services)
    {
        InitializeComponent();
        DataContext = new AboutViewModel(services);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
