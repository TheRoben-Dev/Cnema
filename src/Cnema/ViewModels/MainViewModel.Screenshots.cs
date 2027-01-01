using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using Cnema.Models;
using Cnema.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cnema.ViewModels;

/// <summary>One screenshot on the Screenshots page.</summary>
public sealed partial class ShotViewModel : ObservableObject
{
    private static readonly SemaphoreSlim Decoding = new(2, 2);

    public string Path { get; }
    public DateTime Taken { get; }
    /// <summary>The folder it's in, which is the game it was taken in; empty for the loose ones.</summary>
    public string Game { get; }
    public string Title => Game.Length > 0 ? Game : T("Screenshot");
    public string When => Taken.ToString("g", CultureInfo.CurrentCulture);
    [ObservableProperty] private Bitmap? _thumb;
    private int _shown;
    public long Size { get; }
    public DateTime ModifiedUtc { get; }

    private ShotViewModel(FileInfo file, string game) =>
        (Path, Taken, Game, Size, ModifiedUtc) = (file.FullName, file.LastWriteTime, game, file.Exists ? file.Length : 0, file.LastWriteTimeUtc);

    /// <summary>The picture at <paramref name="path"/>; its first folder under <paramref name="root"/> is the game.</summary>
    public static ShotViewModel Of(string root, string path)
    {
        var folder = System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(path)!);
        return new(new FileInfo(path), folder is "." or ".." || folder.StartsWith(".." + System.IO.Path.DirectorySeparatorChar) || System.IO.Path.IsPathRooted(folder)
            ? "" : folder.Split(System.IO.Path.DirectorySeparatorChar)[0]);
    }

    // ---------- Lightcone ----------
    /// <summary>The file as Lightcone's sent marks know it.</summary>
    public VideoEntry AsEntry() => new() { Path = Path, Size = Size, ModifiedUtc = ModifiedUtc };
    /// <summary>Where it is on its way to Lightcone; set by the main view model.</summary>
    public static Func<ShotViewModel, LightconeMark?>? InLightcone { get; set; }
    private LightconeMark? Lightcone => InLightcone?.Invoke(this);
    public bool IsSentToLightcone => Lightcone is { State: LightconeSendState.Sent };
    public bool IsGoingToLightcone => Lightcone is { State: LightconeSendState.Waiting or LightconeSendState.Sending };
    public bool IsLightconeFailed => Lightcone is { State: LightconeSendState.Failed };
    public string? LightconeText => Lightcone?.Text;
    public void RefreshLightcone()
    {
        OnPropertyChanged(nameof(IsSentToLightcone));
        OnPropertyChanged(nameof(IsGoingToLightcone));
        OnPropertyChanged(nameof(IsLightconeFailed));
        OnPropertyChanged(nameof(LightconeText));
    }

    /// <summary>Its card came into view.</summary>
    public async Task ShowThumbAsync()
    {
        _shown++;
        if (Thumb is not null) return;
        await Decoding.WaitAsync();
        try
        {
            // Scrolled past before its turn came: don't decode a picture nobody will see.
            if (_shown <= 0 || Thumb is not null) return;
            var bmp = await Task.Run(() =>
            {
                using var file = File.OpenRead(Path);
                return Bitmap.DecodeToWidth(file, 480);
            });
            if (_shown > 0 && Thumb is null) Thumb = bmp; else bmp.Dispose();
        }
        catch { /* deleted or half a file: the card keeps its icon */ }
        finally { Decoding.Release(); }
    }

    public void DropThumb()
    {
        if (--_shown > 0) return;
        _shown = 0;
        var old = Thumb;
        Thumb = null;
        old?.Dispose();
    }
}

/// <summary>A filter on the Screenshots page: everything, or one game.</summary>
public sealed partial class ShotGame : ObservableObject
{
    private readonly Action<ShotGame> _picked;
    /// <summary>Null for "All".</summary>
    public string? Game { get; }
    public string Label { get; }
    [ObservableProperty] private bool _isOn;

    public ShotGame(string? game, int count, bool on, Action<ShotGame> picked)
    {
        Game = game;
        Label = $"{(game is null ? T("All") : game.Length == 0 ? T("Other") : game)}  {count}";
        _isOn = on;
        _picked = picked;
    }

