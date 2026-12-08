using Pocket.Core;

namespace Pocket.Tests;

/// <summary>A throwaway home folder with its own XDG dirs, deleted afterwards.</summary>
public sealed class TestHome : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "pocket-tests-" + Guid.NewGuid().ToString("N"));
    public AppPaths Paths { get; }

    public TestHome()
    {
        Directory.CreateDirectory(Dir);
        Paths = new AppPaths(name => name == "HOME" ? Dir : null, "linux");
    }

    public string Clip(string game, string name, string ext = ".mp4", int bytes = 64)
    {
        var videos = ext == ".png" ? Paths.DefaultShotsDir : Paths.DefaultClipsDir;
        var dir = Path.Combine(videos, game);
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, name + ext);
        File.WriteAllBytes(file, new byte[bytes]);
        return file;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
