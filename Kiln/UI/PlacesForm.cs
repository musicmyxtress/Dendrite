using Kiln.Audio;
using Kiln.Library;
using Kiln.Speech;

namespace Kiln.UI;

/// <summary>
/// Kiln's sound browser, modelled on Tonic's (Tonic/SoundBrowser.cs) so the
/// same keys work in both: arrow through folders and sounds, each sound plays
/// as you land on it, Enter opens a folder or chooses the sound, Backspace
/// goes up.
///
/// The top level is Places: your library, your sound folders (the same list
/// Tonic keeps, %APPDATA%\Tonic\sound-folders.json, so adding one in either
/// program adds it to both), Music, Downloads, Desktop and Documents, then
/// the drives. Control+F at Places searches every place at once (Blake,
/// 2026-12-03: "searching for a sound in all my places right there
/// together"); in a folder it searches that folder and everything under it.
///
/// List items carry their whole description ("Kick 01, in Kicks, Splice
/// samples"), so the screen reader reads them as you arrow and nothing is
/// spoken twice. Kiln's own speech is kept for things the list can't say:
/// result counts, errors, and where you've arrived.
/// </summary>
public sealed class PlacesForm : Form
{
    private readonly SpeechManager _speech;
    private readonly PreviewPlayer _preview = new();
    private readonly TextBox _search = new() { Dock = DockStyle.Top };
    private readonly ListBox _list = new() { Dock = DockStyle.Fill, IntegralHeight = false, AccessibleName = "Sounds" };
    private readonly System.Windows.Forms.Timer _searchDelay = new() { Interval = 250 };

    private string? _folder;        // null: Places
    private string? _searchText;    // non-null: the list shows results
    private bool _refreshing;       // filling the list: don't preview what gets selected

    /// <summary>The sound chosen with Enter; null if the window was closed without one.</summary>
    public string? ChosenPath { get; private set; }

    private sealed record Entry(string Text, string? Path, bool IsFolder)
    {
        public override string ToString() => Text;
    }

    public PlacesForm(SpeechManager speech)
    {
        _speech = speech;
        Text = "Places - Kiln";
        Width = 640;
        Height = 480;
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        MinimizeBox = false;

        var label = new Label { Text = "&Search:", AutoSize = true, Dock = DockStyle.Top };
        Controls.Add(_list);
        Controls.Add(_search);
        Controls.Add(label);

        _list.SelectedIndexChanged += (_, _) => { if (!_refreshing) PreviewSelected(); };
        _list.KeyDown += OnListKey;
        _search.KeyDown += OnSearchKey;
        _search.TextChanged += (_, _) => { _searchDelay.Stop(); _searchDelay.Start(); };
        _searchDelay.Tick += (_, _) => { _searchDelay.Stop(); RunSearch(speakCount: true); };

        LoadFolder(null, null);
        Shown += (_, _) =>
        {
            _list.Focus();
            Say($"Places. {PlaceCount()} places and your drives. Control F searches all your places at once. F1 for keys.");
            // Start reading every place now, so the first search is quick.
            foreach (var (_, path) in Places()) IndexFor(path);
        };
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _searchDelay.Dispose();
        _preview.Dispose();
        base.OnFormClosed(e);
    }

    private void Say(string text) => _speech.Speak(text, true);

    // ---------- places and folders ----------

