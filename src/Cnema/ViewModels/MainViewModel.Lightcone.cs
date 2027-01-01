using System.Text.RegularExpressions;
using Avalonia.Threading;
using Cnema.Models;
using Cnema.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cnema.ViewModels;

// Send to Lightcone: clips and screenshots to your own Lightcone server, in the background.
public sealed partial class MainViewModel
{
    private readonly LightconeService _lightcone = new();
    private LightconeViewModel? _lightconeView;
    public LightconeViewModel Lightcone => _lightconeView ??= new LightconeViewModel(_lightcone);

    public bool ShowLightcone => Features.Lightcone;
    public bool ShowLightconeButton => Features.Lightcone && Lightcone.HasSends;
    /// <summary>New clips go by themselves (once there is a server to send them to).</summary>
    private bool SendsNewClips => Features.Lightcone && Features.LightconeAuto && _lightcone.Connection is { SignedOut: false };

    /// <summary>Screenshots can be sent: hidden once the server has said it only takes videos.</summary>
    public bool ShowLightconeShots => Features.Lightcone && (!_lightcone.IsConnected || _lightcone.Connection?.Screenshots != false);

    /// <summary>The clip or screenshot the "saved" message can send with its button; null when it has none.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(ToastCanSend))] private string? _toastSendPath;
    public bool ToastCanSend => ToastSendPath is not null;

    private void HookLightcone()
    {
        VideoItemViewModel.InLightcone = MarkOf;
        ShotViewModel.InLightcone = s => MarkOf(s.AsEntry());
        _lightcone.DetailsFor = (send, ct) => Dispatcher.UIThread.InvokeAsync(() => LightconeDetailsAsync(send, ct));
        _lightcone.Changed += s =>
        {
            lock (_lightconeDirty)
            {
                _lightconeDirty.Add(s);
                if (_lightconeDirty.Count > 1) return; // a refresh is on its way already
            }
            Dispatcher.UIThread.Post(RefreshLightconeSends, DispatcherPriority.Background);
        };
        _lightcone.ListChanged += () => Dispatcher.UIThread.Post(() =>
        {
            SyncLightcone();
        });
        Player.CanSend = () => EnsureLightcone();
        Player.AskPost = item => AskPostAsync(new[] { RowOf(item, plain: true) }, false);
        Player.SendWhole = item => SendToLightconeAsync(item);
        Player.NewSendFile = (item, ext) => _lightcone.NewEditFile(TitleFor(item.Entry) ?? Path.GetFileNameWithoutExtension(item.Entry.Path), ext);
        Player.DropSendFile = _lightcone.DropEditFile;
        Player.SendEdit = (item, file, post) => Dispatcher.UIThread.Post(() =>
        {
            CountLightcone(1);
            _lightcone.SendEdit(item.Entry, file, item.Title, post.First.Title, post.First.Caption, post.IsPrivate);
        });
    }

    /// <summary>Follows the Settings switch: starts what's waiting, or holds it.</summary>
    private void ApplyLightcone()
    {
        Player.ShowLightcone = Features.Lightcone;
        if (_lightcone.Enabled != Features.Lightcone)
        {
            _lightcone.Enabled = Features.Lightcone;
            if (Features.Lightcone && _lightcone.IsConnected) _ = AskWhatItCanAsync();
        }
        SyncLightcone();
    }

    /// <summary>Asks the server whether it takes screenshots and private posts; the service remembers the answer.</summary>
    private async Task AskWhatItCanAsync()
    {
        try { await _lightcone.CheckAsync(); }
        catch (Exception ex) when (ex is LightconeService.RefusedException or LightconeService.RetryException) { Log.Info($"Lightcone: {ex.Message}"); }
    }

    private void SyncLightcone()
    {
        LightconePost?.RefreshServer();
        Lightcone.Sync();
        OnPropertyChanged(nameof(ShowLightconeButton));
        OnPropertyChanged(nameof(ShowLightconeShots));
        foreach (var v in _items.Values) v.RefreshLightcone();
        foreach (var v in _allShots) v.RefreshLightcone();
        RaiseOpenShotLightcone();
    }

    private readonly HashSet<LightconeSend> _lightconeDirty = new();
    private int _lightconeGoing;
    private bool _lightconeShots; // a screenshot is among them

    private void CountLightcone(int added, bool shot = false)
    {
        if (!_lightcone.Sends.Any(s => s.IsPending)) (_lightconeGoing, _lightconeShots) = (0, false);
        _lightconeGoing += added;
        _lightconeShots |= shot;
    }

