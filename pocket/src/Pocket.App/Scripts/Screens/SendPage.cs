using Godot;
using Pocket.App.Ui;
using Pocket.Core;
using Pocket.Core.Share;

namespace Pocket.App.Screens;

/// <summary>
/// "Send to a device": lists the devices on the local network that have LocalSend open, and hands
/// the clip or screenshot to the one you pick. Looking for devices only happens while this page is open.
/// </summary>
public partial class SendPage : CardPage
{
    private readonly IReadOnlyList<ClipItem> _items;
    private LocalSendDiscovery? _discovery;
    private Control? _first;
    private double _sinceAnnounce;
    private int _announces;
    private bool _dirty;
    private int _shown;

    public SendPage(IReadOnlyList<ClipItem> items) => _items = items;

    protected override float CardWidth => 700;

    protected override void Build()
    {
        if (_discovery == null)
        {
            _discovery = new LocalSendDiscovery(LocalSendDiscovery.DefaultAlias());
            _discovery.Changed += () => _dirty = true;  // from a worker thread: picked up in _Process
            _discovery.Start();
            _ = _discovery.ScanAsync();
        }
        var what = _items.Count == 1 ? _items[0].Display : Loc.F("{0} items", _items.Count);
        var col = MakeCard("Send to a device", what + "  ·  " + Fmt.Size(_items.Sum(i => i.Size)));
        var devices = _discovery.Devices;
        _shown = devices.Count;
        var rows = new List<Control>();
        var list = Column(6);
        foreach (var device in devices)
        {
            var d = device;
            var b = new ActionButton(d.Alias, () => Send(d), d.DeviceModel);
            list.AddChild(b);
            rows.Add(b);
        }
        if (devices.Count == 0)
        {
            col.AddChild(UiTheme.Label(
                _discovery.Problem == null
                    ? "Looking for devices… Open LocalSend on the other device, on the same Wi-Fi as this one."
                    : "This network doesn't let devices find each other. Try another Wi-Fi, or a phone hotspot.",
                UiTheme.FontSize - 1, _discovery.Problem == null ? UiTheme.Dim : UiTheme.Warn, wrap: true));
        }
        else if (devices.Count > 5)
        {
            var scroll = Scroller(list);
            scroll.CustomMinimumSize = new Vector2(0, 320);
            col.AddChild(scroll);
        }
        else
        {
            col.AddChild(list);
        }
        col.AddChild(new Control { CustomMinimumSize = new Vector2(0, 4) });
        var again = new ActionButton("Look again", () =>
        {
            _discovery?.Forget();
            _discovery?.Announce();
            _ = _discovery?.ScanAsync();
            _announces = 0;
            Rebuild();
            FocusDefault();
        }, "The other device asks before it takes anything. Works with the free LocalSend app on phones, tablets and computers.");
        col.AddChild(again);
        rows.Add(again);
        _first = rows[0];
        Focus.Column(rows);
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_discovery == null)
        {
            return;
        }
        // A few more hellos in the first seconds: multicast packets get lost on busy Wi-Fi.
        _sinceAnnounce += delta;
        if (_sinceAnnounce > 2.5 && _announces < 4)
        {
            _sinceAnnounce = 0;
            _announces++;
            _discovery.Announce();
        }
        if (_dirty && App.Top == this)
        {
            _dirty = false;
            // The first device to turn up takes the focus; after that the focus stays where it is.
            var focused = _shown > 0 && GetViewport().GuiGetFocusOwner() is Button b ? b.Text : null;
            Rebuild();
            var same = focused == null ? null : FindChildren("*", "Button", true, false).OfType<Button>().FirstOrDefault(x => x.Text == focused);
            if (same != null)
            {
                same.GrabFocus();
            }
            else
            {
                FocusDefault();
            }
        }
    }

    private void Send(LocalSendDevice device, string? pin = null)
    {
        var me = _discovery?.Info ?? new LocalSendInfo { Alias = LocalSendDiscovery.DefaultAlias(), Fingerprint = "savefile-pocket", Protocol = "http" };
        var files = _items.Select(i => i.Path).ToList();
        var items = _items;
        var app = App;
        if (app.Top == this)
        {
            app.Close(this);
        }
        app.Busy(Loc.F("Sending to {0}", device.Alias), async (progress, ct) =>
        {
            try
            {
                return await LocalSendSender.SendAsync(device, files, me, progress, ct, pin);
            }
            catch (LocalSendException e) when (e.PinNeeded)
            {
                AppLog.Info("localsend: " + e.Message);
                return -1;
            }
        }, sent =>
        {
            if (sent < 0)
            {
                app.Push(new TextEntryPage("PIN", "", typed =>
                {
                    if (typed.Trim().Length > 0)
                    {
                        new SendPage(items).Send(device, typed.Trim());
                    }
                }, pin == null ? "That device asks for its PIN. It's shown in LocalSend's settings there." : "That PIN wasn't right. Try again."));
                return;
            }
            AppLog.Info($"localsend: sent {sent} file(s) to {device.Alias}");
            Feedback.Play(Cue.Success);
            app.Toast(sent == 0 ? Loc.F("{0} has it already.", device.Alias) : Loc.F("Sent to {0}.", device.Alias));
        });
    }

    public override void _ExitTree()
    {
        _discovery?.Dispose();
        _discovery = null;
        base._ExitTree();
    }

    public override void FocusDefault() => _first?.GrabFocus();
}
