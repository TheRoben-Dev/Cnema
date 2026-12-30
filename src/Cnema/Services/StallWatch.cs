namespace Cnema.Services;

/// <summary>
/// Notices that the replay buffer stopped getting new pieces. Asked once a second; it counts those asks rather
/// than the clock, so a PC waking from sleep doesn't look like a stall.
/// </summary>
internal sealed class StallWatch
{
    /// <summary>Seconds without a new piece (they last 2) before the capture counts as stalled.</summary>
    public const int Limit = 8;

    private string? _newest;
    private int _same;

    public void Reset() { _newest = null; _same = 0; }

    /// <summary>True once when the newest piece has been the same one for <see cref="Limit"/> asks.</summary>
    public bool Tick(string? newest)
    {
        if (newest is null || newest != _newest)
        {
            _newest = newest;
            _same = 0;
            return false;
        }
        return ++_same == Limit;
    }
}
