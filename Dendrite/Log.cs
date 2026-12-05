namespace Dendrite;

/// <summary>
/// A plain-text activity log at %LOCALAPPDATA%\Dendrite\dendrite.log: what was
/// played, what was said, what failed. Each run starts the file fresh. It's
/// there so a problem you hear (or don't hear) can be read back afterwards.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();

    // Only Dendrite itself starts the log. Dendrite.Check runs the same code but must
    // not write into the log of a Dendrite that may be open at the same time.
    private static bool _started;

    public static string PathName { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dendrite", "dendrite.log");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
            _started = true;
            File.WriteAllText(PathName, $"Dendrite started {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}");
        }
        catch { /* logging must never stop Dendrite */ }
    }

    public static void Write(string line)
    {
        if (!_started) return;
        try
        {
            lock (Gate)
                File.AppendAllText(PathName, $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {line}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }
}
