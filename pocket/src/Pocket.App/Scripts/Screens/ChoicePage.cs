using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>A small menu or a question with several answers; the first option is focused.</summary>
public partial class ChoicePage : CardPage
{
    private readonly string _title;
    private readonly string? _message;
    private readonly (string Label, Action Action)[] _options;
    private Button? _first;

    /// <summary>Which option to focus (defaults to the first).</summary>
    public int Start { get; init; }

    public ChoicePage(string title, params (string Label, Action Action)[] options) : this(title, null, options)
    {
    }

    public ChoicePage(string title, string? message, (string Label, Action Action)[] options)
    {
        _title = title;
        _message = message;
        _options = options;
    }

    protected override void Build()
    {
        var col = MakeCard(_title, _message);
        var list = Column(8);
        var buttons = new List<Control>();
        foreach (var (label, action) in _options)
        {
            var a = action;
            var b = new ActionButton(label, () =>
            {
                App.Close(this);
                a();
            });
            list.AddChild(b);
            buttons.Add(b);
        }
        if (_options.Length > 7)
        {
            var scroll = Scroller(list);
            scroll.CustomMinimumSize = new Vector2(0, 430);
            col.AddChild(scroll);
        }
        else
        {
            col.AddChild(list);
        }
        _first = buttons.ElementAtOrDefault(Math.Clamp(Start, 0, Math.Max(0, buttons.Count - 1))) as Button;
        Focus.Column(buttons);
    }

    public override void FocusDefault() => _first?.GrabFocus();
}
