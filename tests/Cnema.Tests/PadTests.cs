using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Cnema.Services;
using Cnema.ViewModels;
using Xunit;

namespace Cnema.Tests;

public class PadBindsTests
{
    [Fact]
    public void CombosParseAndReadWell()
    {
        Assert.Equal(2, PadBinds.ParsePad(new[] { "select", "r3" })!.Count);
        Assert.Null(PadBinds.ParsePad(new[] { "select", "nosuchbutton" }));
        Assert.Null(PadBinds.ParsePad(Array.Empty<string>()));
        foreach (var (name, code) in PadBinds.PadCodes) Assert.Equal(name, PadBinds.PadName(code));
        Assert.Equal("Select + R3", PadBinds.Show(new[] { "select", "r3" }));
        Assert.True(PadBinds.Same(new[] { "r3", "select" }, new[] { "select", "r3" }));
        Assert.False(PadBinds.Same(Array.Empty<string>(), Array.Empty<string>()));
    }

    [Fact]
    public void AComboFiresOnceAndTwoCanShareAButton()
    {
        var t = new PadCombos();
        var (select, l3, r3) = (PadBinds.PadCodes["select"], PadBinds.PadCodes["l3"], PadBinds.PadCodes["r3"]);
        t.Set("clip", PadBinds.ParsePad(ControllerSettings.DefaultClip));
        t.Set("shot", PadBinds.ParsePad(ControllerSettings.DefaultShot));
        Assert.Empty(t.Feed(select, true));
        Assert.Equal(new[] { "clip" }, t.Feed(r3, true));
        Assert.Empty(t.Feed(r3, true));
        Assert.Empty(t.Feed(r3, false));
        Assert.Equal(new[] { "clip" }, t.Feed(r3, true));
        Assert.Equal(new[] { "shot" }, t.Feed(l3, true));
    }

    [Fact]
    public void BackAndUnknownButtonsWorkOnTheirOwn()
    {
        foreach (var b in new[] { "l4", "pr", "x132", "x2c8", "x240", "x2e0" }) Assert.True(PadBinds.IsBackButton(b), b);
        Assert.False(PadBinds.IsBackButton("a"));
        Assert.True(PadBinds.UsesBackButtons(new[] { "l4" }));
        Assert.False(PadBinds.UsesBackButtons(new[] { "select", "r3" }));
        // Every code SDL's buttons are turned into can be stored and read back.
        foreach (var code in SdlPads.ButtonCodes.Append(SdlPads.Numbered).Append(SdlPads.Numbered + 63))
            Assert.Equal(new[] { code }, PadBinds.ParsePad(new[] { PadBinds.PadName(code)! })!);
        Assert.Equal(SdlPads.ButtonCodes.Length, SdlPads.ButtonCodes.Distinct().Count());
    }

    [Fact]
    public void BackButtonsAreReadFromADeckReport()
    {
        var r = new byte[64];
        (r[0], r[2], r[13]) = (1, 9, 0x02);
        Assert.Equal(BackButtons.L4, BackButtons.Read(BackButtons.Kind.Deck, r));
        (r[13], r[9], r[10]) = (0x06, 0x80, 0x01);
        Assert.Equal(BackButtons.L4 | BackButtons.R4 | BackButtons.L5 | BackButtons.R5, BackButtons.Read(BackButtons.Kind.Deck, r));
        r[2] = 4;
        Assert.Equal(-1, BackButtons.Read(BackButtons.Kind.Deck, r));
    }

    [Fact]
    public void OnlyGamepadsAreListenedTo()
    {
        const string devices = """
            I: Bus=0003 Vendor=045e Product=028e Version=0110
            N: Name="Microsoft X-Box 360 pad"
            H: Handlers=event5 js0
            B: EV=20000b
            B: KEY=7cdb000000000000 0 0 0 0
            B: FF=107030000 0

            I: Bus=0011 Vendor=0001 Product=0001 Version=ab41
            N: Name="AT Translated Set 2 keyboard"
            H: Handlers=sysrq kbd event0 leds
            B: EV=120013
            B: KEY=402000000 3803078f800d001 feffffdfffefffff fffffffffffffffe

            """;
        var found = Assert.Single(InputDevice.Parse(devices.ReplaceLineEndings("\n")));
        Assert.Equal("/dev/input/event5", found.EventPath);
        Assert.True(found.CanRumble);
    }
}

