using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Models;
using Kumoa.Services;
using Kumoa.ViewModels;

namespace Kumoa.Views;

/// <summary>Offline reader for the readable text stored in a page snapshot.</summary>
public partial class ReaderWindow : Window
{
    private readonly string _url = string.Empty;

    // Parameterless constructor for the XAML designer.
    public ReaderWindow()
    {
        InitializeComponent();
    }

    public ReaderWindow(AppServices services, PageSnapshotRecord record)
    {
        InitializeComponent();
        _url = record.Url;
        var loc = services.Localization;

        Title = loc.Get("ReaderTitle");
        HeaderTitle.Text = string.IsNullOrWhiteSpace(record.Title) ? loc.Get("HistoryUntitledPage") : record.Title;

        var meta = new List<string>();
        meta.Add(PageSnapshotItemViewModel.DescribeFetchMethod(record.FetchMethod, loc));
        if (!string.IsNullOrWhiteSpace(record.SiteName))
            meta.Add(record.SiteName);
        meta.Add(record.FetchedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
        MetaText.Text = string.Join(" · ", meta);
        UrlText.Text = record.Url;

        var body = string.IsNullOrWhiteSpace(record.Content) ? record.Excerpt : record.Content;
        ContentText.Text = string.IsNullOrWhiteSpace(body) ? loc.Get("ReaderEmpty") : body;
        OpenButton.Content = loc.Get("ReaderOpenInBrowser");
        CloseButton.Content = loc.Get("ReaderClose");
        OpenButton.IsVisible = !string.IsNullOrWhiteSpace(record.Url);
    }

    private void OnOpenInBrowserClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_url))
            return;
        try
        {
            Process.Start(new ProcessStartInfo(_url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            // Opening the browser is best effort.
        }
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}