    private void RefreshLightconeSends()
    {
        List<LightconeSend> changed;
        lock (_lightconeDirty) { changed = _lightconeDirty.ToList(); _lightconeDirty.Clear(); }
        foreach (var s in changed)
        {
            var row = Lightcone.Sends.FirstOrDefault(r => r.Send == s);
            row?.Refresh();
            if (!s.IsEdit && _items.TryGetValue(s.FilePath, out var item)) item.RefreshLightcone();
            if (s.IsPicture && _allShots.FirstOrDefault(x => x.Path == s.FilePath) is { } shot)
            {
                shot.RefreshLightcone();
                if (shot == OpenShot) RaiseOpenShotLightcone();
            }
            if (row is null) continue;
            if (s.State == LightconeSendState.Failed) Say(F("Couldn't send “{0}” to Lightcone: {1}", s.Name, s.Note));
            else if (s.State == LightconeSendState.Sent && !_lightcone.Sends.Any(x => x.IsPending))
            {
                Say(_lightconeGoing > 1 ? F(_lightconeShots ? "{0} posts are in Lightcone now." : "{0} clips are in Lightcone now.", _lightconeGoing) : F("“{0}” is in Lightcone now.", s.Name));
                _lightconeGoing = 0;
            }
        }
        Lightcone.RefreshButton();
    }

    /// <summary>A message where the person is looking: over the video, or in the library.</summary>
    private void Say(string text)
    {
        if (IsPlayerOpen || IsMiniPlayerOpen) Player.ShowToast(text);
        else ShowToast(text);
    }

    private LightconeMark? MarkOf(VideoEntry e)
    {
        if (!Features.Lightcone) return null;
        if (_lightcone.SendOf(e.Path) is { } s)
            return new LightconeMark(s.State, s.State switch
            {
                LightconeSendState.Failed => T("Not sent to Lightcone: ") + s.Note,
                LightconeSendState.Sending => F("Sending to Lightcone, {0:0}%", s.Size > 0 ? 100.0 * s.Offset / s.Size : 0),
                _ => T("Waiting to be sent to Lightcone"),
            });
        return _lightcone.IsSent(e) ? new LightconeMark(LightconeSendState.Sent, _lightcone.SentAs(e) is { Private: true } ? T("In Lightcone, only for you") : T("In Lightcone")) : null;
    }

    // ---------- sending ----------

    /// <summary>True when there's a server to send to; otherwise Settings opens where it's set up.</summary>
    private bool EnsureLightcone()
    {
        if (!Features.Lightcone) return false;
        if (_lightcone.IsConnected) return true;
        OpenLightconeSettings();
        return false;
    }

    [RelayCommand]
    private void OpenLightconeSettings()
    {
        if (SettingsEditor is null) OpenSettings();
        if (SettingsEditor is { } editor) editor.Page = SettingsViewModel.LightconePage;
    }

    [RelayCommand]
    private async Task SendToLightconeAsync(VideoItemViewModel? item)
    {
        if (item is not null) await SendManyAsync(new[] { item });
    }

    [RelayCommand]
    private async Task BulkSendToLightconeAsync()
    {
        var chosen = Selection.OrderBy(v => v.Entry.ModifiedUtc).ToList();
        if (chosen.Count > 0 && await SendManyAsync(chosen)) IsSelecting = false;
    }

    [RelayCommand] private Task SendPlayingToLightconeAsync() => SendToLightconeAsync(Player.Current);

    [RelayCommand]
    private async Task SendToastClipAsync()
    {
        if (ToastSendPath is not { } path) return;
        Toast = null;
        ToastSendPath = null;
        await SendFileToLightconeAsync(path);
    }

    /// <summary>From a "Clip saved" or "Screenshot saved" message: the library may still be reading the file in.</summary>
    private async Task SendFileToLightconeAsync(string path)
    {
        if (!Features.Lightcone) return;
        if (!File.Exists(path)) { ShowToast(F("Can't find {0}", Path.GetFileName(path))); return; }
        WindowWanted?.Invoke();
        if (LightconeService.IsPicture(path)) { await SendShotAsync(ShotAt(path)); return; }
        await SendToLightconeAsync(await FindOrMakeItemAsync(path));
    }

