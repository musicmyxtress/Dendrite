using NAudio.Wave;

namespace Dendrite.Audio;

/// <summary>
/// One state of the sound: a file in the session folder and what made it.
/// Title is what the history list leads with: the file name for the sound
/// you opened, the effect's name for everything after. Settings are the
/// effect's values in words. OnDisk marks the copy of a file you opened,
/// which already exists outside the program, so it never counts as unsaved
/// work. A generated sound is not on disk.
/// </summary>
public sealed record SoundVersion(int Number, string Path, string Title, string Settings = "", bool OnDisk = false)
{
    /// <summary>What it is in one phrase, for speech: "Blur, amount 20".</summary>
    public string Description => Settings == "" ? Title : $"{Title}, {Settings}";

    /// <summary>One line of the history list: "3. Blur, amount 20".</summary>
    public string HistoryLine => $"{Number}. {Description}";
}

/// <summary>
/// One line of work. Branch 1 starts at the sound you opened. Every other
/// branch grew from a version of an earlier one, and that version is its own
/// version 0: the same file, so nothing is copied. Grew/GrewAt say where.
/// </summary>
public sealed class Branch
{
    internal Branch(int number, Branch? grewFrom, int grewAt, SoundVersion first)
    {
        Number = number;
        GrewFrom = grewFrom;
        GrewAt = grewAt;
        Versions.Add(first);
    }

    public int Number { get; }
    public Branch? GrewFrom { get; }
    public int GrewAt { get; }
    internal List<SoundVersion> Versions { get; } = new();
    public IReadOnlyList<SoundVersion> All => Versions;
    public SoundVersion Newest => Versions[^1];

    /// <summary>"Branch 2, from branch 1 version 5, 3 versions."</summary>
    public string Words
    {
        get
        {
            var from = GrewFrom == null ? "" : $", from branch {GrewFrom.Number} version {GrewAt}";
            var changes = Versions.Count - 1;
            var count = changes == 0 ? "no changes yet" : $"{changes} change{(changes == 1 ? "" : "s")}";
            return $"Branch {Number}{from}, {count}";
        }
    }
}

/// <summary>
/// The versions of the sound being worked on, as a tree of branches. The file
/// you open is copied in as version 0 of branch 1 and never touched again;
/// every applied process adds a new file to the branch you're on.
///
/// Nothing is ever thrown away by working: undo and redo move along the
/// branch, and applying a process when you've undone (so you're not at the
/// branch's newest version) starts a new branch from where you are instead of
/// dropping the versions ahead, as an ordinary editor would. Branching from
/// the history list does the same on purpose. Only Start over deletes.
/// </summary>
public sealed class Session : IDisposable
{
    private readonly List<Branch> _branches = new();
    private Branch? _branch;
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
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Dendrite", "sessions");

    public string Folder { get; }

    /// <summary>The name of the sound you opened or first generated, for titles and Save As.</summary>
    public string? SourceName { get; private set; }

    public IReadOnlyList<Branch> Branches => _branches;
    public Branch? CurrentBranch => _branch;
    public int CurrentIndex => _index;
    public SoundVersion? Current => _branch != null && _index >= 0 ? _branch.Versions[_index] : null;
    public bool CanUndo => _index > 0;
    public bool CanRedo => _branch != null && _index < _branch.Versions.Count - 1;

    /// <summary>"Version 3", or "Branch 2, version 3" once there is more than one branch.</summary>
    public string Where => Current == null ? ""
        : _branches.Count > 1 ? $"Branch {_branch!.Number}, version {Current.Number}" : $"Version {Current.Number}";

    /// <summary>
    /// Starts over from a file on disk. Anything NAudio can read (WAV, AIFF,
    /// MP3, FLAC with codecs) is written into the session as a 32-bit float
    /// WAV, a format every CDP program tested accepts at any channel count.
    /// </summary>
    public SoundVersion Open(string path)
    {
        _branches.Clear();
        _branch = null;
        _index = -1;
        _nextNumber = 0;
        SourceName = System.IO.Path.GetFileNameWithoutExtension(path);
        var copy = NewPath();
        using (var reader = new AudioFileReader(path))
            WaveFileWriter.CreateWaveFile(copy, reader);
        var v = new SoundVersion(0, copy, System.IO.Path.GetFileName(path), OnDisk: true);
        _branch = new Branch(1, null, 0, v);
        _branches.Add(_branch);
        _index = 0;
        return v;
    }

    /// <summary>The file last saved with Save As, and where it went.</summary>
    public string? SavedFile { get; private set; }
    public string? SavedPath { get; private set; }

