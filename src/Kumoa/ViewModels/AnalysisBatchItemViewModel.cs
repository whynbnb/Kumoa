using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;
using Kumoa.Services;

namespace Kumoa.ViewModels;

public enum AnalysisBatchItemState
{
    Queued,
    Running,
    Canceling,
    Done,
    Failed,
    Skipped,
    Canceled,
}

/// <summary>One row in the floating batch analysis queue panel.</summary>
public sealed partial class AnalysisBatchItemViewModel : ObservableObject
{
    private readonly LocalizationService _loc;
    private readonly Action<string> _cancel;

    public AnalysisBatchItemViewModel(LinkRecord model, LocalizationService loc, Action<string> cancel)
    {
        _loc = loc;
        _cancel = cancel;
        LinkId = model.Id;
        Title = model.DisplayTitle;
        Subtitle = UrlNormalizer.GetDisplayUrl(model.Url, 64);
    }

    public string LinkId { get; }
    public string Title { get; }
    public string Subtitle { get; }

    public AnalysisBatchItemState State { get; private set; } = AnalysisBatchItemState.Queued;
    public string ErrorText { get; private set; } = string.Empty;

    public string StatusText => State switch
    {
        AnalysisBatchItemState.Queued => _loc.Get("AnalysisBatchQueued"),
        AnalysisBatchItemState.Running => _loc.Get("AnalysisBatchRunning"),
        AnalysisBatchItemState.Canceling => _loc.Get("AnalysisBatchCanceling"),
        AnalysisBatchItemState.Done => _loc.Get("AnalysisBatchDone"),
        AnalysisBatchItemState.Failed => _loc.Get("AnalysisBatchFailed"),
        AnalysisBatchItemState.Skipped => _loc.Get("AnalysisBatchSkipped"),
        _ => _loc.Get("AnalysisBatchCanceled"),
    };

    public bool CanCancel => State is AnalysisBatchItemState.Queued or AnalysisBatchItemState.Running;
    public bool IsQueued => State == AnalysisBatchItemState.Queued;
    public bool IsRunning => State == AnalysisBatchItemState.Running;
    public bool IsCanceling => State == AnalysisBatchItemState.Canceling;
    public bool IsDone => State == AnalysisBatchItemState.Done;
    public bool IsFailed => State == AnalysisBatchItemState.Failed;
    public bool IsSkipped => State == AnalysisBatchItemState.Skipped;
    public bool IsCanceled => State == AnalysisBatchItemState.Canceled;

    public void SetState(AnalysisBatchItemState state)
    {
        if (State == state)
            return;
        State = state;
        OnPropertyChanged(string.Empty);
    }

    public void SetFailed(string? error)
    {
        ErrorText = error ?? string.Empty;
        SetState(AnalysisBatchItemState.Failed);
        OnPropertyChanged(nameof(ErrorText));
    }

    [RelayCommand]
    private void Cancel() => _cancel(LinkId);
}
