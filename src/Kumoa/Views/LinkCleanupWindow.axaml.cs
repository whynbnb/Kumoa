using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Models;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

/// <summary>Deep link-cleanup panel with selectable styles, rules and a live preview.</summary>
public partial class LinkCleanupWindow : Window
{
    private readonly LinkCleanupViewModel _viewModel;

    public LinkCleanupWindow()
    {
        InitializeComponent();
        _viewModel = null!;
    }

    public LinkCleanupWindow(AppServices services, string? linkId = null, LinkCleanupScope? initialScope = null)
    {
        InitializeComponent();
        _viewModel = new LinkCleanupViewModel(services, linkId, initialScope);
        DataContext = _viewModel;
        var loc = services.Localization;

        _viewModel.ConfirmAsync = async (title, message) =>
        {
            var dialog = new ConfirmWindow(title, message, loc.Get("ManagerConfirm"), loc.Get("Cancel"));
            return await dialog.ShowDialog<bool>(this);
        };

        Opened += async (_, _) => await _viewModel.InitializeAsync();
    }

    public bool AppliedAny => _viewModel?.AppliedAny ?? false;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
