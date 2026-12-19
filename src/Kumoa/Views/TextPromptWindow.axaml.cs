using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Services;

namespace Kumoa.Views;

/// <summary>Small single-line prompt dialog used for batch tag edits.</summary>
public partial class TextPromptWindow : Window
{
    private readonly LocalizationService _loc;

    public string? Value { get; private set; }

    // Parameterless constructor for the XAML designer.
    public TextPromptWindow()
    {
        InitializeComponent();
        _loc = null!;
    }

    public TextPromptWindow(LocalizationService loc, string title, string subtitle, string placeholder, string confirmText)
    {
        InitializeComponent();
        _loc = loc;
        Title = title;
        HeaderTitle.Text = title;
        HeaderSubtitle.Text = subtitle;
        ValueBox.PlaceholderText = placeholder;
        CancelButton.Content = loc.Get("Cancel");
        ConfirmButton.Content = confirmText;
        Opened += (_, _) => ValueBox.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnConfirmClick(object? sender, RoutedEventArgs e)
    {
        var text = ValueBox.Text?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            ErrorText.Text = _loc.Get("TextPromptRequired");
            ErrorBanner.IsVisible = true;
            ValueBox.Focus();
            return;
        }
        Value = text;
        Close(true);
    }
}
