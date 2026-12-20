using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace Kumoa.ViewModels;

/// <summary>
/// ObservableCollection that can replace its entire contents with a single Reset notification.
/// Filter switches with thousands of rows then update the bound list once instead of raising
/// thousands of individual add/remove notifications.
/// </summary>
public sealed class BulkObservableCollection<T> : ObservableCollection<T>
{
    private bool _suppressNotifications;

    public void ReplaceAll(IEnumerable<T> items)
    {
        var next = items as IList<T> ?? items.ToList();
        _suppressNotifications = true;
        try
        {
            Items.Clear();
            foreach (var item in next)
                Items.Add(item);
        }
        finally
        {
            _suppressNotifications = false;
        }

        OnPropertyChanged(new PropertyChangedEventArgs(nameof(Count)));
        OnPropertyChanged(new PropertyChangedEventArgs("Item[]"));
        OnCollectionChanged(new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    protected override void OnCollectionChanged(NotifyCollectionChangedEventArgs e)
    {
        if (_suppressNotifications)
            return;
        base.OnCollectionChanged(e);
    }

    protected override void OnPropertyChanged(PropertyChangedEventArgs e)
    {
        if (_suppressNotifications)
            return;
        base.OnPropertyChanged(e);
    }
}
