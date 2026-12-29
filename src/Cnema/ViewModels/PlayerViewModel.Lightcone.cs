using Cnema.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cnema.ViewModels;

// Send to Lightcone from the editor: the trimmed and edited version, rendered like an export.
public sealed partial class PlayerViewModel
{
    [ObservableProperty] private bool _showLightcone;

    // Set by the main view model, which owns the connection and the queue.
    public Func<bool>? CanSend { get; set; }
    public Func<VideoItemViewModel, Task<bool>>? ConfirmSend { get; set; }
    /// <summary>Sends the video as it is.</summary>
    public Func<VideoItemViewModel, Task>? SendWhole { get; set; }
    /// <summary>(video, extension) to the file the edited version is made in.</summary>
    public Func<VideoItemViewModel, string, string>? NewSendFile { get; set; }
    public Action<string>? DropSendFile { get; set; }
    /// <summary>(video, edited file, title as shown): queues the finished edited version.</summary>
    public Action<VideoItemViewModel, string, string?>? SendEdit { get; set; }

    [RelayCommand]
    private async Task SendEditedAsync()
    {
        if (Current is not { } item || IsExporting || CanSend?.Invoke() != true) return;
        // Nothing cut or changed: the original goes, untouched.
        if (!ChangesVideo()) { await SendWhole!(item); return; }
        if (PlanExport(wholeIsFine: true) is not { } plan) return;
        if (!await ConfirmSend!(item)) return;
        string target;
        try { target = NewSendFile!(item, TrimService.SuggestedExtension(plan.Source, plan.Mode)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ShowToast(T("Could not create the folder: ") + ex.Message);
            return;
        }
        var shown = MainViewModel.TitleFor(item.Entry);
        var render = WorkFor(plan, target);
        await RunExportAsync(target, T("For Lightcone"), async (progress, ct) =>
        {
            try { await render(progress, ct); }
            catch { DropSendFile?.Invoke(target); throw; }
            SendEdit!(item, target, shown);
        }, () => T("The edited version is ready and on its way to Lightcone."), reveal: false, temporary: true);
    }

    /// <summary>Whether an export would differ from the video itself: a cut, effects, or a sound track left out.</summary>
    private bool ChangesVideo() =>
        Segments.Count > 0 || EffectiveIn > 0 || (Duration > 0 && EffectiveOut < Duration - 50) || AudioTracks.Any(t => !t.Enabled) || !BuildEffects().IsEmpty;
}
