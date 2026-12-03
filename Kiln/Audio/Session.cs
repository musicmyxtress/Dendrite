using NAudio.Wave;

namespace Kiln.Audio;

/// <summary>
/// One state of the sound: a file in the session folder and what made it.
/// OnDisk marks the copy of a file you opened, which already exists outside
/// Kiln, so it never counts as unsaved work. A generated sound is not on disk.
/// </summary>
public sealed record SoundVersion(int Number, string Path, string Description, bool OnDisk = false);

/// <summary>
/// The versions of the sound being worked on. The file you open is copied in
/// as version 0 and never touched again; every applied process adds a new
/// file. Undo and redo just move along the list, so they are instant and can
/// never lose work. Applying a process after an undo drops the versions ahead
/// of you, as in any editor, and the caller says so.
/// </summary>
public sealed class Session : IDisposable
{
    private readonly List<SoundVersion> _versions = new();
    private int _index = -1;
    private int _nextNumber;

    public Session()
    {
        CleanOldSessions();
        // Unique even within a second: opening a sound replaces the session, and
        // a shared name meant disposing the old one deleted the new one's files.
        Folder = System.IO.Path.Combine(Root, DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(Folder);
    }

    private static string Root => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kiln", "sessions");

    public string Folder { get; }

    /// <summary>The name of the sound you opened or first generated, for titles and Save As.</summary>
    public string? SourceName { get; private set; }

    public SoundVersion? Current => _index >= 0 ? _versions[_index] : null;
    public bool CanUndo => _index > 0;
    public bool CanRedo => _index >= 0 && _index < _versions.Count - 1;

    /// <summary>
    /// Starts over from a file on disk. Anything NAudio can read (WAV, AIFF,
    /// MP3, FLAC with codecs) is written into the session as a 32-bit float
    /// WAV, a format every CDP program tested accepts at any channel count.
    /// </summary>
    public SoundVersion Open(string path)
    {
        _versions.Clear();
        _index = -1;
        _nextNumber = 0;
        SourceName = System.IO.Path.GetFileNameWithoutExtension(path);
        var copy = NewPath();
        using (var reader = new AudioFileReader(path))
            WaveFileWriter.CreateWaveFile(copy, reader);
        var v = new SoundVersion(0, copy, "the original " + System.IO.Path.GetFileName(path), OnDisk: true);
        _versions.Add(v);
        _index = 0;
        return v;
    }

    /// <summary>The version last saved with Save As, and where it went.</summary>
    public SoundVersion? Saved { get; private set; }
    public string? SavedPath { get; private set; }

    public void MarkSaved(string path)
    {
        Saved = Current;
        SavedPath = path;
    }

    /// <summary>
    /// True when closing now would lose the sound you're hearing: it isn't
    /// the original file and hasn't been saved. Versions you've undone past
    /// don't count; you stepped away from them yourself.
    /// </summary>
    public bool CurrentIsUnsaved =>
        Current is { } c && !c.OnDisk && !ReferenceEquals(c, Saved);

    /// <summary>How many versions there are after the first, undone ones included.</summary>
    public int ChangeCount => Math.Max(0, _versions.Count - 1);

    /// <summary>The save state in words, for Control I and the summary.</summary>
    public string SaveState => Current switch
    {
        null => "",
        { OnDisk: true } => "unchanged",
        var c when ReferenceEquals(c, Saved) => "saved as " + System.IO.Path.GetFileNameWithoutExtension(SavedPath),
        _ => "not saved",
    };

    /// <summary>
    /// Back to version 0, the original, with every later version dropped and
    /// its file deleted. Returns how many were dropped; 0 means already there.
    /// </summary>
    public int StartOver()
    {
        var dropped = ChangeCount;
        if (dropped == 0 && _index == 0) return 0;
        foreach (var v in _versions.Skip(1))
            try { File.Delete(v.Path); } catch { /* still playing; the folder goes at close */ }
        _versions.RemoveRange(1, _versions.Count - 1);
        _index = 0;
        if (Saved != null && !ReferenceEquals(Saved, _versions[0])) { Saved = null; SavedPath = null; }
        return dropped;
    }

    /// <summary>A fresh file name in the session folder, for a render to write to.</summary>
    public string NewPath() => System.IO.Path.Combine(Folder, $"v{_nextNumber++}.wav");

    /// <summary>A scratch file for auditions; never becomes a version.</summary>
    public string ScratchPath(string tag) => System.IO.Path.Combine(Folder, $"audition-{tag}-{Guid.NewGuid():N}.wav");

    /// <summary>Adds a rendered file as the newest version. Returns how many redo versions were dropped.</summary>
    public SoundVersion Add(string path, string description) => Add(path, description, out _);

    public SoundVersion Add(string path, string description, out int dropped)
    {
        dropped = _versions.Count - 1 - _index;
        if (dropped > 0) _versions.RemoveRange(_index + 1, dropped);
        else dropped = 0;
        SourceName ??= description;
        var v = new SoundVersion(_versions.Count, path, description);
        _versions.Add(v);
        _index = _versions.Count - 1;
        return v;
    }

    public SoundVersion? Undo() => CanUndo ? _versions[--_index] : null;
    public SoundVersion? Redo() => CanRedo ? _versions[++_index] : null;

    /// <summary>Old session folders are scratch space; keep only the last two days.</summary>
    private static void CleanOldSessions()
    {
        try
        {
            if (!Directory.Exists(Root)) return;
            foreach (var d in Directory.GetDirectories(Root))
                if (Directory.GetLastWriteTime(d) < DateTime.Now.AddDays(-2))
                    try { Directory.Delete(d, true); } catch { /* in use by another copy */ }
        }
        catch { /* cleaning is a courtesy, never a failure */ }
    }

    public void Dispose()
    {
        try { Directory.Delete(Folder, true); } catch { /* a file may still be playing */ }
    }
}