    public void MarkSaved(string path)
    {
        SavedFile = Current?.Path;
        SavedPath = path;
    }

    // Compared by file, because a branch's version 0 is the same sound as the
    // version it grew from: saving one saves the other.
    private bool IsSaved(SoundVersion v) => SavedFile != null && v.Path == SavedFile;

    /// <summary>
    /// True when closing now would lose the sound you're hearing: it isn't
    /// the original file and hasn't been saved. Other versions don't count;
    /// you stepped away from them yourself.
    /// </summary>
    public bool CurrentIsUnsaved => Current is { } c && !c.OnDisk && !IsSaved(c);

    /// <summary>How many versions there are besides the original, in every branch.</summary>
    public int ChangeCount => _branches.Sum(b => b.Versions.Count - 1);

    /// <summary>The save state in words, for Control I and the summary.</summary>
    public string SaveState => Current switch
    {
        null => "",
        { OnDisk: true } => "unchanged",
        var c when IsSaved(c) => "saved as " + System.IO.Path.GetFileNameWithoutExtension(SavedPath),
        _ => "not saved",
    };

    /// <summary>
    /// Back to version 0, the original, with every branch and every later
    /// version dropped and its file deleted. Returns how many versions were
    /// dropped; 0 means already there.
    /// </summary>
    public int StartOver()
    {
        if (_branches.Count == 0) return 0;
        var dropped = ChangeCount;
        var original = _branches[0].Versions[0];
        if (dropped == 0 && _branches.Count == 1 && _index == 0) return 0;
        foreach (var v in _branches.SelectMany(b => b.Versions))
            if (v.Path != original.Path)
                try { File.Delete(v.Path); } catch { /* still playing; the folder goes at close */ }
        var trunk = _branches[0];
        _branches.Clear();
        trunk.Versions.RemoveRange(1, trunk.Versions.Count - 1);
        _branches.Add(trunk);
        _branch = trunk;
        _index = 0;
        if (SavedFile != null && SavedFile != original.Path) { SavedFile = null; SavedPath = null; }
        return dropped;
    }

    /// <summary>A fresh file name in the session folder, for a render to write to.</summary>
    public string NewPath() => System.IO.Path.Combine(Folder, $"v{_nextNumber++}.wav");

    /// <summary>A scratch file for auditions; never becomes a version.</summary>
    public string ScratchPath(string tag) => System.IO.Path.Combine(Folder, $"audition-{tag}-{Guid.NewGuid():N}.wav");

    /// <summary>Adds a rendered file as the newest version of the branch you're on.</summary>
    public SoundVersion Add(string path, string title, string settings = "") => Add(path, title, settings, out _);

    /// <summary>
    /// Adds a rendered file. If you'd undone, so you weren't at the newest
    /// version, a new branch starts from where you were and the version goes
    /// there; started is that branch, so the caller can say so.
    /// </summary>
    public SoundVersion Add(string path, string title, string settings, out Branch? started)
    {
        started = null;
        if (_branch == null)
        {
            // The first sound is generated, not opened: it starts branch 1.
            SourceName ??= title;
            var first = new SoundVersion(0, path, title, settings);
            _branch = new Branch(1, null, 0, first);
            _branches.Add(_branch);
            _index = 0;
            return first;
        }
        if (CanRedo) started = BranchFrom(_branch, _index);
        var v = new SoundVersion(_branch.Versions.Count, path, title, settings);
        _branch.Versions.Add(v);
        _index = _branch.Versions.Count - 1;
        return v;
    }

    /// <summary>
    /// Makes version index of a branch version 0 of a new branch, and moves
    /// there. An existing branch that grew from that same spot and has nothing
    /// in it yet is reused, so pressing Enter twice doesn't pile up empty ones.
    /// </summary>
    public Branch BranchFrom(Branch from, int index)
    {
        var b = _branches.FirstOrDefault(x => x.GrewFrom == from && x.GrewAt == index && x.Versions.Count == 1);
        if (b == null)
        {
            b = new Branch(_branches.Count + 1, from, index, from.Versions[index] with { Number = 0 });
            _branches.Add(b);
        }
        _branch = b;
        _index = 0;
        return b;
    }

    /// <summary>Moves to a version of a branch without changing anything, as undo and redo do.</summary>
    public SoundVersion GoTo(Branch b, int index)
    {
        _branch = b;
        _index = Math.Clamp(index, 0, b.Versions.Count - 1);
        return Current!;
    }

    public SoundVersion? Undo() => CanUndo ? _branch!.Versions[--_index] : null;
    public SoundVersion? Redo() => CanRedo ? _branch!.Versions[++_index] : null;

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
