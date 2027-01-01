using System.ComponentModel;
using Cnema.ViewModels;
using Xunit;

namespace Cnema.Tests;

public class TickAllTests
{
    private sealed class Row : ITickRow
    {
        private bool _on;
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool IsChecked { get => _on; set { if (_on == value) return; _on = value; PropertyChanged?.Invoke(this, new(nameof(IsChecked))); } }
        public bool CanTick { get; init; } = true;
        public bool IsKeeper { get; init; }
    }

    [Fact]
    public void TicksEverythingThenClearsIt()
    {
        var rows = Enumerable.Range(0, 400).Select(i => new Row { IsChecked = i < 38 }).ToList();
        var all = new TickAll(rows);
        var changes = 0;
        all.Changed += () => changes++;
        Assert.Null(all.State);

        all.ToggleCommand.Execute(null);   // some ticked: the rest joins in
        Assert.All(rows, r => Assert.True(r.IsChecked));
        Assert.True(all.State);
        Assert.Equal(1, changes);

        all.ToggleCommand.Execute(null);
        Assert.All(rows, r => Assert.False(r.IsChecked));
        Assert.False(all.State);

        rows[7].IsChecked = true;
        Assert.Null(all.State);
    }

    [Fact]
    public void LeavesRowsThatCantBeTicked()
    {
        var rows = new List<Row> { new(), new() { CanTick = false }, new() };
        var all = new TickAll(rows);
        all.ToggleCommand.Execute(null);
        Assert.Equal(new[] { true, false, true }, rows.Select(r => r.IsChecked));
        Assert.True(all.State);
    }

    [Fact]
    public void NeverTicksTheLastCopy()
    {
        // The kept one was ticked by hand and its copy wasn't: selecting all must not take both.
        var rows = new List<Row> { new() { IsKeeper = true, IsChecked = true }, new() };
        var all = new TickAll(rows);
        all.ToggleCommand.Execute(null);
        Assert.Equal(new[] { false, true }, rows.Select(r => r.IsChecked));
        Assert.True(all.State);
    }
}