    [RelayCommand] private void Pick() => _picked(this);
}

/// <summary>The Screenshots page: every picture in the screenshots folder, by game, and a viewer.</summary>
public sealed partial class MainViewModel
{
    private List<ShotViewModel> _allShots = new();
    private string? _shotGame;
    private int _shotScan;

    [ObservableProperty] private bool _isShowingShots;
    /// <summary>Replaced as a whole, like the library's list: filled in place, the grid left a new picture's card blank.</summary>
    [ObservableProperty] private List<ShotViewModel> _shotItems = new();
    public ObservableCollection<ShotGame> ShotGames { get; } = new();
    public bool ShowShotGames => ShotGames.Count > 2;
    public bool ShowShotsNav => Features.Screenshots;
    public string ShotCountText => _allShots.Count == 0 ? "" : _allShots.Count.ToString(CultureInfo.CurrentCulture);
    public bool ShotsEmpty => _allShots.Count == 0;
    public string ShotsEmptyText => SettingsViewModel.HotkeyNeedsDesktop && !GlobalShortcutsPortal.Bound
        ? T("No screenshots yet. Set a key for “savefile --screenshot” in your system's keyboard settings, or use the button above.")
        : F("No screenshots yet. Press {0} while you play to take one.", Shots.KeyText);
    public string ShotsFolderText => Shots.ResolvedFolder;

    /// <summary>The picture that's open large, or null for the grid.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsViewingShot), nameof(ShotPosition))] private ShotViewModel? _openShot;
    [ObservableProperty] private Bitmap? _openShotImage;
    public bool IsViewingShot => OpenShot is not null;
    public string ShotPosition => OpenShot is { } s ? F("{0} of {1}", ShotItems.IndexOf(s) + 1, ShotItems.Count) : "";

    public static bool IsPicture(string path) =>
        System.IO.Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png";

    private static List<ShotViewModel> ScanShots(string root)
    {
        var list = new List<ShotViewModel>();
        if (!Directory.Exists(root)) return list;
        var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        foreach (var path in Directory.EnumerateFiles(root, "*", options))
        {
            // Hidden ones are being written right now.
            if (!IsPicture(path) || System.IO.Path.GetFileName(path).StartsWith('.') || BinService.IsBinPath(path)) continue;
            list.Add(ShotViewModel.Of(root, path));
        }
        return list.OrderByDescending(s => s.Taken).ToList();
    }

    private async Task RefreshShotsAsync()
    {
        if (!Features.Screenshots) return;
        var scan = ++_shotScan;
        try
        {
            var root = Shots.ResolvedFolder;
            var found = await Task.Run(() => ScanShots(root));
            if (scan != _shotScan) return;
            // The same pictures keep their cards, so nothing blinks.
            var known = _allShots.ToDictionary(s => s.Path);
            _allShots = found.Select(f => known.TryGetValue(f.Path, out var k) && k.ModifiedUtc == f.ModifiedUtc && k.Size == f.Size && k.Game == f.Game ? k : f).ToList();
            FilterShots();
        }
        catch (Exception ex) { Log.Warn($"Screenshots folder: {ex.Message}"); }
    }

    private void OnShotSaved(string path) => _ = RefreshShotsAsync();

