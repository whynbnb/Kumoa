using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Configuration;
using Kumoa.Services;

namespace Kumoa.Views;

/// <summary>Master-lock password dialog used to encrypt exported config files and unlock imports.</summary>
public partial class MasterPasswordWindow : Window
{
    private readonly LocalizationService _loc;
    private readonly bool _isExport;

    public string? Password { get; private set; }

    // Parameterless constructor for the XAML designer.
    public MasterPasswordWindow()
    {
        InitializeComponent();
        _loc = null!;
    }

    public MasterPasswordWindow(LocalizationService loc, bool isExport, string? initialError = null)
    {
        InitializeComponent();
        _loc = loc;
        _isExport = isExport;
        Title = loc.Get(isExport ? "ConfigMasterPasswordTitleExport" : "ConfigMasterPasswordTitleImport");
        HeaderTitle.Text = Title;
        HeaderSubtitle.Text = loc.Get(isExport
            ? "ConfigMasterPasswordSubtitleExport"
            : "ConfigMasterPasswordSubtitleImport");
        PasswordLabel.Text = loc.Get("ConfigMasterPasswordLabel");
        PasswordBox.PlaceholderText = loc.Get(isExport
            ? "ConfigMasterPasswordPlaceholder"
            : "ConfigMasterPasswordPlaceholderImport");
        ConfirmLabel.Text = loc.Get("ConfigMasterPasswordConfirmLabel");
        ConfirmBox.PlaceholderText = loc.Get("ConfigMasterPasswordConfirmPlaceholder");
        ConfirmPanel.IsVisible = isExport;
        ConfirmButton.Content = loc.Get(isExport ? "ConfigMasterPasswordSet" : "ConfigMasterPasswordUnlock");
        CancelButton.Content = loc.Get("Cancel");
        Height = isExport ? 390 : 300;

        if (!string.IsNullOrWhiteSpace(initialError))
        {
            ErrorText.Text = initialError;
            ErrorBanner.IsVisible = true;
        }
        Opened += (_, _) => PasswordBox.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        var password = PasswordBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(password))
        {
            ShowError(_loc.Get("ConfigMasterPasswordRequired"));
            return;
        }
        if (_isExport && password.Length < ConfigBundleService.MinMasterPasswordLength)
        {
            ShowError(_loc.Get("ConfigMasterPasswordTooShort"));
            return;
        }
        if (_isExport && !string.Equals(password, ConfirmBox.Text ?? string.Empty, StringComparison.Ordinal))
        {
            ShowError(_loc.Get("ConfigMasterPasswordMismatch"));
            return;
        }
        Password = password;
        Close(true);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorBanner.IsVisible = true;
        PasswordBox.Focus();
    }
}
