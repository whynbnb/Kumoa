using Avalonia.Controls;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

public partial class TagManagerWindow : Window
{
    private readonly TagManagerViewModel _viewModel;

    // Parameterless constructor for the XAML designer.
    public TagManagerWindow()
    {
        InitializeComponent();
        _viewModel = null!;
    }

    public TagManagerWindow(AppServices services)
    {
        InitializeComponent();
        _viewModel = new TagManagerViewModel(services);
        DataContext = _viewModel;

        _viewModel.CloseRequested += (_, _) => Close();
        _viewModel.ConfirmAsync = async (title, message) =>
        {
            var loc = services.Localization;
            var dialog = new ConfirmWindow(title, message, loc.Get("Delete"), loc.Get("Cancel"));
            return await dialog.ShowDialog<bool>(this);
        };

        Opened += async (_, _) => await _viewModel.InitializeAsync();
    }
}
