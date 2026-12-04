using System.Text.Json;

namespace Kiln;

/// <summary>
/// The few choices Kiln remembers between runs, in %LOCALAPPDATA%\Kiln\prefs.json.
/// A missing or broken file just means the defaults.
/// </summary>
public sealed class Prefs
{
    /// <summary>Whether process dialogs audition by themselves when a setting changes. Off means F5 only.</summary>
    public bool AuditionAsIChange { get; set; } = true;

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kiln", "prefs.json");

    public static Prefs Current { get; } = Load();

    private static Prefs Load()
    {
        try { return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(FilePath)) ?? new Prefs(); }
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
