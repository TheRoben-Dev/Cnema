using Cnema.Services;

namespace Cnema.ViewModels;

/// <summary>The few bits of real data the Nightgrid skin prints: dossier codes, kickers and barcodes.</summary>
public partial class MainViewModel
{
    private static readonly string Host = MakeHost();

    private static string MakeHost()
    {
        try
        {
            var h = Environment.MachineName.ToUpperInvariant();
            // Code 128 set B: plain ASCII only; a long name is cut so the barcode stays sidebar-wide.
            h = new string(h.Where(c => c is >= '0' and <= '9' or >= 'A' and <= 'Z' or '-').ToArray());
            return h.Length == 0 ? "LOCAL" : h.Length > 12 ? h[..12] : h;
        }
        catch { return "LOCAL"; }
    }

    /// <summary>The sidebar barcode: build and host, the record this copy of Savefile keeps.</summary>
    public string DossierCode => $"SF-{UpdateService.CurrentText}-{Host}";

    /// <summary>The kicker over the page title: SF-D · SAVEFILE · 2026-12-02.</summary>
    public string DossierKicker => $"SF-D   {T("SAVEFILE")} · {DateTime.Now:yyyy-MM-dd}";

}
