namespace Kiln;

/// <summary>
/// A plain-text activity log at %LOCALAPPDATA%\Kiln\kiln.log: what was
/// played, what was said, what failed. Each run starts the file fresh. It's
/// there so a problem you hear (or don't hear) can be read back afterwards.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();

    public static string PathName { get; } = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kiln", "kiln.log");

    public static void Start()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PathName)!);
            File.WriteAllText(PathName, $"Kiln started {DateTime.Now:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}");
        }
        catch { /* logging must never stop Kiln */ }
    }

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
                File.AppendAllText(PathName, $"{DateTime.Now:HH:mm:ss.fff} [{Environment.CurrentManagedThreadId}] {line}{Environment.NewLine}");
        }
        catch { /* ignore */ }
    }
}
