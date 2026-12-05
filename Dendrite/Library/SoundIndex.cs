using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

// Copied from Tonic (Tonic/Audio/Library/SoundIndex.cs), so search reads names the same way in both.
namespace Dendrite.Library;

/// <summary>One sound found under an indexed folder.</summary>
/// <param name="Folder">The folders between the indexed root and the file, for saying where it lives.</param>
public sealed record SoundEntry(string Path, string Name, string Folder, string[] NameWords, string[] FolderWords, int? Tempo, SoundKey? Key);

/// <summary>A search result: the sound, and how well it matched (higher first).</summary>
public readonly record struct SoundMatch(SoundEntry Sound, int Score);

/// <summary>
/// Every sound under one folder, indexed once in the background so typing a
/// search never waits on the disk, then searched in memory. A search matches
/// when every word typed starts a word somewhere in the file's name or its
/// folders' names (so "kick" finds "Kicks" and "dist kick" finds
/// "KSHMR_Distorted_Kick_01"), and when any tempo or key typed agrees with the
/// one read from the names. Matches in the file name rank above matches only
/// in its folders, and whole words above starts of words.
/// </summary>
public sealed class SoundIndex
{
    public static readonly string[] AudioExtensions = { ".wav", ".mp3", ".wma", ".m4a", ".aac", ".aiff", ".aif", ".flac", ".ogg" };

    /// <summary>
    /// A file worth listing as a sound: an audio extension, and not one of the
    /// "._" files macOS leaves beside every file it copies (Blake's Splice
    /// folder had 1,359): they carry the extension but no audio, and failed
    /// to load from every browser.
    /// </summary>
    public static bool IsSoundFile(string path) =>
        AudioExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
        && !Path.GetFileName(path).StartsWith("._", StringComparison.Ordinal);

    private readonly List<SoundEntry> _sounds = new();
    private readonly object _gate = new();
    private Task? _building;
    private readonly CancellationTokenSource _cancel = new();

    public SoundIndex(string root, IEnumerable<string>? skip = null)
    {
        Root = Path.GetFullPath(root);
        // Dendrite: places inside this one (Splice samples inside Documents) are
        // indexed as places of their own, so each sound is found once and
        // named by its nearest place.
        _skip = new HashSet<string>((skip ?? Enumerable.Empty<string>()).Select(s => Path.GetFullPath(s).TrimEnd('\\')), StringComparer.OrdinalIgnoreCase);
    }

    private readonly HashSet<string> _skip;

    // Dendrite: folders of build output and code packages hold test sounds and junk, never anyone's sounds.
    private static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase) { "node_modules", "bin", "obj", "$RECYCLE.BIN" };

    public string Root { get; }

    /// <summary>True once every folder has been walked.</summary>
    public bool Complete { get; private set; }

    public int Count { get { lock (_gate) return _sounds.Count; } }

    /// <summary>Starts walking the folder in the background, once. Searches can run meanwhile and see what's found so far.</summary>
    public Task BuildAsync()
    {
        lock (_gate)
            return _building ??= Task.Run(() => Walk(_cancel.Token));
    }

    public void Cancel() => _cancel.Cancel();

    private void Walk(CancellationToken cancel)
    {
        var pending = new Stack<string>();
        pending.Push(Root);
        var batch = new List<SoundEntry>();
        while (pending.Count > 0 && !cancel.IsCancellationRequested)
        {
            var folder = pending.Pop();
            try
            {
                foreach (var dir in Directory.EnumerateDirectories(folder))
                {
                    var attrs = File.GetAttributes(dir);
                    if ((attrs & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint)) == 0
                        && !SkipNames.Contains(Path.GetFileName(dir)) && !_skip.Contains(dir.TrimEnd('\\')))
                        pending.Push(dir);
                }
                foreach (var file in Directory.EnumerateFiles(folder))
                    if (IsSoundFile(file))
                        batch.Add(Describe(file));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
            {
                // A folder we can't read is skipped, not fatal.
            }
            if (batch.Count >= 200 || pending.Count == 0)
            {
                lock (_gate) _sounds.AddRange(batch);
                batch.Clear();
            }
        }
        Complete = !cancel.IsCancellationRequested;
    }

    /// <summary>Reads one file's name and folders. Public so a single file can be described the same way the index does.</summary>
    public SoundEntry Describe(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path);
        var dir = Path.GetDirectoryName(path) ?? "";
        var relative = dir.Length > Root.Length && dir.StartsWith(Root, StringComparison.OrdinalIgnoreCase)
            ? dir[Root.Length..].TrimStart(Path.DirectorySeparatorChar)
            : "";
        var nameWords = SoundName.Words(name).ToArray();
        var folderWords = relative.Split(Path.DirectorySeparatorChar).SelectMany(SoundName.Words).Distinct().ToArray();
        var tempo = SoundName.Tempo(nameWords) ?? SoundName.Tempo(folderWords);
        var key = SoundName.Key(name);
        return new SoundEntry(path, name, relative, nameWords, folderWords, tempo, key);
    }

    /// <summary>
    /// The sounds matching a search, best first, at most <paramref name="limit"/>.
    /// <paramref name="within"/> narrows to one folder and everything under it.
    /// </summary>
    public List<SoundMatch> Search(SoundName.Query query, string? within = null, int limit = 500)
    {
        if (query.IsEmpty) return new List<SoundMatch>();
        List<SoundEntry> snapshot;
        lock (_gate) snapshot = new List<SoundEntry>(_sounds);
        var prefix = within == null ? null : Path.GetFullPath(within).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        var results = new List<SoundMatch>();
        foreach (var s in snapshot)
        {
            if (prefix != null && !s.Path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var score = Score(s, query);
            if (score > 0) results.Add(new SoundMatch(s, score));
        }
        return results
            .OrderByDescending(r => r.Score)
            .ThenBy(r => r.Sound.Name, StringComparer.OrdinalIgnoreCase)
            .Take(limit)
            .ToList();
    }

    /// <summary>0 when it doesn't match; otherwise higher is better.</summary>
    private static int Score(SoundEntry s, SoundName.Query q)
    {
        var score = 1;
        if (q.Tempo is { } tempo)
        {
            if (s.Tempo != tempo) return 0;
            score += 4;
        }
        if (q.Key is { } key)
        {
            if (s.Key is not { } has || has.PitchClass != key.PitchClass) return 0;
            // A stated mode must agree; a bare letter in the name ("_E") is
            // taken as major, the way packs usually write major keys.
            var minor = has.Minor ?? false;
            if (key.Minor is { } wanted && wanted != minor) return 0;
            score += 4;
        }
        foreach (var word in q.Words)
        {
            var best = 0;
            foreach (var w in s.NameWords)
                best = Math.Max(best, w == word ? 6 : w.StartsWith(word, StringComparison.Ordinal) ? 4 : 0);
            if (best < 6)
                foreach (var w in s.FolderWords)
                    best = Math.Max(best, w == word ? 3 : w.StartsWith(word, StringComparison.Ordinal) ? 2 : 0);
            if (best == 0) return 0;
            score += best;
        }
        return score;
    }
}
