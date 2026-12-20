using Avalonia.Controls;
using Avalonia.Interactivity;
using Kumoa.Core.Models;
using Kumoa.Services;

namespace Kumoa.Views;

/// <summary>Structured confirmation dialog for single-link cleanup (before/after URL and title).</summary>
public partial class LinkCleanupConfirmWindow : Window
{
    public LinkCleanupConfirmWindow()
    {
        InitializeComponent();
    }

    public LinkCleanupConfirmWindow(AppServices services, LinkCleanupChange change)
        : this()
    {
        var loc = services.Localization;
        Title = loc.Get("LinkCleanupSingleConfirmTitle");
        HeadingText.Text = loc.Get("LinkCleanupSingleConfirmTitle");
        IntroText.Text = loc.Get("LinkCleanupConfirmIntro");
        UrlSectionLabel.Text = loc.Get("LinkCleanupConfirmUrlLabel");
        UrlBeforeLabel.Text = loc.Get("LinkCleanupConfirmBefore");
        UrlAfterLabel.Text = loc.Get("LinkCleanupConfirmAfter");
        OldUrlText.Text = change.OldUrl;
        ToolTip.SetTip(OldUrlText, change.OldUrl);
        NewUrlText.Text = change.NewUrl;
        ToolTip.SetTip(NewUrlText, change.NewUrl);

        TitleSection.IsVisible = change.HasTitleChange;
        TitleSectionLabel.Text = loc.Get("LinkCleanupConfirmTitleLabel");
        TitleBeforeLabel.Text = loc.Get("LinkCleanupConfirmBefore");
        TitleAfterLabel.Text = loc.Get("LinkCleanupConfirmAfter");
        OldTitleText.Text = change.Title;
        ToolTip.SetTip(OldTitleText, change.Title);
        NewTitleText.Text = change.NewTitle;
        ToolTip.SetTip(NewTitleText, change.NewTitle);

        SubtitleSection.IsVisible = change.HasDescriptionChange;
        SubtitleSectionLabel.Text = loc.Get("LinkCleanupConfirmSubtitleLabel");
        SubtitleBeforeLabel.Text = loc.Get("LinkCleanupConfirmBefore");
        SubtitleAfterLabel.Text = loc.Get("LinkCleanupConfirmAfter");
        OldSubtitleText.Text = change.OldGitHubDescription;
        ToolTip.SetTip(OldSubtitleText, change.OldGitHubDescription);
        NewSubtitleText.Text = change.NewGitHubDescription;
        ToolTip.SetTip(NewSubtitleText, change.NewGitHubDescription);

        SnapshotNoteText.Text = loc.Get("LinkCleanupConfirmSnapshotNote");
        ConfirmButton.Content = loc.Get("LinkCleanupConfirmAction");
        CancelButton.Content = loc.Get("Cancel");
        Opened += (_, _) => CancelButton.Focus();
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);
}
