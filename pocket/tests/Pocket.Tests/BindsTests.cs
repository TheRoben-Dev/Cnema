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
}
