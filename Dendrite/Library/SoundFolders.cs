using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// Copied from Tonic (Tonic/Audio/Library/SoundFolders.cs), so search reads names the same way in both.
namespace Dendrite.Library;

/// <summary>
/// The sound folders: the folders Tonic listens to for finding sounds by how
/// they sound (Listening.SoundSearch), and the places every sound browser
/// lists first. Not the library — that's what Shift+Y keeps and Y opens
/// (UserLibrary); the user named the two apart on 2026-10-11.
///
/// On first use the list is filled with Splice's sample folder, if it's in
/// one of its usual places, and from then on it's the user's: added with
/// Control+Shift+F on a folder in Places, removed with Delete twice.
///
/// Where Tonic is installed (it has saved %APPDATA%\Tonic\sound-folders.json),
/// Dendrite shares that list, so adding or removing a folder in either program
/// does it in both. Everywhere else Dendrite keeps its own list in
/// %APPDATA%\Dendrite\sound-folders.json and never mentions Tonic.
/// </summary>
public static class SoundFolders
{
    public sealed record Folder(string Name, string Path);

    private static List<Folder>? _folders;

    private static readonly string TonicFile =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Tonic", "sound-folders.json");

    private static readonly string OwnFile =
        System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Dendrite", "sound-folders.json");

    /// <summary>
    /// Whether the list is shared with Tonic. Decided once per run, by whether
    /// Tonic has saved its list, so Dendrite never creates a Tonic folder itself.
    /// </summary>
    public static bool SharedWithTonic { get; } = File.Exists(TonicFile);

    private static string FilePath => SharedWithTonic ? TonicFile : OwnFile;

    /// <summary>", here and in Tonic" when the list is shared, so speech only names Tonic for people who have it.</summary>
    public static string AlsoInTonic(string here = "here and") => SharedWithTonic ? $", {here} in Tonic" : "";

    /// <summary>Raised after a folder is added or removed, on the thread that did it.</summary>
    public static event Action? Changed;

    public static IReadOnlyList<Folder> All
    {
        get
        {
            if (_folders != null) return _folders;
            _folders = Load() ?? Found();
            return _folders;
        }
    }

    /// <summary>Folders that exist right now (a drive may be unplugged).</summary>
    public static IEnumerable<Folder> Present => All.Where(f => Directory.Exists(f.Path));

    /// <summary>What a fresh list starts with: Splice's sample folder where Splice puts it by default.</summary>
    private static List<Folder> Found()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var found = new[] { System.IO.Path.Combine(docs, "Splice", "Samples"), System.IO.Path.Combine(home, "Splice", "Samples") }
            .Where(Directory.Exists)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => new Folder("Splice samples", p))
            .Take(1)
            .ToList();
        Save(found);
        return found;
    }

    /// <summary>Whether a sound lives inside one of the sound folders.</summary>
    public static bool Contains(string path) =>
        All.Any(f => path.StartsWith(f.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));

    /// <summary>Adds a folder; false if it's already one, or inside one (it's already listened to).</summary>
    public static bool Add(string path, out Folder? covering)
    {
        path = System.IO.Path.GetFullPath(path).TrimEnd('\\');
        var inside = All.FirstOrDefault(f => string.Equals(f.Path.TrimEnd('\\'), path, StringComparison.OrdinalIgnoreCase)
                                             || path.StartsWith(f.Path.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase));
        if (inside != null)
        {
            covering = inside;
            return false;
        }
        covering = null;
        var name = System.IO.Path.GetFileName(path);
        if (string.IsNullOrEmpty(name)) name = path;
        // A folder that holds sound folders takes their place, so nothing is listed or heard twice.
        var list = All.Where(f => !f.Path.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase)).ToList();
        list.Add(new Folder(name, path));
        _folders = list;
        Save(list);
        Changed?.Invoke();
        return true;
    }

    public static void Remove(Folder folder)
    {
        _folders = All.Where(f => f != folder).ToList();
        Save(_folders);
        Changed?.Invoke();
    }

    private static List<Folder>? Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<List<Folder>>(File.ReadAllText(FilePath)) : null;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Save(List<Folder> folders)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(folders, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
