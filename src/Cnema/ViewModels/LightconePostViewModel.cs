using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Media.Imaging;
using Cnema.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cnema.ViewModels;

/// <summary>One clip or screenshot in the window that posts to Lightcone: what it shows, and the caption being written.</summary>
public sealed partial class LightconePostRow : ObservableObject
{
    private static readonly SemaphoreSlim Decoding = new(2, 2);
    private readonly Func<string?> _picture;
    private bool _closed;

    /// <param name="picture">The file with its thumbnail (or the screenshot itself); null while there isn't one yet.</param>
    public LightconePostRow(string? title, string? game, DateTime taken, bool isPicture, bool namesFriend, bool isThere, Func<string?> picture)
    {
        Title = title;
        IsPicture = isPicture;
        NamesFriend = namesFriend;
        IsThere = isThere;
        _picture = picture;
        Heading = title ?? game ?? (isPicture ? T("Screenshot") : T("Clip"));
        var when = taken.ToString("g", CultureInfo.CurrentCulture);
        Line = title is not null && game is not null ? $"{game} · {when}" : when;
    }

    /// <summary>The title that goes along, as it's shown here; null for none.</summary>
    public string? Title { get; }
    public string Heading { get; }
    public string Line { get; }
    public bool IsPicture { get; }
    public bool NamesFriend { get; }
    /// <summary>In Lightcone already: posting it again changes that post.</summary>
    public bool IsThere { get; }

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Counter), nameof(ShowCounter))] private string _caption = "";
    public static int MaxCaption => LightconeService.MaxCaption;
    public string Counter => $"{Caption.Length} / {MaxCaption}";
    public bool ShowCounter => Caption.Length >= MaxCaption - 200;

    [ObservableProperty] private Bitmap? _thumb;

    public async Task LoadThumbAsync()
    {
        // A clip saved a moment ago gets its thumbnail while the window is open.
        for (var i = 0; i < 30 && !_closed && _picture() is null; i++) await Task.Delay(500);
        if (_closed || _picture() is not { } path) return;
        await Decoding.WaitAsync();
        try
        {
            if (_closed) return;
            var bmp = await Task.Run(() =>
            {
                using var file = File.OpenRead(path);
                return Bitmap.DecodeToWidth(file, 800);
            });
            if (_closed) bmp.Dispose(); else Thumb = bmp;
        }
        catch { /* gone or not a picture: the icon stays */ }
        finally { Decoding.Release(); }
    }

    public void Close()
    {
        _closed = true;
        var old = Thumb;
        Thumb = null;
        old?.Dispose();
    }
}

/// <summary>The window between "Send to Lightcone" and the upload: a caption, and who will see it. Also edits a caption later.</summary>
public sealed partial class LightconePostViewModel : ObservableObject
{
    private readonly LightconeService _service;
    private readonly TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public LightconePostViewModel(LightconeService service, IEnumerable<LightconePostRow> rows, bool isPrivate, bool editing = false)
    {
        _service = service;
        Rows = new(rows);
        IsEditing = editing;
        _isPrivate = isPrivate;
        foreach (var r in Rows) _ = r.LoadThumbAsync();
    }

    public ObservableCollection<LightconePostRow> Rows { get; }
    public LightconePostRow First => Rows[0];
    public bool IsSingle => Rows.Count == 1;
    public bool IsSeveral => !IsSingle;
    /// <summary>Changing the caption of something that's sent, or on its way.</summary>
    public bool IsEditing { get; }
    public bool IsPosting => !IsEditing;
    public string WindowTitle => IsEditing ? T("Edit caption") : IsSingle ? T("Post to Lightcone") : F("Post {0} clips to Lightcone", Rows.Count);
    public string PostText => IsEditing ? T("Save") : T("Post");

    // ---------- who sees it ----------
    [ObservableProperty] private bool _isPrivate;
    partial void OnIsPrivateChanged(bool value) => RefreshServer();

    /// <summary>Offered when the server can do it. Stays when Private was picked already, so it can be taken back.</summary>
    public bool ShowChoice => IsPosting && (_service.Connection?.PrivateClips == true || IsPrivate);
    public bool ShowPrivateHint => IsPosting && _service.Connection?.PrivateClips == false && !IsPrivate;
    public string WhoText => IsPrivate
        ? T("Only you can see it in Lightcone.")
        : F("Everyone who can see your page on {0} sees it.", _service.Connection is { Server.Length: > 0 } c ? c.Server : "Lightcone");

    // ---------- what's in the way ----------
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanPost))] [NotifyCanExecuteChangedFor(nameof(PostCommand))] private bool _isBusy;
    private string? _wrong;
    public string? Problem => IsEditing ? _wrong
        : _service.Connection?.Screenshots == false && Rows.Any(r => r.IsPicture) ? LightconeService.NoScreenshots
        : IsPrivate && _service.Connection?.PrivateClips == false ? LightconeService.NoPrivate : null;
    public bool HasProblem => Problem is not null;
    public bool CanPost => !IsBusy && (IsEditing || !HasProblem);

    /// <summary>The server said what it can do, or the choice changed.</summary>
    public void RefreshServer()
    {
        OnPropertyChanged(string.Empty);
        PostCommand.NotifyCanExecuteChanged();
    }

    // ---------- the answer ----------
    /// <summary>When set, runs before the window closes: null when it went well, otherwise what to say (the window stays).</summary>
    public Func<Task<string?>>? Save { get; init; }
    /// <summary>True: posted (or saved). False: cancelled.</summary>
    public Task<bool> Answer => _answer.Task;
    public bool HasText => Rows.Any(r => !string.IsNullOrWhiteSpace(r.Caption));

    [RelayCommand(CanExecute = nameof(CanPost))]
    private async Task PostAsync()
    {
        if (!CanPost) return;
        if (Save is not null)
        {
            IsBusy = true;
            try { _wrong = await Save(); }
            finally { IsBusy = false; }
            OnPropertyChanged(nameof(Problem));
            OnPropertyChanged(nameof(HasProblem));
            if (_wrong is not null) return;
        }
        _answer.TrySetResult(true);
    }

    [RelayCommand] private void Cancel() => _answer.TrySetResult(false);
}