/// <summary>The SDL side (macOS and Windows) with a controller SDL makes up itself.</summary>
public class SdlPadsTests
{
    [StructLayout(LayoutKind.Sequential)]
    private struct VirtualDesc
    {
        public uint Version;
        public ushort Type, Padding, Vendor, Product, Axes, Buttons, Balls, Hats, Touchpads, Sensors, Padding2, Padding3;
        public uint ButtonMask, AxisMask;
        public IntPtr Name, TouchpadList, SensorList, UserData, Update, SetPlayerIndex, Rumble, RumbleTriggers, SetLed, SendEffect, SetSensors, Cleanup;
    }

    [DllImport("SDL3")] private static extern uint SDL_AttachVirtualJoystick(ref VirtualDesc desc);
    [DllImport("SDL3")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_DetachVirtualJoystick(uint id);
    [DllImport("SDL3")] private static extern IntPtr SDL_GetJoystickFromID(uint id);
    [DllImport("SDL3")] [return: MarshalAs(UnmanagedType.I1)] private static extern bool SDL_SetJoystickVirtualButton(IntPtr joystick, int button, [MarshalAs(UnmanagedType.I1)] bool down);

    private static readonly ConcurrentQueue<(ushort Low, ushort High)> Rumbles = new();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate byte RumbleCall(IntPtr user, ushort low, ushort high);
    private static readonly RumbleCall OnRumble = (_, low, high) =>
    {
        Rumbles.Enqueue((low, high));
        return 1;
    };

    private static async Task WaitFor(Func<bool> done, string what)
    {
        for (var i = 0; i < 100 && !done(); i++) await Task.Delay(50);
        Assert.True(done(), what);
    }

    [Fact]
    public async Task HearsButtonsPaddlesAndRumbles()
    {
        var heard = new ConcurrentQueue<(string? Name, bool Down)>();
        using var pads = new SdlPads((code, down) => heard.Enqueue((PadBinds.PadName(code), down)));
        await WaitFor(() => pads.Ready || pads.Problem is not null, "started");
        Assert.Null(pads.Problem);
        var before = pads.Pads;

        uint Attach()
        {
            // An Xbox-like pad: 26 gamepad buttons in SDL's own order, the paddles among them.
            var d = new VirtualDesc
            {
                Version = (uint)Marshal.SizeOf<VirtualDesc>(), Type = 1, Axes = 6, Buttons = 26, ButtonMask = (1u << 26) - 1, AxisMask = 0x3f,
                Name = Marshal.StringToCoTaskMemUTF8("Made-up pad"),
                Rumble = Marshal.GetFunctionPointerForDelegate(OnRumble),
            };
            return SDL_AttachVirtualJoystick(ref d);
        }
        uint id = 0;
        await WaitFor(() => id != 0 || (id = Attach()) != 0, "attach");
        await WaitFor(() => pads.Pads == before + 1, "found");
        var joystick = SDL_GetJoystickFromID(id);

        async Task Press(int button, string name)
        {
            SDL_SetJoystickVirtualButton(joystick, button, true);
            await WaitFor(() => heard.Contains((name, true)), name + " down");
            SDL_SetJoystickVirtualButton(joystick, button, false);
            await WaitFor(() => heard.Contains((name, false)), name + " up");
        }
        await Press(4, "select");
        await Press(8, "r3");
        await Press(16, "r4"); // right paddle 1
        await Press(17, "l4");

        pads.Rumble(2);
        await WaitFor(() => Rumbles.Count(r => r.High > 0) >= 2, "two pulses");

        // A pad that goes away lets go of what was held.
        SDL_SetJoystickVirtualButton(joystick, 0, true);
        await WaitFor(() => heard.Contains(("a", true)), "a down");
        SDL_DetachVirtualJoystick(id);
        await WaitFor(() => heard.Contains(("a", false)) && pads.Pads == before, "gone");
    }
}

public class ControlSettingsTests
{
    private static AppSettings Saved(Action<SettingsViewModel>? change, out string? problem)
    {
        var vm = new SettingsViewModel(new AppSettings());
        change?.Invoke(vm);
        var to = new AppSettings();
        problem = vm.WriteTo(to);
        vm.StopControls();
        return to;
    }