    /// <summary>Your library, the sound folders, then the usual Windows places; each listed once, only if it exists.</summary>
    private static List<(string Name, string Path)> Places()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var candidates = new List<(string, string)> { ("Your library", Path.Combine(docs, "Tonic Library", "Samples")) };
        candidates.AddRange(SoundFolders.Present.Select(f => (Readable(f.Name), f.Path)));
        candidates.Add(("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)));
        candidates.Add(("Downloads", Path.Combine(home, "Downloads")));
        candidates.Add(("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.Desktop)));
        candidates.Add(("Documents", docs));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var places = new List<(string, string)>();
        foreach (var (name, path) in candidates)
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path) && seen.Add(Path.GetFullPath(path).TrimEnd('\\')))
                places.Add((name, path));
        return places;
    }

    private static bool IsSoundFolder(string name) => SoundFolders.Present.Any(f => Readable(f.Name) == name);

    private int PlaceCount() => Places().Count;

    /// <summary>A name read as words: "KSHMR_Kick_01" is read "KSHMR Kick 01", not with "underline"s.</summary>
    private static string Readable(string name) =>
        string.Join(' ', name.Split('_', StringSplitOptions.RemoveEmptyEntries)).Trim();

    private void LoadFolder(string? folder, string? select)
    {
        var entries = new List<Entry>();
        try
        {
            if (folder == null)
            {
                foreach (var (name, path) in Places())
                    entries.Add(new Entry($"{name}, {(IsSoundFolder(name) ? "sound folder" : "place")}", path, true));
                foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
                    entries.Add(new Entry($"{d.Name.TrimEnd('\\')} drive{(string.IsNullOrEmpty(d.VolumeLabel) ? "" : ", " + d.VolumeLabel)}", d.RootDirectory.FullName, true));
            }
            else
            {
                var parent = Directory.GetParent(folder);
                entries.Add(new Entry(parent == null ? "Up to places" : $"Up to {Readable(parent.Name)}", parent?.FullName, true));
                foreach (var dir in Directory.EnumerateDirectories(folder).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
                {
                    var info = new DirectoryInfo(dir);
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    entries.Add(new Entry($"{Readable(info.Name)}, folder", dir, true));
                }
                foreach (var file in Directory.EnumerateFiles(folder).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                    if (SoundIndex.IsSoundFile(file))
                        entries.Add(new Entry(Readable(Path.GetFileNameWithoutExtension(file)), file, false));
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            Say($"Can't open that folder: {ex.Message}");
            return;
        }

        _folder = folder;
        _searchText = null;
        _search.AccessibleName = "Search " + Scope();
        Fill(entries, select);
    }

    private void Fill(List<Entry> entries, string? select)
    {
        _refreshing = true;
        _list.BeginUpdate();
        try
        {
            _list.Items.Clear();
            foreach (var e in entries) _list.Items.Add(e);
            var i = select == null ? -1 : entries.FindIndex(e => string.Equals(e.Path, select, StringComparison.OrdinalIgnoreCase));
            // In a folder, start on its first item rather than "Up to".
            if (i < 0) i = _searchText == null && _folder != null && entries.Count > 1 ? 1 : 0;
            if (entries.Count > 0) _list.SelectedIndex = i;
        }
        finally
        {
            _list.EndUpdate();
            _refreshing = false;
        }
    }

    private Entry? Selected() => _list.SelectedItem as Entry;

    private string Scope() => _folder == null ? "all your places" : "this folder and everything under it";

    private string Summary()
    {
        if (_searchText != null)
        {
            var n = _list.Items.Count;
            return n == 0 ? $"No sounds match {_searchText}" : $"{n} sound{(n == 1 ? "" : "s")} match {_searchText}";
        }
        if (_folder == null) return "Places";
        var items = _list.Items.Cast<Entry>().ToList();
        var files = items.Count(e => !e.IsFolder);
        var folders = items.Count(e => e.IsFolder) - 1;
        var name = Path.GetFileName(_folder.TrimEnd('\\'));
        return $"{Readable(string.IsNullOrEmpty(name) ? _folder : name)}: {folders} folder{(folders == 1 ? "" : "s")}, {files} sound{(files == 1 ? "" : "s")}";
    }

    // ---------- moving, hearing, choosing ----------

    private void PreviewSelected()
    {
        if (Selected() is { IsFolder: false, Path: { } path }) Hear(path);
        else _preview.Stop();
    }

    private void Hear(string path)
    {
        try { _preview.Play(path); }
        catch (Exception ex) { Say($"Can't play that one: {ex.Message}"); }
    }

    private void OpenSelected()
    {
        var e = Selected();
        if (e == null) return;
        if (e.IsFolder)
        {
            // From results, a folder opens on its own; from a folder, coming back up lands where you were.
            LoadFolder(e.Path, _searchText == null ? _folder : null);
            Say(Summary());
            return;
        }
        _preview.Stop();
        ChosenPath = e.Path;
        DialogResult = DialogResult.OK;
        Close();
    }

    private void GoUp()
    {
        if (_searchText != null)
        {
            ClearSearch();
            Say("Search cleared. " + Summary());
            return;
        }
        if (_folder == null) return;
        var from = _folder;
        LoadFolder(Directory.GetParent(_folder)?.FullName, from);
        Say(Summary());
    }

    private void ClearSearch()
    {
        _searchDelay.Stop();
        _search.Text = "";
        _searchDelay.Stop();
        LoadFolder(_folder, null);
    }

    /// <summary>Alt+Enter on a result: the folder it's in, with it selected, to hear its neighbours.</summary>
    private void OpenContainingFolder()
    {
        if (_searchText == null || Selected() is not { IsFolder: false, Path: { } path }) return;
        _searchDelay.Stop();
        _search.Text = "";
        _searchDelay.Stop();
        LoadFolder(Path.GetDirectoryName(path), path);
        Say("Its folder. " + Summary());
    }

    /// <summary>Control+Shift+F: the folder you're in (or on) becomes a sound folder, in Tonic too.</summary>
    private void AddSoundFolder()
    {
        var folder = Selected() is { IsFolder: true, Path: { } p } && _folder != null && p != Directory.GetParent(_folder)?.FullName ? p : _folder;
        if (folder == null) { Say("Open a folder first, or arrow to one."); return; }
        if (SoundFolders.Add(folder, out var covering))
        {
            Indexes.Clear();
            Say($"{Readable(Path.GetFileName(folder.TrimEnd('\\')))} is now a sound folder, here and in Tonic.");
        }
        else
            Say($"Already covered by the sound folder {Readable(covering!.Name)}.");
    }

    private string? _deleteArmed;
    private DateTime _deleteArmedAt;

    /// <summary>
    /// Delete twice on a sound folder at Places stops it being one, here and in
    /// Tonic; the folder and its sounds are untouched. Twice, as in Tonic, so a
    /// stray key does nothing. The usual Windows places stay.
    /// </summary>
    private void RemoveSoundFolder()
    {
        if (_folder != null || _searchText != null || Selected() is not { IsFolder: true, Path: { } path }) return;
        var folder = SoundFolders.Present.FirstOrDefault(f => string.Equals(f.Path.TrimEnd('\\'), path.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        if (folder == null) { Say("Only sound folders can be removed. Your library and the Windows places always stay."); return; }
        if (_deleteArmed != path || DateTime.Now - _deleteArmedAt > TimeSpan.FromSeconds(4))
        {
            _deleteArmed = path;
            _deleteArmedAt = DateTime.Now;
            Say($"Press Delete again to stop {Readable(folder.Name)} being a sound folder. Its sounds stay where they are.");
            return;
        }
        _deleteArmed = null;
        var at = _list.SelectedIndex;
        SoundFolders.Remove(folder);
        Indexes.Clear(); // the place around it (Documents) must re-read its sounds
        LoadFolder(null, null);
        if (_list.Items.Count > 0) { _refreshing = true; _list.SelectedIndex = Math.Min(at, _list.Items.Count - 1); _refreshing = false; }
        Say($"{Readable(folder.Name)} is no longer a sound folder, here or in Tonic.");
    }

    private const string KeyHelp =
        "Places keys. Arrows move, and each sound plays as you land on it. Space plays it again or stops it. " +
        "Enter opens a folder, or opens the sound in Kiln. Backspace goes up a folder, or out of search results. " +
        "Control Home goes back to Places. " +
        "Control F searches: at Places, all your places at once; in a folder, that folder and everything under it. " +
        "Type words, a tempo like 120, or a key like A minor; Down or Enter moves into the results. " +
        "Alt Enter on a result opens its folder. Control Shift F makes a folder a sound folder, here and in Tonic; Delete twice on a sound folder at Places removes it. " +
        "Escape clears a search, or closes Places.";

    private void OnListKey(object? sender, KeyEventArgs e)
    {
        switch (e.KeyData)
        {
            case Keys.Enter: OpenSelected(); break;
            case Keys.Back: GoUp(); break;
            case Keys.Space:
                if (_preview.Playing) _preview.Stop();
                else PreviewSelected();
                break;
            case Keys.Alt | Keys.Enter: OpenContainingFolder(); break;
            case Keys.Control | Keys.Home:
                _searchDelay.Stop();
                _search.Text = "";
                _searchDelay.Stop();
                LoadFolder(null, null);
                Say("Places.");
                break;
            case Keys.Control | Keys.Shift | Keys.F: AddSoundFolder(); break;
            case Keys.Delete: RemoveSoundFolder(); break;
            case Keys.Control | Keys.F:
                _search.Focus();
                _search.SelectAll();
                Say($"Search {Scope()}. Type words, a tempo like 120, or a key like A minor.");
                break;
            case Keys.F1: Say(KeyHelp); break;
            case Keys.Escape:
                if (_searchText != null) { ClearSearch(); Say("Search cleared."); }
                else { _preview.Stop(); DialogResult = DialogResult.Cancel; Close(); }
                break;
            default: return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    private void OnSearchKey(object? sender, KeyEventArgs e)
    {
        switch (e.KeyData)
        {
            case Keys.Down:
            case Keys.Enter:
                _searchDelay.Stop();
                RunSearch(speakCount: false);
                _list.Focus();
                break;
            case Keys.Escape:
                if (_search.Text.Length > 0) { ClearSearch(); Say("Search cleared."); }
                else _list.Focus();
                break;
            case Keys.F1: Say(KeyHelp); break;
            default: return;
        }
        e.Handled = true;
        e.SuppressKeyPress = true;
    }

    // ---------- search ----------

    // One index per place or folder, kept while Kiln runs; each visit to
    // Places re-reads them once in the background (a kept index once missed
    // newly downloaded packs in Tonic).
    private static readonly Dictionary<string, SoundIndex> Indexes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _refreshed = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The index for a folder: the nearest place or folder already indexed
    /// that holds it, else one made for it. A place's index skips the places
    /// inside it (Splice samples inside Documents), so each sound has one home.
    /// </summary>
    private SoundIndex IndexFor(string folder)
    {
        folder = Path.GetFullPath(folder).TrimEnd('\\');
        var root = Indexes.Keys
            .Where(k => string.Equals(folder, k, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(k + "\\", StringComparison.OrdinalIgnoreCase))
            .Where(k => !NestedPlaces(k).Any(n => string.Equals(folder, n, StringComparison.OrdinalIgnoreCase) || folder.StartsWith(n + "\\", StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(k => k.Length)
            .FirstOrDefault() ?? folder;
        if (!Indexes.TryGetValue(root, out var kept) || !_refreshed.Contains(root))
        {
            _refreshed.Add(root);
            var fresh = new SoundIndex(root, NestedPlaces(root));
            kept ??= fresh;
            Indexes.TryAdd(root, fresh);
            fresh.BuildAsync().ContinueWith(_ =>
            {
                if (IsDisposed || !IsHandleCreated) return;
                BeginInvoke(() =>
                {
                    Indexes[root] = fresh;
                    if (_searchText != null) RunSearch(speakCount: false, keepSelection: true);
                });
            });
        }
        return kept;
    }

    /// <summary>The places that sit inside another folder, so its index leaves them to their own.</summary>
    private static List<string> NestedPlaces(string root) =>
        Places().Select(p => Path.GetFullPath(p.Path).TrimEnd('\\'))
            .Where(p => p.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
            .ToList();

    private void RunSearch(bool speakCount, bool keepSelection = false)
    {
        var text = _search.Text.Trim();
        if (text.Length == 0)
        {
            if (_searchText != null) LoadFolder(_folder, null);
            return;
        }
        var query = SoundName.ParseQuery(text);
        var complete = true;
        var found = new List<(SoundMatch Match, string PlaceName, string PlacePath)>();
        if (_folder != null)
        {
            var index = IndexFor(_folder);
            complete = index.Complete;
            var name = Readable(Path.GetFileName(_folder.TrimEnd('\\')));
            found.AddRange(index.Search(query, _folder).Select(m => (m, name, _folder)));
        }
        else
        {
            foreach (var (name, path) in Places())
            {
                var index = IndexFor(path);
                complete &= index.Complete;
                found.AddRange(index.Search(query, path).Select(m => (m, name, path)));
            }
        }

        var entries = found
            .GroupBy(f => f.Match.Sound.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.First())
            .OrderByDescending(f => f.Match.Score)
            .ThenBy(f => f.Match.Sound.Name, StringComparer.OrdinalIgnoreCase)
            .Take(500)
            .Select(f =>
            {
                // "Kick 01, in Kicks, Splice samples"; just the place's name for a sound at its top.
                var inside = Path.GetDirectoryName(f.Match.Sound.Path) ?? "";
                var atTop = string.Equals(inside.TrimEnd('\\'), f.PlacePath.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
                var where = atTop ? f.PlaceName : $"in {Readable(Path.GetFileName(inside))}, {f.PlaceName}";
                return new Entry($"{Readable(f.Match.Sound.Name)}, {where}", f.Match.Sound.Path, false);
            })
            .ToList();

        var keep = keepSelection ? Selected()?.Path : null;
        _searchText = text;
        Fill(entries, keep);
        if (speakCount) Say(Summary() + (complete ? "" : ", still reading folders") + ".");
    }
}
