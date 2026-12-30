using Cnema.Services;
using Xunit;

namespace Cnema.Tests;

public class StallWatchTests
{
    [Fact]
    public void QuietWhilePiecesKeepComing()
    {
        var w = new StallWatch();
        for (var second = 0; second < 60; second++) Assert.False(w.Tick($"seg{second / 2}.ts"));
        for (var second = 0; second < 60; second++) Assert.False(w.Tick(null));
    }

    [Fact]
    public void SpeaksUpOnceWhenTheNewestPieceStays()
    {
        var w = new StallWatch();
        Assert.False(w.Tick("seg16.ts"));
        for (var second = 1; second < StallWatch.Limit; second++) Assert.False(w.Tick("seg16.ts"));
        Assert.True(w.Tick("seg16.ts"));
        Assert.False(w.Tick("seg16.ts"));
        w.Reset();
        Assert.False(w.Tick("seg16.ts"));
    }
}
