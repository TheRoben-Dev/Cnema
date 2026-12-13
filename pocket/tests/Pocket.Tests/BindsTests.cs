using Pocket.Core;

namespace Pocket.Tests;

public class BindsTests
{
    [Fact]
    public void KeyCombosParse()
    {
        var keys = Binds.ParseKeys("ctrl+shift+f9");
        Assert.NotNull(keys);
        Assert.Equal(3, keys!.Count);
        Assert.Contains(29, keys);   // KEY_LEFTCTRL
        Assert.Contains(42, keys);   // KEY_LEFTSHIFT
        Assert.Contains(67, keys);   // KEY_F9
        Assert.Equal("ctrl+shift+f9", Binds.FormatKeys(keys));
        Assert.Equal("Ctrl + Shift + F9", Binds.ShowKeys("ctrl+shift+f9"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ctrl+shift")]       // nothing but modifiers
    [InlineData("ctrl+nosuchkey")]
    public void BadKeyCombosAreRefused(string combo) => Assert.Null(Binds.ParseKeys(combo));

    [Fact]
    public void EitherCtrlKeyCounts()
    {
        Assert.Equal(Binds.NormalizeKey(Binds.KeyCodes["ctrl"]), Binds.NormalizeKey(97));  // KEY_RIGHTCTRL
        Assert.True(Binds.IsModifier(97));
        Assert.False(Binds.IsModifier(67));
    }

    [Fact]
    public void PadCombosParse()
    {
        var pad = Binds.ParsePad(["select", "r3"]);
        Assert.NotNull(pad);
        Assert.Equal(2, pad!.Count);
        Assert.Null(Binds.ParsePad(["select", "nosuchbutton"]));
        Assert.Null(Binds.ParsePad([]));
        foreach (var (name, code) in Binds.PadCodes)
        {
            Assert.False(string.IsNullOrEmpty(Binds.PadName(code)), name);
        }
    }

    [Fact]
    public void AComboFiresOnceWhenItsLastButtonGoesDown()
    {
        var t = new ComboTracker();
        var pad = Binds.ParsePad(["select", "r3"])!.ToList();
        t.Set("clip", [.. pad], exactModifiers: false);
        Assert.Empty(t.Feed(pad[0], true));
        Assert.Equal(["clip"], t.Feed(pad[1], true));
        // Held: a repeat of the same press doesn't fire again.
        Assert.Empty(t.Feed(pad[1], true));
        Assert.Empty(t.Feed(pad[1], false));
        Assert.Equal(["clip"], t.Feed(pad[1], true));
    }

    [Fact]
    public void ExtraModifiersMakeItADifferentKeyCombo()
    {
        var t = new ComboTracker();
        t.Set("shot", Binds.ParseKeys("ctrl+f8"), exactModifiers: true);
        Assert.Empty(t.Feed(29, true));
        Assert.Empty(t.Feed(42, true));           // Shift too: that's Ctrl+Shift+F8, not ours
        Assert.Empty(t.Feed(66, true));
        t.Clear();
        Assert.Empty(t.Feed(29, true));
        Assert.Equal(["shot"], t.Feed(66, true));
    }

    [Fact]
    public void TwoCombosCanShareAButton()
    {
        var t = new ComboTracker();
        var clip = Binds.ParsePad(["select", "r3"])!;
        var shot = Binds.ParsePad(["select", "l3"])!;
        t.Set("clip", clip, false);
        t.Set("shot", shot, false);
        var select = clip.Intersect(shot).Single();
        t.Feed(select, true);
        Assert.Equal(["shot"], t.Feed(shot.Single(c => c != select), true));
        Assert.Equal(["clip"], t.Feed(clip.Single(c => c != select), true));
    }

    [Fact]
    public void BackButtonsAreReadFromADeckReport()
    {
        var r = new byte[64];
        r[0] = 1; r[2] = 9;
        Assert.Equal(0, BackButtons.Read(BackButtons.Kind.Deck, r));
        r[13] = 0x02;
        Assert.Equal(BackButtons.L4, BackButtons.Read(BackButtons.Kind.Deck, r));
        r[13] = 0x06; r[9] = 0x80; r[10] = 0x01;
        Assert.Equal(BackButtons.L4 | BackButtons.R4 | BackButtons.L5 | BackButtons.R5, BackButtons.Read(BackButtons.Kind.Deck, r));
        // Other buttons in the same bytes don't count, and other reports are skipped.
        r[13] = 0x01; r[9] = 0x7f; r[10] = 0x40;
        Assert.Equal(0, BackButtons.Read(BackButtons.Kind.Deck, r));
        r[2] = 4;
        Assert.Equal(-1, BackButtons.Read(BackButtons.Kind.Deck, r));
        Assert.Equal(-1, BackButtons.Read(BackButtons.Kind.Deck, new byte[8]));
    }

    [Fact]
    public void BackButtonsAreReadFromAnEdgeReport()
    {
        var usb = new byte[64];
        usb[0] = 0x01; usb[10] = 0xC0;
        Assert.Equal(BackButtons.L4 | BackButtons.R4, BackButtons.Read(BackButtons.Kind.Edge, usb));
        var bt = new byte[78];
        bt[0] = 0x31; bt[11] = 0x10;
        Assert.Equal(BackButtons.L5, BackButtons.Read(BackButtons.Kind.Edge, bt));
        Assert.Equal(-1, BackButtons.Read(BackButtons.Kind.Edge, new byte[] { 0x02, 0, 0 }));
    }

    [Fact]
    public void HidrawDevicesAreRecognised()
    {
        var d = HidrawDevice.Parse("hidraw3", "DRIVER=hid-steam\nHID_ID=0003:000028DE:00001205\nHID_NAME=Valve Software Steam Deck Controller\nHID_PHYS=usb\n");
        Assert.NotNull(d);
        Assert.Equal("/dev/hidraw3", d!.Path);
        Assert.Equal(BackButtons.Kind.Deck, d.Kind);
        Assert.Equal("Valve Software Steam Deck Controller", d.Name);
        Assert.Equal(BackButtons.Kind.None, HidrawDevice.Parse("hidraw0", "HID_ID=0003:00000B05:00001ABE\nHID_NAME=ASUS\n")!.Kind);
        Assert.Null(HidrawDevice.Parse("hidraw0", "HID_NAME=x\n"));
    }

    [Fact]
    public void ABackButtonCanBeABindOnItsOwn()
    {
        Assert.True(Binds.IsBackButton("l4"));
        Assert.True(Binds.IsBackButton("pl"));
        Assert.False(Binds.IsBackButton("a"));
        // Older kernels' codes for the Deck's back buttons land on the same names.
        Assert.Equal("l4", Binds.PadName(Binds.NormalizePad(0x2c0)));
        Assert.Equal("r5", Binds.PadName(Binds.NormalizePad(0x2c3)));
        Assert.Equal("r4", Binds.PadName(Binds.NormalizePad(0x2c4)));
        Assert.Equal("l5", Binds.PadName(Binds.NormalizePad(0x2c7)));
        // A button without a name of ours keeps its code, and can still be a bind.
        Assert.Equal("x2c8", Binds.PadName(0x2c8));
        Assert.Equal([0x2c8], Binds.ParsePad(["x2c8"])!);
        Assert.True(Binds.IsBackButton("x2c8"));
        Assert.True(Binds.IsBackButton("x132"));  // an 8BitDo Ultimate paddle
        Assert.True(Binds.IsBackButton("x135"));
        Assert.Equal([0x132], Binds.ParsePad(["x132"])!);
        Assert.Null(Binds.ParsePad(["x999"]));
        var t = new ComboTracker();
        t.Set("shot", Binds.ParsePad(["l4"]), exactModifiers: false);
        Assert.Equal(["shot"], t.Feed(Binds.PadCodes["l4"], true));
        // The same press arriving from a second source doesn't fire twice.
        Assert.Empty(t.Feed(Binds.PadCodes["l4"], true));
        Assert.True(Binds.IsSpareKey(Binds.KeyCodes["f14"]));
        Assert.False(Binds.IsSpareKey(Binds.KeyCodes["f9"]));
        Assert.NotNull(Binds.ParseKeys("f14"));
    }

    [Fact]
    public void PaddlesAreReadFromOtherControllers()
    {
        Assert.Equal(BackButtons.Kind.EightBitDo, BackButtons.Of(0x2DC8, 0x6012));
        Assert.Equal(BackButtons.Kind.EightBitDo, BackButtons.Of(0x2DC8, 0x202F));
        Assert.Equal(BackButtons.Kind.None, BackButtons.Of(0x2DC8, 0x3106));  // Xbox mode: paddles aren't in its reports
        var r = new byte[34];
        r[0] = 0x04; r[8] = 0x24; r[10] = 0x01;
        Assert.Equal(BackButtons.PL | BackButtons.PR | BackButtons.L4, BackButtons.Read(BackButtons.Kind.EightBitDo, r));
        r[8] = 0x01;  // A
        r[10] = 0;
        Assert.Equal(0, BackButtons.Read(BackButtons.Kind.EightBitDo, r));
        Assert.Equal(-1, BackButtons.Read(BackButtons.Kind.EightBitDo, new byte[9]));
        var c = new byte[12];
        c[1] = 0x24;
        Assert.Equal(BackButtons.L4 | BackButtons.R4, BackButtons.Read(BackButtons.Kind.EightBitDo2C, c));
        var sc = new byte[64];
        sc[0] = 1; sc[2] = 1; sc[9] = 0x80; sc[10] = 0x01;
        Assert.Equal(BackButtons.L4 | BackButtons.R4, BackButtons.Read(BackButtons.Kind.SteamController, sc));
        var sc2 = new byte[54];
        sc2[2] = 0x80; sc2[3] = 0x01; sc2[4] = 0x06;
        Assert.Equal(BackButtons.L4 | BackButtons.R4 | BackButtons.L5 | BackButtons.R5, BackButtons.Read(BackButtons.Kind.SteamController2, sc2));
        Assert.True(BackButtons.NeedsSteam(BackButtons.Kind.Deck));
        Assert.False(BackButtons.NeedsSteam(BackButtons.Kind.EightBitDo));
    }

    [Fact]
    public void AHandheldsMadeUpControllerIsTriedAsADeck()
    {
        // InputPlumber on SteamOS hands Steam a controller with the handheld's own ids that speaks the Deck's reports.
        var ally = HidrawDevice.Parse("hidraw5", "HID_ID=0003:00000B05:00001ABE\nHID_NAME=ASUS ROG Ally Controller\n")!;
        Assert.Equal(BackButtons.Kind.None, ally.Kind);
        ally = ally with { Virtual = true };
        Assert.Equal(BackButtons.Kind.Deck, ally.Kind);
        Assert.False(ally.NeedsSteam);
        Assert.True(HidrawDevice.Parse("hidraw3", "HID_ID=0003:000028DE:00001205\n")!.NeedsSteam);
    }

    [Fact]
    public void RumbleStructsAreLaidOutAsTheKernelExpects()
    {
        var e = Rumble.Effect(110, 0x5000, 0x9000);
        Assert.Equal(48, e.Length);
        Assert.Equal(0x50, BitConverter.ToUInt16(e, 0));
        Assert.Equal(-1, BitConverter.ToInt16(e, 2));
        Assert.Equal(110, BitConverter.ToUInt16(e, 10));
        Assert.Equal(0x5000, BitConverter.ToUInt16(e, 16));
        Assert.Equal(0x9000, BitConverter.ToUInt16(e, 18));
        var ev = Rumble.PlayEvent(3, 1);
        Assert.Equal(24, ev.Length);
        Assert.Equal(0x15, BitConverter.ToUInt16(ev, 16));
        Assert.Equal(3, BitConverter.ToInt16(ev, 18));
        Assert.Equal(1, BitConverter.ToInt32(ev, 20));
        var pads = InputDevice.Parse("N: Name=\"Pad\"\nH: Handlers=event5 js0\nB: KEY=7cdb000000000000 0 0 0 0\nB: FF=107030000 0\n\nN: Name=\"Quiet\"\nH: Handlers=event6\nB: KEY=7cdb000000000000 0 0 0 0\n");
        Assert.True(pads[0].CanRumble);
        Assert.False(pads[1].CanRumble);
    }
}