    private void FilterShots()
    {
        if (_shotGame is not null && _allShots.All(s => s.Game != _shotGame)) _shotGame = null;
        var open = OpenShot;
        var wanted = _allShots.Where(s => _shotGame is null || s.Game == _shotGame).ToList();
        if (!wanted.SequenceEqual(ShotItems)) ShotItems = wanted;
        ShotGames.Clear();
        ShotGames.Add(new ShotGame(null, _allShots.Count, _shotGame is null, PickShotGame));
        foreach (var g in _allShots.GroupBy(s => s.Game).OrderBy(g => g.Key.Length == 0).ThenBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            ShotGames.Add(new ShotGame(g.Key, g.Count(), _shotGame == g.Key, PickShotGame));
        if (open is not null && !ShotItems.Contains(open)) CloseShot();
        foreach (var name in new[] { nameof(ShowShotGames), nameof(ShotCountText), nameof(ShotsEmpty), nameof(ShotsEmptyText), nameof(ShotsFolderText), nameof(ShotPosition) })
            OnPropertyChanged(name);
    }

    private void PickShotGame(ShotGame g)
    {
        _shotGame = g.Game;
        FilterShots();
    }

    [RelayCommand]
    private void OpenShots()
    {
        IsShowingShots = true;
        _ = RefreshShotsAsync();
    }

    [RelayCommand]
    private void CloseShots()
    {
        CloseShot();
        IsShowingShots = false;
    }

    [RelayCommand] private void CloseShot() => OpenShot = null;
    [RelayCommand] private void ViewShot(ShotViewModel? shot) => OpenShot = shot;
    [RelayCommand] private void NextShot() => StepShot(1);
    [RelayCommand] private void PreviousShot() => StepShot(-1);

    public void StepShot(int by)
    {
        if (OpenShot is not { } s || ShotItems.Count == 0) return;
        OpenShot = ShotItems[Math.Clamp(ShotItems.IndexOf(s) + by, 0, ShotItems.Count - 1)];
    }

    partial void OnOpenShotChanged(ShotViewModel? value)
    {
        RaiseOpenShotLightcone();
        _ = LoadShotAsync(value);
    }

    private async Task LoadShotAsync(ShotViewModel? shot)
    {
        Bitmap? bmp = null;
        if (shot is not null)
            try { bmp = await Task.Run(() => new Bitmap(shot.Path)); }
            catch (Exception ex) { Log.Warn($"Screenshot {shot.Path}: {ex.Message}"); }
        // Moved on while it was read.
        if (!ReferenceEquals(OpenShot, shot)) { bmp?.Dispose(); return; }
        var old = OpenShotImage;
        OpenShotImage = bmp; // the last one stayed up until now, so stepping through never flashes empty
        old?.Dispose();
    }

    /// <summary>Set by the window: puts a picture on the clipboard.</summary>
    public Func<string, Task>? CopyPicture { get; set; }

    [RelayCommand]
    private async Task CopyShotAsync(ShotViewModel? shot)
    {
        if ((shot ?? OpenShot) is not { } s || CopyPicture is null) return;
        try
        {
            await CopyPicture(s.Path);
            ShowToast(T("Screenshot copied"));
        }
        catch (Exception ex)
        {
            Log.Warn($"Copying a screenshot failed: {ex.Message}");
            ShowToast(T("Couldn't copy the screenshot."));
        }
    }

    [RelayCommand]
    private void RevealShot(ShotViewModel? shot)
    {
        if ((shot ?? OpenShot) is { } s) PlatformShell.Reveal(s.Path);
    }

    [RelayCommand]
    private void OpenShotsFolder()
    {
        try
        {
            Directory.CreateDirectory(Shots.ResolvedFolder);
            PlatformShell.OpenUrl(Shots.ResolvedFolder);
        }
        catch (Exception ex) { ShowToast(ex.Message); }
    }

    [RelayCommand]
    private async Task DeleteShotAsync(ShotViewModel? shot)
    {
        if ((shot ?? OpenShot) is not { } s) return;
        var at = ShotItems.IndexOf(s);
        var viewing = IsViewingShot;
        try
        {
            if (UseBin) _bin.Add(new VideoEntry { Path = s.Path });
            else await Task.Run(() => PlatformShell.MoveToTrash(s.Path));
        }
        catch (Exception ex)
        {
            Log.Warn($"Deleting a screenshot failed: {ex.Message}");
            ShowToast(F("Couldn't delete the screenshot: {0}", ex.Message));
            return;
        }
        _allShots.Remove(s);
        // In the viewer the next one takes its place.
        if (viewing) OpenShot = ShotItems.Where(x => x != s).ElementAtOrDefault(Math.Min(at, ShotItems.Count - 2));
        FilterShots();
        ShowToast(UseBin ? T("Screenshot moved to the bin. It's deleted for good in 24 hours.") : T("Screenshot moved to the Trash."));
    }

    [RelayCommand] private Task TakeShotNowAsync() => TakeScreenshotAsync();
}
