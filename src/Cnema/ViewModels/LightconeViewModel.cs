using System.Collections.ObjectModel;
using Cnema.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cnema.ViewModels;

/// <summary>One clip or screenshot in the list behind the Lightcone button.</summary>
public sealed class LightconeSendViewModel : ObservableObject
{
    public LightconeSend Send { get; }
    private readonly LightconeService _service;

    public LightconeSendViewModel(LightconeSend send, LightconeService service)
    {
        Send = send;
        _service = service;
    }

    public string Name => Send.Name;
    public string Detail => string.Join(" · ", new[]
    {
        Send.IsEdit ? T("Edited version") : Send.IsPicture ? T("Screenshot") : null, VideoItemViewModel.FormatSize(Send.Size), Send.Private ? T("Private") : null,
    }.OfType<string>());
    public string Caption => (Send.Caption ?? "").ReplaceLineEndings(" ");
    public bool HasCaption => Send.Caption is not null;
    public bool CanEdit => !IsSent || (Send.ClipId is not null && _service.IsConnected);
    public bool CanHide => CanEdit && _service.Connection?.PrivateClips == true;
    public string HideText => Send.Private ? T("Make public") : T("Make private");
    public bool IsSending => Send.State == LightconeSendState.Sending;
    public bool IsSent => Send.State == LightconeSendState.Sent;
    public bool IsFailed => Send.State == LightconeSendState.Failed;
    /// <summary>Failed, or waiting for its next try.</summary>
    public bool CanRetry => IsFailed || (Send.State == LightconeSendState.Waiting && Send.Note is not null);
    public bool HasLink => _service.LinkFor(Send) is not null;
    public double Progress => Send.Size > 0 ? Math.Clamp(100.0 * Send.Offset / Send.Size, 0, 100) : 0;
    public string Status => Send.State switch
    {
        LightconeSendState.Sending => $"{Progress:0}%",
        LightconeSendState.Sent => T("In Lightcone"),
        LightconeSendState.Failed => T("Failed: ") + Send.Note,
        _ => Send.Note ?? T("Waiting"),
    };

    public void Refresh() => OnPropertyChanged(string.Empty);
}

/// <summary>The connection as Settings › Lightcone shows it, and the clips on their way.</summary>
public sealed partial class LightconeViewModel : ObservableObject
{
    private readonly LightconeService _service;

    public LightconeViewModel(LightconeService service)
    {
        _service = service;
        _address = service.Connection?.Address ?? "";
    }

    // ---------- Settings ----------
    [ObservableProperty] private string _address;
    [ObservableProperty] private string _code = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(HasStatus))] private string _status = "";
    [ObservableProperty] private bool _isError;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsIdle))] private bool _isBusy;
    public bool HasStatus => Status.Length > 0;
    public bool IsIdle => !IsBusy;

    public bool IsConnected => _service.IsConnected;
    public bool IsDisconnected => !IsConnected;
    /// <summary>There was a connection, and it needs a new code.</summary>
    public bool NeedsConnecting => !IsConnected && _service.Connection is { SignedOut: false };
    public string ConnectionTitle => _service.Connection is { } c
        ? c.AccountName.Length > 0 ? F("Connected to {0} as {1}", c.Server, c.AccountName) : F("Connected to {0}", c.Server) : "";
    /// <summary>The server only takes videos.</summary>
    public bool NeedsShotUpdate => IsConnected && _service.Connection?.Screenshots == false;
    public bool CanHide => _service.Connection?.PrivateClips == true;
    public string ConnectionAddress => _service.Connection?.Address ?? "";

    public void ShowStatus(string text, bool error) { Status = text; IsError = error; }

    // ---------- the list ----------
    public ObservableCollection<LightconeSendViewModel> Sends { get; } = new();
    public bool HasSends => Sends.Count > 0;
    public bool HasFinished => Sends.Any(s => s.IsSent);

    public string ButtonText
    {
        get
        {
            var waiting = Sends.Count(s => s.Send.State == LightconeSendState.Waiting);
            if (Sends.FirstOrDefault(s => s.IsSending) is { } now)
                return waiting > 0 ? F("Lightcone {0:0}% · {1} waiting", now.Progress, waiting) : F("Lightcone {0:0}%", now.Progress);
            if (waiting > 0) return NeedsConnecting ? T("Lightcone: connect again") : F("Lightcone · {0} waiting", waiting);
            var failed = Sends.Count(s => s.IsFailed);
            return failed > 0 ? F("Lightcone · {0} failed", failed) : "Lightcone";
        }
    }

    /// <summary>Brings the rows in line with the service's list.</summary>
    public void Sync()
    {
        var now = _service.Sends;
        for (var i = Sends.Count - 1; i >= 0; i--)
            if (!now.Contains(Sends[i].Send)) Sends.RemoveAt(i);
        foreach (var s in now)
            if (Sends.All(x => x.Send != s)) Sends.Add(new LightconeSendViewModel(s, _service));
        RefreshTexts();
    }

    public void RefreshTexts()
    {
        foreach (var s in Sends) s.Refresh();
        OnPropertyChanged(string.Empty);
    }

    public void RefreshButton()
    {
        OnPropertyChanged(nameof(ButtonText));
        OnPropertyChanged(nameof(HasFinished));
    }
}
