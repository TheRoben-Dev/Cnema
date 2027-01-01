using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cnema.ViewModels;

/// <summary>A row with a tick box in one of the "look first, then apply" lists.</summary>
public interface ITickRow : INotifyPropertyChanged
{
    bool IsChecked { get; set; }
    /// <summary>False when there's nothing (left) to do for this row; "Select all" passes it by.</summary>
    bool CanTick { get; }
    /// <summary>The copy that stays when everything else is ticked: "Select all" never ticks it.</summary>
    bool IsKeeper => false;
}

/// <summary>"Select all" above a list of tick boxes: ticks or clears every row, and says how many are ticked.</summary>
public sealed partial class TickAll : ObservableObject
{
    private readonly IReadOnlyCollection<ITickRow> _rows;
    private bool _busy;

    /// <summary>The ticks changed; once for a whole "Select all", however long the list.</summary>
    public event Action? Changed;

    /// <summary>What "Select all" leaves out, if anything.</summary>
    public string Hint { get; }
    public bool HasHint => Hint.Length > 0;
    public bool IsVisible => _rows.Any(r => r.CanTick);
    /// <summary>Everything, nothing, or (null) some of it.</summary>
    public bool? State { get; private set; } = false;
    public string Count { get; private set; } = "";

    public TickAll(IReadOnlyCollection<ITickRow> rows, string hint = "")
    {
        _rows = rows;
        Hint = hint;
        Watch();
    }

    /// <summary>Follows the rows; call again after filling a list that started empty.</summary>
    public void Watch()
    {
        foreach (var r in _rows)
        {
            r.PropertyChanged -= OnRow;
            r.PropertyChanged += OnRow;
        }
        Refresh();
    }

    private void OnRow(object? sender, PropertyChangedEventArgs e)
    {
        if (!_busy && e.PropertyName is nameof(ITickRow.IsChecked) or nameof(ITickRow.CanTick)) Refresh();
    }

    /// <summary>Ticks everything, or clears the list when everything is ticked already.</summary>
    [RelayCommand] private void Toggle() => Set(State != true);

    public void Set(bool on)
    {
        _busy = true;
        try
        {
            foreach (var r in _rows) r.IsChecked = on && r.CanTick && !r.IsKeeper;
        }
        finally { _busy = false; }
        Refresh();
    }

    private void Refresh()
    {
        int ticked = 0, total = 0, left = 0;
        foreach (var r in _rows)
        {
            if (!r.CanTick) continue;
            total++;
            if (r.IsChecked) ticked++;
            else if (!r.IsKeeper) left++;
        }
        State = ticked == 0 ? false : left == 0 ? true : null;
        Count = F("{0:N0} of {1:N0} selected", ticked, total);
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(IsVisible));
        Changed?.Invoke();
    }
}
