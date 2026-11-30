namespace Cnema.Services;

/// <summary>
/// What a Linux launch asks for, read from the command line before anything else starts:
/// <list type="bullet">
/// <item><c>savefile status [--json]</c>: ask the running copy how it's doing (never starts the window).</item>
/// <item><c>savefile &lt;path&gt;</c>: play a video in the running copy, or start one that plays it
/// (what the menu entry's "Open with" runs, <c>Exec=savefile %F</c>).</item>
/// <item><c>savefile --edit &lt;path&gt;</c>: the same, in the editor.</item>
/// </list>
/// Paths are made absolute here, against the launch's own working folder, since the running copy has another one.
/// </summary>
public sealed record LaunchArgs(bool Status, bool Json, string? Path, bool Edit, string? Error)
{
    public static readonly LaunchArgs None = new(false, false, null, false, null);

    public static LaunchArgs Parse(IEnumerable<string>? args, string workingDirectory)
    {
        var list = args?.ToList() ?? new List<string>();
        if (list.Count == 0) return None;

        var status = string.Equals(list[0], "status", StringComparison.OrdinalIgnoreCase);
        var json = list.Any(a => string.Equals(a, "--json", StringComparison.OrdinalIgnoreCase));
        if (status) return new LaunchArgs(true, json, null, false, null);

        var edit = false;
        string? path = null;
        var onlyPaths = false; // after "--", everything is a file name, even "-weird.mp4"
        foreach (var raw in list)
        {
            var a = raw.Trim();
            if (a.Length == 0) continue;
            if (!onlyPaths)
            {
                if (a == "--") { onlyPaths = true; continue; }
                if (string.Equals(a, "--edit", StringComparison.OrdinalIgnoreCase)) { edit = true; continue; }
                if (a.StartsWith("--edit=", StringComparison.OrdinalIgnoreCase))
                {
                    edit = true;
                    a = a["--edit=".Length..];
                    if (a.Length == 0) continue;
                }
                else if (a.StartsWith('-')) continue; // --background, --json and other switches are never file names
            }
            path ??= Resolve(a, workingDirectory);
        }
        if (edit && path is null) return new LaunchArgs(false, json, null, true, "--edit needs a video to open, for example: savefile --edit ~/Videos/clip.mp4");
        return path is null && !edit ? None : new LaunchArgs(false, json, path, edit, null);
    }

    /// <summary>A file:// URI (some file managers still pass those) or a path, made absolute.</summary>
    internal static string Resolve(string arg, string workingDirectory)
    {
        if (arg.StartsWith("file://", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(arg, UriKind.Absolute, out var uri) && uri.IsFile)
            return uri.LocalPath;
        if (arg == "~" || arg.StartsWith("~/", StringComparison.Ordinal))
            arg = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), arg.Length > 2 ? arg[2..] : "");
        return System.IO.Path.GetFullPath(arg, workingDirectory);
    }
}
