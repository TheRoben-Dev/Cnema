using Godot;
using Pocket.App.Ui;

namespace Pocket.App.Screens;

/// <summary>Yes/No for steps that change or remove files. "Cancel" is focused first.</summary>
public partial class ConfirmPage : CardPage
{
    private readonly string _message;
    private readonly string _yes;
    private readonly Action _onYes;
    private Button? _no;

    public ConfirmPage(string message, string yes, Action onYes)
    {
        _message = message;
        _yes = yes;
        _onYes = onYes;
    }

    protected override void Build()
    {
        var col = MakeCard();
        col.AddChild(UiTheme.Label(_message, wrap: true));
        col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 8) });
        var yes = new ActionButton(_yes, () =>
        {
            App.Close(this);
            _onYes();
        });
        _no = new ActionButton("Cancel", () => App.Close(this));
        col.AddChild(_no);
        col.AddChild(yes);
        Focus.Column([_no, yes]);
    }

    public override void FocusDefault() => _no?.GrabFocus();
}