    [Fact]
    public void SwitchesSurviveASave()
    {
        var s = Saved(vm => { vm.FeatureKeyboardBrowse = false; vm.ShotKey = "F13"; vm.ShotCtrl = vm.ShotShift = false; }, out var problem);
        Assert.Null(problem);
        Assert.False(s.Features.KeyboardBrowse);
        Assert.True(s.Features.Screenshots);
        Assert.False(s.Features.Controller);
        Assert.Equal("F13", s.Screenshots.Key);
        Assert.Equal("", s.Screenshots.Folder);
        Assert.Equal(ControllerSettings.DefaultClip, s.Controller.Clip);
    }

    [Fact]
    public void ClashesAreRefused()
    {
        Saved(vm => { vm.ShotKey = "G"; vm.ShotCtrl = vm.ShotShift = false; }, out var plain);
        Assert.NotNull(plain);
        Saved(vm =>
        {
            vm.ClipEnabled = true;
            (vm.ShotCtrl, vm.ShotAlt, vm.ShotShift, vm.ShotMeta, vm.ShotKey) = (vm.HotkeyCtrl, vm.HotkeyAlt, vm.HotkeyShift, vm.HotkeyMeta, vm.HotkeyKey);
        }, out var same);
        Assert.NotNull(same);
    }

    private sealed class NoPads : IPadBackend
    {
        public int Pads => 1;
        public int BackButtonDevices => 0;
        public bool WantBackButtons { get; set; }
        public string? Problem => null;
        public void Rumble(int pulses) { }
        public void Dispose() { }
    }

    [Fact]
    public async Task PickingACombo()
    {
        PadHub.BackendForTests = _ => new NoPads();
        try
        {
            var vm = new SettingsViewModel(new AppSettings());
            async Task Pick(params string[] buttons)
            {
                vm.PickComboCommand.Execute("clip");
                Assert.True(PadHub.Picking);
                await Task.Delay(300); // what was already held doesn't count
                foreach (var b in buttons) vm.Picked(PadBinds.PadCodes[b], true);
                foreach (var b in buttons) vm.Picked(PadBinds.PadCodes[b], false);
                vm.FinishPick();
                Assert.False(PadHub.Picking);
            }
            await Pick("y", "l1");
            Assert.Equal("L1 + Y", vm.ClipComboText);
            await Pick("a"); // one ordinary button would go off all the time
            Assert.Equal("L1 + Y", vm.ClipComboText);
            Assert.True(vm.HasPadHint);
            await Pick("l4");
            Assert.Equal("L4", vm.ClipComboText);
            await Pick("b"); // never mind
            Assert.Equal("L4", vm.ClipComboText);
            vm.PickComboCommand.Execute("shot");
            Assert.True(vm.CancelPick());
            Assert.Equal(0, PadHub.Pads); // nobody listens any more
        }
        finally { PadHub.BackendForTests = null; }
    }

    [Fact]
    public void EveryHotkeyNameIsOffered()
    {
        Assert.Contains("F20", GlobalHotkey.Keys);
        Assert.Equal(GlobalHotkey.Keys.Count, GlobalHotkey.Keys.Distinct().Count());
    }

    [Theory]
    [InlineData("--screenshot", RemoteAction.Screenshot)]
    [InlineData("--save-clip", RemoteAction.SaveClip)]
    public void CommandLineActions(string arg, RemoteAction expected) => Assert.Equal(expected, SingleInstance.ParseAction(new[] { arg }));
}
