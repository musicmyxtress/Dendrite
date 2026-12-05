using System.Text.Json;

namespace Dendrite;

/// <summary>
/// The few choices Dendrite remembers between runs, in %LOCALAPPDATA%\Dendrite\prefs.json.
/// A missing or broken file just means the defaults.
/// </summary>
public sealed class Prefs
{
    /// <summary>Whether process dialogs audition by themselves when a setting changes. Off means F5 only.</summary>
    public bool AuditionAsIChange { get; set; } = true;

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dendrite", "prefs.json");

    public static Prefs Current { get; } = Load();

    private static Prefs Load()
    {
        // Before 2026-12-05 the program was called Kiln and kept its choices
        // under %LOCALAPPDATA%\Kiln; read those until the first save here.
        var path = File.Exists(FilePath) ? FilePath : Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kiln", "prefs.json");
        try { return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(path)) ?? new Prefs(); }
        catch { return new Prefs(); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this));
        }
        catch (Exception ex) { Log.Write("prefs not saved: " + ex.Message); }
    }
}