    private async Task<bool> SendManyAsync(IReadOnlyList<VideoItemViewModel> items)
    {
        if (!EnsureLightcone()) return false;
        var rows = items.Select(v => RowOf(v)).ToList();
        // Posting something again starts on what it is now, so a private post never goes public by itself.
        if (await AskPostAsync(rows, items.Any(v => _lightcone.SentAs(v.Entry) is { Private: true })) is not { } post) return false;
        CountLightcone(0);
        var sent = 0;
        for (var i = 0; i < items.Count; i++)
            if (_lightcone.Send(items[i].Entry, items[i].Title, rows[i].Title, caption: rows[i].Caption, isPrivate: post.IsPrivate) is not null) { sent++; _lightconeGoing++; }
        Say(sent == 0 ? T("Already on its way to Lightcone.")
            : sent == 1 ? F("Sending “{0}” to Lightcone…", items[0].Title)
            : F("Sending {0} clips to Lightcone…", sent));
        return true;
    }

    // ---------- the window for the caption ----------

    /// <summary>The post being written; null when the window is closed.</summary>
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsPostingToLightcone))] private LightconePostViewModel? _lightconePost;
    public bool IsPostingToLightcone => LightconePost is not null;

    /// <param name="plain">An edited version, or only the caption: nothing is posted again.</param>
    private LightconePostRow RowOf(VideoItemViewModel v, bool plain = false)
    {
        var e = v.Entry;
        var title = TitleFor(e);
        var friends = FriendNames();
        return new LightconePostRow(title, DetailsOf(e, title, GameTest(e), friends, null).Game, e.ModifiedUtc.ToLocalTime(), isPicture: false,
            namesFriend: title is not null && friends.Any(f => Names(title, f)), isThere: !plain && _lightcone.IsSent(e), () => v.Entry.ThumbPath);
    }

    /// <summary>Opens the window and waits for it. Null when it was cancelled.</summary>
    private async Task<LightconePostViewModel?> AskPostAsync(IReadOnlyList<LightconePostRow> rows, bool isPrivate)
    {
        _ = AskWhatItCanAsync();
        var post = new LightconePostViewModel(_lightcone, rows, isPrivate);
        return await ShowPostAsync(post) ? post : null;
    }

    private async Task<bool> ShowPostAsync(LightconePostViewModel post)
    {
        // One at a time: never throw away a caption that's being written.
        if (LightconePost is not null)
        {
            foreach (var r in post.Rows) r.Close();
            Say(T("Finish the Lightcone post that's open first."));
            return false;
        }
        LightconePost = post;
        try { return await post.Answer; }
        finally
        {
            LightconePost = null;
            foreach (var r in post.Rows) r.Close();
        }
    }

    // ---------- screenshots ----------

    /// <summary>The screenshot's card, or one made for it when the page hasn't read it in yet.</summary>
    private ShotViewModel ShotAt(string path) => _allShots.FirstOrDefault(s => s.Path == path) ?? ShotViewModel.Of(Shots.ResolvedFolder, path);

    private LightconePostRow RowOf(ShotViewModel s, bool plain = false) => new(null, s.Game.Length > 0 ? s.Game : null, s.Taken, isPicture: true, namesFriend: false,
        isThere: !plain && _lightcone.IsSent(s.AsEntry()), () => s.Path);

    [RelayCommand]
    private async Task SendShotAsync(ShotViewModel? shot)
    {
        if ((shot ?? OpenShot) is not { } s || !EnsureLightcone()) return;
        var row = RowOf(s);
        if (await AskPostAsync(new[] { row }, _lightcone.SentAs(s.AsEntry()) is { Private: true }) is not { } post) return;
        CountLightcone(0);
        var name = $"{s.Title} · {s.When}";
        if (_lightcone.SendFile(s.Path, s.Size, s.ModifiedUtc, name, s.Game, row.Caption, post.IsPrivate) is null)
        {
            Say(T("Already on its way to Lightcone."));
            return;
        }
        CountLightcone(1, shot: true);
        Say(F("Sending “{0}” to Lightcone…", name));
    }

    /// <summary>For the viewer's buttons: whether the open picture is in Lightcone.</summary>
    public bool IsOpenShotSent => OpenShot is { } s && ShowLightcone && _lightcone.LinkFor(s.AsEntry()) is not null;
    private void RaiseOpenShotLightcone() => OnPropertyChanged(nameof(IsOpenShotSent));
    [RelayCommand] private void OpenShotInLightcone() { if (OpenShot is { } s) OpenInLightcone(s.AsEntry()); }

    // ---------- changing a post ----------

    public bool LightconeCanHide => _lightcone.Connection?.PrivateClips == true;
    public bool IsPrivateInLightcone(VideoEntry e) => _lightcone.SentAs(e) is { Private: true };

    public Task EditLightconeCaptionAsync(VideoItemViewModel v) =>
        _lightcone.SentAs(v.Entry)?.ClipId is { } id ? EditCaptionAsync(id, RowOf(v, plain: true)) : Task.CompletedTask;
    public Task EditLightconeCaptionAsync(ShotViewModel s) =>
        _lightcone.SentAs(s.AsEntry())?.ClipId is { } id ? EditCaptionAsync(id, RowOf(s, plain: true)) : Task.CompletedTask;

    /// <summary>Starts from the caption as it is in Lightcone, which may not be the one Savefile sent.</summary>
    private async Task EditCaptionAsync(string clipId, LightconePostRow row)
    {
        if (!EnsureLightcone()) return;
        var post = new LightconePostViewModel(_lightcone, new[] { row }, false, editing: true)
        {
            Save = () => TryLightconeAsync(() => _lightcone.ChangeAsync(clipId, row.Caption, null)),
            IsBusy = true,
        };
        var shown = ShowPostAsync(post);
        if (LightconePost == post)
        {
            if (await TryLightconeAsync(async () => row.Caption = (await _lightcone.LookAsync(clipId)).Caption) is { } wrong)
            {
                if (LightconePost == post) Say(wrong);
                post.CancelCommand.Execute(null);
            }
            post.IsBusy = false;
        }
        if (await shown) Say(T("Caption saved."));
    }

    public Task ToggleLightconePrivateAsync(VideoEntry e) =>
        _lightcone.SentAs(e) is { ClipId: { } id } c ? SetPrivateAsync(id, !c.Private) : Task.CompletedTask;

    private async Task SetPrivateAsync(string clipId, bool isPrivate)
    {
        if (!EnsureLightcone()) return;
        Say(await TryLightconeAsync(() => _lightcone.ChangeAsync(clipId, null, isPrivate))
            ?? (isPrivate ? T("Only you can see it in Lightcone now.") : T("Everyone who can see your page in Lightcone sees it now.")));
    }

    /// <summary>Null when it worked, otherwise what went wrong in words.</summary>
    private static async Task<string?> TryLightconeAsync(Func<Task> what)
    {
        try { await what(); return null; }
        catch (Exception ex) when (ex is LightconeService.RefusedException or LightconeService.RetryException) { return ex.Message; }
    }

    [RelayCommand]
    private async Task EditSendCaptionAsync(LightconeSendViewModel? row)
    {
        if (row?.Send is not { } s) return;
        var when = s.CapturedUtc.ToLocalTime();
        var card = new LightconePostRow(s.Name, null, when, s.IsPicture, namesFriend: false, isThere: false,
            () => s.IsPicture ? s.FilePath : _items.TryGetValue(s.SourcePath, out var v) ? v.Entry.ThumbPath : null);
        if (s.State == LightconeSendState.Sent)
        {
            if (s.ClipId is { } id) await EditCaptionAsync(id, card);
            return;
        }
        card.Caption = s.Caption ?? "";
        var post = new LightconePostViewModel(_lightcone, new[] { card }, false, editing: true)
        {
            // It can get there while the caption is being written.
            Save = async () => _lightcone.ChangePending(s, card.Caption, s.Private) || s.ClipId is not { } id ? null
                : await TryLightconeAsync(() => _lightcone.ChangeAsync(id, card.Caption, null)),
        };
        if (await ShowPostAsync(post)) Say(T("Caption saved."));
    }

    [RelayCommand]
    private async Task ToggleSendPrivateAsync(LightconeSendViewModel? row)
    {
        if (row?.Send is not { } s) return;
        var wanted = !s.Private;
        if (!_lightcone.ChangePending(s, s.Caption, wanted) && s.ClipId is { } id) await SetPrivateAsync(id, wanted);
    }

    /// <summary>A clip was just saved: sends it by itself when that's switched on, or puts a Send button on the message.</summary>
    private void SendSavedClip(string path)
    {
        if (!Features.Lightcone) return;
        if (SendsNewClips)
        {
            var info = new FileInfo(path);
            if (!info.Exists) return;
            var entry = _items.TryGetValue(path, out var known) ? known.Entry
                : new VideoEntry { Path = path, Size = info.Length, ModifiedUtc = info.LastWriteTimeUtc };
            CountLightcone(1);
            _lightcone.Send(entry, Path.GetFileNameWithoutExtension(path), null, automatic: true, isPrivate: Features.LightconeAutoPrivate);
            return;
        }
        if (!_lightcone.IsConnected || Toast is null) return;
        ToastSendPath = path;
        KeepToast(8); // long enough to reach for the button
    }

    private void KeepToast(double seconds)
    {
        _toastCts?.Cancel();
        var cts = _toastCts = new CancellationTokenSource();
        _ = Task.Delay(TimeSpan.FromSeconds(seconds), cts.Token).ContinueWith(_ => Dispatcher.UIThread.Post(() =>
        {
            if (cts.IsCancellationRequested) return;
            Toast = null;
            ToastSendPath = null;
        }), TaskContinuationOptions.OnlyOnRanToCompletion);
    }

    // ---------- what Lightcone is told ----------

    [GeneratedRegex(@"\d{4}[-_.]\d{2}[-_.]\d{2}[ _T-]+\d{2}[-_.:]\d{2}([-_.:]\d{2})?(\s*\(\d+\))?$")]
    private static partial Regex EndsWithTime();

    /// <summary>A file name a recorder made up ("Clip 2026-12-28 21-14-03", also with a long game name in front).</summary>
    internal static bool IsAutomaticName(string stem) => SmartTitles.IsGeneric(stem) || EndsWithTime().IsMatch(stem);

    /// <summary>The title a video has in Savefile, or null when it only has an automatic file name.</summary>
    internal static string? TitleFor(VideoEntry e)
    {
        if (e.Title is { Length: > 0 } title) return title;
        var stem = Path.GetFileNameWithoutExtension(e.Path);
        return IsAutomaticName(stem) ? null : stem;
    }

    /// <summary>Title, game and tags as they are when the upload starts.</summary>
    private async Task<LightconeDetails> LightconeDetailsAsync(LightconeSend send, CancellationToken ct)
    {
        // A clip saved a moment ago gets its entry, and its game's tag, while the library reads it in.
        VideoItemViewModel? item;
        while (true)
        {
            var age = DateTime.UtcNow - send.AddedUtc;
            var known = _items.TryGetValue(send.SourcePath, out item);
            var settled = known && !_pendingTags.ContainsKey(send.SourcePath) && (!send.Automatic || age > TimeSpan.FromSeconds(3));
            if (settled || age > TimeSpan.FromSeconds(20) || age < TimeSpan.Zero) break;
            await Task.Delay(300, ct);
        }
        if (item is null) return new LightconeDetails(send.ShownTitle, null, null, send.CapturedUtc, Array.Empty<string>());
        var e = item.Entry;
        return DetailsOf(e, send.ShownTitle, GameTest(e), FriendNames(), SteamAppIdOf(e.Path));
    }

    /// <summary>
    /// The fields for a video. A title Savefile came up with by itself is only sent as the person saw it when they
    /// pressed Send (<paramref name="shownTitle"/>): it can name a friend or quote what was said. Friends' names are
    /// left out of the tags too.
    /// </summary>
    internal static LightconeDetails DetailsOf(VideoEntry e, string? shownTitle, Func<string, bool> isGame, IReadOnlyCollection<string> friends, int? steamAppId)
    {
        var tag = e.Tags.FirstOrDefault(isGame);
        var game = tag is not null ? SmartTitles.Pretty(tag) : ScreenWords.Game(e.Screen);
        var tags = e.Tags.Where(t => t != tag && !friends.Contains(t, StringComparer.OrdinalIgnoreCase) && !e.People.Contains(t, StringComparer.OrdinalIgnoreCase)).ToList();
        return new LightconeDetails(e.TitleAuto ? shownTitle : TitleFor(e), game, game is null ? null : steamAppId, e.ModifiedUtc, tags);
    }

    private int? SteamAppIdOf(string path) =>
        ImportFor(path) is { Kind: RecorderKind.Steam } && _settings.Current.Recorders.FirstOrDefault(i => i.Kind == RecorderKind.Steam) is { } steam
            ? RecorderService.SteamAppId(steam.Converted, path) : null;

    private List<string> FriendNames() => AllPeople.Concat(_voices.Current.Known.Keys.Where(k => k != VoiceStore.MeKey)).ToList();

    /// <summary>The name as a word of its own in the title ("Sam" in "Sam's clutch", not in "Same again").</summary>
    internal static bool Names(string title, string friend)
    {
        if (friend.Trim().Length == 0) return false;
        for (var i = title.IndexOf(friend, StringComparison.OrdinalIgnoreCase); i >= 0; i = title.IndexOf(friend, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            var end = i + friend.Length;
            // "Alex's", and the Swedish "Alex" + "s", count too.
            if (end < title.Length && char.ToLowerInvariant(title[end]) == 's') end++;
            if ((i == 0 || !char.IsLetterOrDigit(title[i - 1])) && (end >= title.Length || !char.IsLetterOrDigit(title[end]))) return true;
        }
        return false;
    }

    // ---------- the list, and links ----------

    [RelayCommand] private void RetryLightcone(LightconeSendViewModel? row) { if (row is not null) _lightcone.Retry(row.Send); }
    [RelayCommand] private void RemoveLightcone(LightconeSendViewModel? row) { if (row is not null) _lightcone.Remove(row.Send); }
    [RelayCommand] private void ClearLightcone() => _lightcone.ClearFinished();
    [RelayCommand] private void OpenLightconeLink(LightconeSendViewModel? row) { if (row is not null && _lightcone.LinkFor(row.Send) is { } url) PlatformShell.OpenUrl(url); }
    [RelayCommand] private Task CopyLightconeLinkAsync(LightconeSendViewModel? row) => CopyLinkAsync(row is null ? null : _lightcone.LinkFor(row.Send));

    public bool HasLightconeLink(VideoEntry e) => ShowLightcone && _lightcone.LinkFor(e) is not null;
    public void OpenInLightcone(VideoEntry e) { if (_lightcone.LinkFor(e) is { } url) PlatformShell.OpenUrl(url); }
    public Task CopyLightconeLinkOf(VideoEntry e) => CopyLinkAsync(_lightcone.LinkFor(e));

    private async Task CopyLinkAsync(string? url)
    {
        if (url is null || CopyText is null) return;
        await CopyText(url);
        Say(T("Link copied. It opens for people signed in to that Lightcone."));
    }

    // ---------- Settings › Lightcone ----------

    [RelayCommand]
    private async Task ConnectLightconeAsync()
    {
        var view = Lightcone;
        if (view.IsBusy) return;
        if (LightconeService.Problem(view.Address, view.Code) is { } problem) { view.ShowStatus(problem, true); return; }
        view.IsBusy = true;
        view.ShowStatus(T("Connecting…"), false);
        try
        {
            var kept = true;
            if (await _lightcone.ConnectAsync(view.Address, view.Code, k => kept = k) is { } wrong) { view.ShowStatus(wrong, true); return; }
            view.Code = "";
            view.Address = _lightcone.Connection?.Address ?? view.Address;
            // Connecting is switching it on: it stays on even if Settings is closed with Cancel.
            if (!Features.Lightcone)
            {
                Features.Lightcone = true;
                _settings.Save();
                RaiseFeatures();
            }
            SyncLightcone();
            var (ok, text) = await _lightcone.TestAsync();
            view.ShowStatus(kept ? text : T("Connected, but the key couldn't be stored in the system keychain. You'll need a new code after a restart."), !ok || !kept);
            _lightcone.Start();
        }
        finally { view.IsBusy = false; }
    }

    [RelayCommand]
    private async Task TestLightconeAsync()
    {
        var view = Lightcone;
        if (view.IsBusy || !_lightcone.IsConnected) return;
        view.IsBusy = true;
        view.ShowStatus(T("Connecting…"), false);
        try
        {
            var (ok, text) = await _lightcone.TestAsync();
            view.ShowStatus(text, !ok);
        }
        finally { view.IsBusy = false; }
    }

    [RelayCommand]
    private async Task DisconnectLightconeAsync()
    {
        var view = Lightcone;
        if (view.IsBusy || !await Ask.SureAsync(T("Disconnect from Lightcone?"),
                T("Savefile forgets its key and stops sending. Clips that are in Lightcone stay there, but you can only change or remove them in Lightcone after this. You need a new code to connect again."),
                T("Disconnect"))) return;
        view.IsBusy = true;
        try
        {
            await _lightcone.DisconnectAsync();
            view.ShowStatus(T("Disconnected."), false);
        }
        finally { view.IsBusy = false; }
    }

    /// <summary>For the diagnostics report: no address, account or clip names.</summary>
    private string LightconeDiagnostics()
    {
        var sends = _lightcone.Sends;
        return $"Lightcone: on={Features.Lightcone} auto={Features.LightconeAuto} connected={_lightcone.IsConnected}" +
               $" waiting={sends.Count(s => s.IsPending)} failed={sends.Count(s => s.State == LightconeSendState.Failed)}";
    }
}
