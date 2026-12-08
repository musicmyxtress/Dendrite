using System.Globalization;
using Dendrite.Audio;
using Dendrite.Cdp;
using Dendrite.Speech;

namespace Dendrite.UI;

/// <summary>
/// Dendrite's one window: a menu bar and a read-only summary of the sound, which
/// holds focus so the playing keys always reach it. The keys you press while
/// listening (Space, Shift+Space, Alt+Up/Down) never change the file; the
/// menus always make a new version. That split is the whole model.
/// </summary>
public sealed class MainForm : Form
{
    private static readonly int[] GeneratorRates = { 48000, 44100, 32000, 24000, 22050, 16000 };

    private readonly SpeechManager _speech;
    private readonly Player _player = new();
    private Session _session = new();
    private readonly TextBox _summary;
    private readonly ToolStripMenuItem _undo, _redo;
    private CancellationTokenSource? _work;
    private string? _workName;
    private string? _lastFolder;
    private bool _inMenu;

    // Trim marks, in seconds. Either may be unset: a missing start means the
    // beginning, a missing end means the end. Arrows nudge whichever was set last.
    private double? _markStart, _markEnd;
    private bool _lastMarkIsStart = true;
    private const double SnippetSeconds = 0.6;

    public MainForm(SpeechManager speech, string? openAtStart)
    {
        _speech = speech;
        Text = "Dendrite";
        Width = 640;
        Height = 360;
        StartPosition = FormStartPosition.CenterScreen;
        KeyPreview = true;

        _summary = new TextBox
        {
            ReadOnly = true,
            Multiline = true,
            Dock = DockStyle.Fill,
            ScrollBars = ScrollBars.Vertical,
            AccessibleName = "Sound",
            Font = new Font("Segoe UI", 11),
        };
        Controls.Add(_summary);

        // Flow wraps the bar onto a second row when the window is too narrow.
        // The default layout silently hides menus that don't fit, and their
        // Alt keys stop working too: with 14 menus, everything after Echo vanished.
        var menu = new MenuStrip { LayoutStyle = ToolStripLayoutStyle.Flow };
        MainMenuStrip = menu;
        menu.MenuActivate += (_, _) => _inMenu = true;
        menu.MenuDeactivate += (_, _) => _inMenu = false;
        Controls.Add(menu);

        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.Add(Item("&Open from places...", Keys.Control | Keys.O, OpenFromPlaces));
        file.DropDownItems.Add(Item("Open with the &Windows file dialog...", Keys.Control | Keys.Shift | Keys.O, OpenFile));
        file.DropDownItems.Add(Item("&Save as...", Keys.Control | Keys.S, () => SaveAs()));
        file.DropDownItems.Add(Item("Start &over from the original...", Keys.Control | Keys.Shift | Keys.Back, StartOver));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("E&xit", Keys.Alt | Keys.F4, Close));

        var edit = new ToolStripMenuItem("&Edit");
        _undo = Item("&Undo", Keys.Control | Keys.Z, Undo);
        _redo = Item("&Redo", Keys.Control | Keys.Y, Redo);
        edit.DropDownItems.AddRange(new ToolStripItem[] { _undo, _redo });
        edit.DropDownItems.Add(Item("&History and branches...", Keys.Control | Keys.H, ShowHistory));
        edit.DropDownItems.Add(new ToolStripSeparator());
        edit.DropDownItems.Add(Item("Mark &start here", "[", () => SetMark(true)));
        edit.DropDownItems.Add(Item("Mark &end here", "]", () => SetMark(false)));
        edit.DropDownItems.Add(Item("Nudge the last mark earlier", "Left (Shift: 100 ms)", () => NudgeMark(-0.01)));
        edit.DropDownItems.Add(Item("Nudge the last mark later", "Right (Shift: 100 ms)", () => NudgeMark(0.01)));
        edit.DropDownItems.Add(Item("Play the &marked part", "Ctrl+Space", () => PlayMarked(false)));
        edit.DropDownItems.Add(Item("&Trim to the marks", Keys.Control | Keys.T, TrimToMarks));
        edit.DropDownItems.Add(Item("Re&move the marked part", "Delete", RemoveMarked));
        edit.DropDownItems.Add(Item("&Clear the marks", "Backslash", () => ClearMarks(speak: true)));
        edit.DropDownItems.Add(new ToolStripSeparator());
        edit.DropDownItems.Add(Item("Sound &information", Keys.Control | Keys.I, SpeakInfo));

        var play = new ToolStripMenuItem("&Play");
        play.DropDownItems.Add(Item("&Play or stop", "Space", () => TogglePlay(false)));
        play.DropDownItems.Add(Item("&Loop or stop", "Shift+Space", () => TogglePlay(true)));
        play.DropDownItems.Add(new ToolStripSeparator());
        play.DropDownItems.Add(Item("Pitch &up a semitone", "Alt+Up", () => NudgePitch(1)));
        play.DropDownItems.Add(Item("Pitch &down a semitone", "Alt+Down", () => NudgePitch(-1)));
        play.DropDownItems.Add(Item("&Reset pitch", "Alt+Home", () => SetPitch(0)));
        play.DropDownItems.Add(Item("&Apply pitch as a new version", "Ctrl+Enter", ApplyPitch));

        menu.Items.AddRange(new ToolStripItem[] { file, edit, play });

        foreach (var name in Catalog.Menus)
        {
            var m = new ToolStripMenuItem(name);
            foreach (var def in Catalog.All.Where(d => d.Menu == name))
                m.DropDownItems.Add(Item(def.Name + (def.Params.Count > 0 ? "..." : ""), Keys.None, () => RunProcess(def)));
            menu.Items.Add(m);
        }

        var help = new ToolStripMenuItem("&Help");
        help.DropDownItems.Add(Item("&Keys", Keys.F1, ShowKeys));
        menu.Items.Add(help);

        _player.Ended += () => BeginInvoke(Refresh);
        _player.Failed += text => BeginInvoke(() => { Say(text); Refresh(); });
        Shown += (_, _) =>
        {
            _summary.Focus();
            if (!CdpRunner.Installed)
                Say($"CDP isn't installed where Dendrite expects it, {CdpRunner.ProgramsFolder}. Processes won't work. Install CDP there, or set the DENDRITE_CDP environment variable to its programs folder.");
            else if (openAtStart != null) Open(openAtStart);
            else Say("Dendrite. Press Control O to open a sound, or Alt G for generators.");
            Refresh();
        };
    }

    private static ToolStripMenuItem Item(string text, Keys keys, Action action)
    {
        var i = new ToolStripMenuItem(text) { ShortcutKeys = keys };
        i.Click += (_, _) => action();
        return i;
    }

    /// <summary>A menu item whose key is handled in ProcessCmdKey; the menu only shows it.</summary>
    private static ToolStripMenuItem Item(string text, string keyText, Action action)
    {
        var i = new ToolStripMenuItem(text) { ShortcutKeyDisplayString = keyText };
        i.Click += (_, _) => action();
        return i;
    }

    /// <summary>
    /// The playing keys. Handled here, ahead of every control, so Space plays
    /// rather than pressing a button, and Alt+arrows never reach the menu bar.
    /// </summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // While the menu bar is active (after Alt or Alt+letter), every key
        // belongs to it: Escape must close it, Space and arrows must move in it.
        if (_inMenu) return base.ProcessCmdKey(ref msg, keyData);

        switch (keyData)
        {
            case Keys.Space: TogglePlay(false); return true;
            case Keys.Shift | Keys.Space: TogglePlay(true); return true;
            case Keys.Alt | Keys.Up: NudgePitch(1); return true;
            case Keys.Alt | Keys.Down: NudgePitch(-1); return true;
            case Keys.Alt | Keys.Home: SetPitch(0); return true;
            case Keys.Control | Keys.Enter: ApplyPitch(); return true;
            case Keys.Escape: StopOrCancel(); return true;
            case Keys.OemOpenBrackets: SetMark(true); return true;
            case Keys.OemCloseBrackets: SetMark(false); return true;
            case Keys.Control | Keys.Space: PlayMarked(false); return true;
            case Keys.Delete: RemoveMarked(); return true;
            case Keys.OemPipe:          // backslash on US keyboards
            case Keys.OemBackslash:     // the extra key by Left Shift on UK/European ones
                ClearMarks(speak: true); return true;
        }
        // Arrows nudge a mark only when there is one; otherwise they stay the
        // summary's, for reading it line by line.
        if (HasMarks)
        {
            switch (keyData)
            {
                case Keys.Left: NudgeMark(-0.01); return true;
                case Keys.Right: NudgeMark(0.01); return true;
                case Keys.Shift | Keys.Left: NudgeMark(-0.1); return true;
                case Keys.Shift | Keys.Right: NudgeMark(0.1); return true;
            }
        }
        // Without marks, the arrows scrub through the sound.
        else
        {
            switch (keyData)
            {
                case Keys.Left: ScrubBy(-0.1); return true;
                case Keys.Right: ScrubBy(0.1); return true;
                case Keys.Shift | Keys.Left: ScrubBy(-1); return true;
                case Keys.Shift | Keys.Right: ScrubBy(1); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Say(string text) => _speech.Speak(text, true);

    // ---------- scrubbing ----------

    private const double ScrubSlice = 0.15;   // seconds heard per step
    private System.Windows.Forms.Timer? _scrubSpeak;
    private DateTime _lastSlice;

    /// <summary>
    /// Left and Right (no marks): step through the sound and hear a short slice
    /// at each step, so you can find where things happen, and hear plainly
    /// when a stretch is silent. The cursor stays where you scrubbed: [ and ]
    /// mark it. Holding a key moves on fast; slices start at most every
    /// ~slice length, since restarting the output on every repeat would let
    /// none of them reach the speakers. The position is said once you stop.
    /// </summary>
    private void ScrubBy(double step)
    {
        if (_session.Current == null) { Say("No sound yet."); return; }
        var sliceSounding = DateTime.UtcNow - _lastSlice < TimeSpan.FromSeconds(ScrubSlice * 0.8);
        var from = _player.Position;               // while playing, where the speakers have got to
        if (_player.IsPlaying && !sliceSounding) _player.Stop();
        var at = Math.Clamp(from + step, 0, _player.Seconds);
        var hitEdge = at == from && step != 0;

        if (!sliceSounding && at < _player.Seconds)
        {
            _player.Scrub(at, ScrubSlice);
            _lastSlice = DateTime.UtcNow;
        }
        else _player.MoveCursor(at);

        _scrubSpeak ??= new System.Windows.Forms.Timer { Interval = 500 };
        _scrubSpeak.Stop();
        _scrubSpeak.Tick -= SayScrubPosition;
        _scrubSpeak.Tick += SayScrubPosition;
        if (hitEdge) Say(at == 0 ? "Start." : "End.");
        else _scrubSpeak.Start();
    }

    private void SayScrubPosition(object? sender, EventArgs e)
    {
        _scrubSpeak?.Stop();
        var at = _player.Position;
        Say(at >= _player.Seconds - 0.001 ? $"End, {Num(at)}." : Num(at));
    }

    // ---------- files ----------

    /// <summary>Control+O: the Places browser, where sounds play as you arrow and every place can be searched at once.</summary>
    private void OpenFromPlaces()
    {
        if (Busy()) return;
        _player.Stop();
        Refresh();
        using var places = new UI.PlacesForm(_speech);
        if (places.ShowDialog(this) == DialogResult.OK && places.ChosenPath is { } path) Open(path);
        else Say("Back to " + (_session.Current == null ? "Dendrite." : _session.SourceName + "."));
        _summary.Focus();
    }

    private void OpenFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Open a sound",
            Filter = "Sound files|*.wav;*.aif;*.aiff;*.mp3;*.flac|All files|*.*",
            InitialDirectory = _lastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };
        if (dlg.ShowDialog(this) == DialogResult.OK) Open(dlg.FileName);
    }

    private void Open(string path)
    {
        if (Busy()) return;
        if (!OfferToSave("opening another sound")) return;
        try
        {
            _player.Stop();
            _player.Semitones = 0;
            var fresh = new Session();
            var v = fresh.Open(path);
            _player.Load(v.Path);
            _session.Dispose();
            _session = fresh;
            _lastFolder = Path.GetDirectoryName(path);
            var marks = ClearMarks(speak: false);
            Say($"{_session.SourceName}. {Describe()}{marks}{LoudnessNote()}");
        }
        catch (Exception ex)
        {
            Say($"Couldn't open {Path.GetFileName(path)}: {ex.Message}");
        }
        Refresh();
    }

    /// <summary>
    /// Before something that would throw the current sound away (closing,
    /// opening another): if it's unsaved, ask. Yes saves first, No goes on
    /// without saving, Cancel stops. Returns whether to go on.
    /// </summary>
    private bool OfferToSave(string doing)
    {
        if (!_session.CurrentIsUnsaved) return true;
        var v = _session.Current!;
        var answer = MessageBox.Show(this,
            $"Version {v.Number} of {_session.SourceName} isn't saved. Save it before {doing}?",
            "Unsaved sound", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1);
        return answer switch
        {
            DialogResult.Yes => SaveAs(),
            DialogResult.No => true,
            _ => false,
        };
    }

    /// <summary>
    /// Drops every version after the original and goes back to it, after a
    /// warning that says how many versions go and whether the current one is
    /// saved. No is the default button, so a stray Enter changes nothing.
    /// </summary>
    private void StartOver()
    {
        if (Busy()) return;
        if (_session.Current == null) { Say("No sound yet."); return; }
        var count = _session.ChangeCount;
        if (count == 0) { Say("Already at the original. Nothing to clear."); return; }

        var unsaved = _session.CurrentIsUnsaved ? $" Version {_session.Current.Number}, the one you're on, isn't saved." : "";
        var answer = MessageBox.Show(this,
            $"Start over? This drops all {count} version{(count == 1 ? "" : "s")}{(_session.Branches.Count > 1 ? $" in all {_session.Branches.Count} branches" : "")} and goes back to the original {_session.SourceName}.{unsaved} This can't be undone.",
            "Start over", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) { Say("Kept everything."); return; }

        _player.Stop();
        _player.Semitones = 0;
        _session.StartOver();
        _player.Load(_session.Current.Path);
        var marks = ClearMarks(speak: false);
        Say($"Started over. {count} version{(count == 1 ? "" : "s")} cleared. Back to the original, {Seconds()}.{marks}{LoudnessNote()}");
        Refresh();
    }

    /// <summary>Saves the current version under a new name. Returns false if cancelled or it failed.</summary>
    private bool SaveAs()
    {
        var v = _session.Current;
        if (v == null) { Say("Nothing to save yet."); return false; }
        using var dlg = new SaveFileDialog
        {
            Title = "Save the current version as",
            Filter = "WAV file|*.wav",
            FileName = (_session.SourceName ?? "sound") + " edit.wav",
            InitialDirectory = _lastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return false;
        try
        {
            File.Copy(v.Path, dlg.FileName, overwrite: true);
            _session.MarkSaved(dlg.FileName);
            _lastFolder = Path.GetDirectoryName(dlg.FileName);
            Say("Saved as " + Path.GetFileNameWithoutExtension(dlg.FileName));
            Refresh();
            return true;
        }
        catch (Exception ex)
        {
            Say("Couldn't save: " + ex.Message);
            return false;
        }
    }

    // ---------- playing ----------

    private void TogglePlay(bool loop)
    {
        if (_session.Current == null) { Say("No sound yet. Control O opens one."); return; }
        try { TogglePlayCore(loop); }
        catch (Exception ex) { Say("Can't play: " + ex.Message); }
        Refresh();
    }

    private void TogglePlayCore(bool loop)
    {
        if (_player.IsPlaying)
        {
            var wasLooping = _player.IsLooping;
            _player.Stop();
            // Shift+Space while playing once switches to looping rather than stopping.
            if (loop && !wasLooping) StartLoop();
        }
        else if (loop) StartLoop();
        else _player.Play(false);
    }

    /// <summary>Loops the marked part when there are marks, the whole sound otherwise.</summary>
    private void StartLoop()
    {
        if (HasMarks)
        {
            var (s, e) = MarkedRange();
            _player.PlayRange(s, e, true);
            Say("Loop marked part");
        }
        else
        {
            _player.Play(true);
            Say("Loop");
        }
        Refresh();
    }

    // ---------- trim marks ----------

    private bool HasMarks => _markStart != null || _markEnd != null;

    /// <summary>The marked stretch, with a missing start or end filled in as the sound's edges.</summary>
    private (double Start, double End) MarkedRange() => (_markStart ?? 0, _markEnd ?? _player.Seconds);

    /// <summary>
    /// Sets a mark where you are: mid-play, the point the speakers have
    /// reached; stopped, where you stopped. If the end lands before the start,
    /// the two swap and Dendrite says so, rather than leaving an empty stretch.
    /// </summary>
    private void SetMark(bool start)
    {
        if (_session.Current == null) { Say("No sound yet."); return; }
        var at = Math.Round(_player.Position, 3);
        if (start) _markStart = at; else _markEnd = at;
        _lastMarkIsStart = start;

        var swapped = "";
        if (_markStart is { } s && _markEnd is { } e && e <= s)
        {
            (_markStart, _markEnd) = (e, s);
            _lastMarkIsStart = !start;
            swapped = " That was before the other mark, so they swapped.";
        }
        Say($"{(start ? "Start" : "End")} {Num(at)}.{swapped}{MarkedLength()}");
        Refresh();
    }

    private string MarkedLength()
    {
        if (_markStart == null || _markEnd == null) return "";
        var (s, e) = MarkedRange();
        return $" Marked {Num(e - s)} seconds.";
    }

    /// <summary>
    /// Moves the last mark set by delta seconds, never past the other mark or
    /// the sound's edges, and plays a snippet so you hear where it now falls:
    /// from the start mark onward, or leading up to the end mark.
    /// </summary>
    private void NudgeMark(double delta)
    {
        if (!HasMarks) { Say("No marks. Left bracket marks the start, right bracket the end."); return; }
        // If only one mark exists, nudge that one whatever was set last.
        var isStart = _markStart != null && (_lastMarkIsStart || _markEnd == null);
        var len = _player.Seconds;
        double at;
        if (isStart)
        {
            var limit = (_markEnd ?? len) - 0.01;
            at = Math.Round(Math.Clamp(_markStart!.Value + delta, 0, limit), 3);
            _markStart = at;
            _player.Preview(at, Math.Min(at + SnippetSeconds, _markEnd ?? len));
        }
        else
        {
            var limit = (_markStart ?? 0) + 0.01;
            at = Math.Round(Math.Clamp(_markEnd!.Value + delta, limit, len), 3);
            _markEnd = at;
            _player.Preview(Math.Max(at - SnippetSeconds, _markStart ?? 0), at);
        }
        Say(Num(at));
        Refresh();
    }

    private void PlayMarked(bool loop)
    {
        if (_session.Current == null) { Say("No sound yet."); return; }
        if (!HasMarks) { Say("No marks. Left bracket marks the start, right bracket the end."); return; }
        var (s, e) = MarkedRange();
        try { _player.PlayRange(s, e, loop); } catch (Exception ex) { Say("Can't play: " + ex.Message); }
        Refresh();
    }

    private void TrimToMarks()
    {
        if (Busy()) return;
        if (_session.Current == null) { Say("No sound yet."); return; }
        if (!HasMarks) { Say("Set marks first. Left bracket marks the start, right bracket the end."); return; }
        var (s, e) = MarkedRange();
        if (s <= 0.0005 && e >= _player.Seconds - 0.0005) { Say("The marks cover the whole sound, so there's nothing to trim."); return; }
        _ = Render(Catalog.Trim, new[] { s, e }, $"{Num(s)} to {Num(e)} seconds");
    }

    private void RemoveMarked()
    {
        if (Busy()) return;
        if (_session.Current == null) { Say("No sound yet."); return; }
        if (!HasMarks) { Say("Set marks first. Left bracket marks the start, right bracket the end."); return; }
        var (s, e) = MarkedRange();
        if (s <= 0.0005 && e >= _player.Seconds - 0.0005) { Say("The marks cover the whole sound. Removing it would leave nothing."); return; }
        _ = Render(Catalog.Remove, new[] { s, e }, $"{Num(s)} to {Num(e)} seconds");
    }

    /// <summary>
    /// Forgets the marks. Returns a sentence to add to whatever is being said
    /// when they existed, so dropping them is never silent.
    /// </summary>
    private string ClearMarks(bool speak)
    {
        if (!HasMarks)
        {
            if (speak) Say("No marks to clear.");
            return "";
        }
        _markStart = _markEnd = null;
        if (speak) Say("Marks cleared.");
        Refresh();
        return " Marks cleared.";
    }

    private string MarksWords()
    {
        if (!HasMarks) return "No marks";
        var s = _markStart is { } a ? $"start {Num(a)}" : "start at the beginning";
        var e = _markEnd is { } b ? $"end {Num(b)}" : "end at the end";
        return $"Marks: {s}, {e}.{MarkedLength()}";
    }

    private void StopOrCancel()
    {
        if (_work != null) { _work.Cancel(); Say("Cancelled " + _workName); return; }
        if (_player.IsPlaying) { _player.Stop(); Refresh(); }
    }

    private void NudgePitch(int semitones) => SetPitch(_player.Semitones + semitones);

    private void SetPitch(double semitones)
    {
        _player.Semitones = semitones;
        Say(PitchWords(_player.Semitones));
        Refresh();
    }

    private static string PitchWords(double s) => s switch
    {
        0 => "Pitch 0",
        > 0 => $"Up {Num(s)}",
        _ => $"Down {Num(-s)}",
    };

    private void ApplyPitch()
    {
        var s = _player.Semitones;
        if (s == 0) { Say("The pitch preview is at 0, so there's nothing to apply."); return; }
        _ = Render(Catalog.TransposeSpectrum, new[] { s },
            $"{(s > 0 ? "up" : "down")} {Num(Math.Abs(s))} semitones",
            after: () => _player.Semitones = 0, title: "Pitch");
    }

    // ---------- processes ----------

    private void RunProcess(ProcessDef def)
    {
        if (Busy()) return;
        if (def.Kind != ProcessKind.Generator && _session.Current == null)
        {
            Say("Open or generate a sound first.");
            return;
        }
        _player.Stop();

        double[] values;
        if (def.Params.Count == 0)
        {
            values = Array.Empty<double>();
        }
        else
        {
            using var dlg = new ProcessDialog(def, _player, _session, _speech, GeneratorRate());
            if (dlg.ShowDialog(this) != DialogResult.OK) { Refresh(); return; }
            values = dlg.Values;
        }
        _ = Render(def, values, Summarise(def, values));
    }

    /// <summary>Runs a process on the whole sound, adds the result as a version, and plays it.</summary>
    private async Task Render(ProcessDef def, double[] values, string settings, Action? after = null, string? title = null)
    {
        if (Busy()) return;
        _player.Stop();
        var cts = _work = new CancellationTokenSource();
        _workName = def.Name;
        Say($"Working on {def.Name}. Escape cancels.");
        Refresh();
        var output = _session.NewPath();
        try
        {
            await Engine.RenderAsync(def, _session.Current?.Path, values, output, GeneratorRate(), cts.Token);
            var from = _session.CurrentBranch;
            var fromIndex = _session.CurrentIndex;
            var v = _session.Add(output, title ?? def.Name, settings, out var started);
            _player.Load(v.Path);
            after?.Invoke();
            // Applying after an undo used to drop the versions ahead; now they stay
            // in their branch, and this one starts a new branch. Say so, so the
            // branch it lands in is never a surprise.
            var lost = started == null ? ""
                : $" You'd gone back, so this started branch {started.Number}, from branch {from!.Number} version {fromIndex}. The later versions are still in branch {from.Number}.";
            // The marks were times in the old sound; in the new one they'd point at the wrong place.
            var marks = ClearMarks(speak: false);
            Say($"{def.Name} done. {_session.Where}, {Seconds()}.{lost}{marks}{LoudnessNote()}");
            _player.Play(false);
        }
        catch (OperationCanceledException) { /* said when Escape was pressed */ }
        catch (Exception ex)
        {
            // A failed run never makes a version, so the sound is as it was.
            try { File.Delete(output); } catch { }
            Say($"{def.Name} didn't work. {Engine.Explain(def, values, ex)} Nothing changed.");
        }
        finally
        {
            _work = null;
            _workName = null;
            Refresh();
        }
    }

    private bool Busy()
    {
        if (_work == null) return false;
        Say($"Still working on {_workName}. Escape cancels.");
        return true;
    }

    private static string Summarise(ProcessDef def, double[] values)
    {
        if (values.Length == 0) return "";
        var parts = def.Params.Select((p, i) => $"{p.Label.ToLowerInvariant()} {(p.Choices != null ? p.Say(values[i]) : Num(values[i]))}");
        return string.Join(", ", parts);
    }

    private int GeneratorRate()
    {
        var r = _session.Current != null ? _player.Format.SampleRate : 44100;
        return GeneratorRates.Contains(r) ? r : 44100;
    }

    // ---------- undo ----------

    private void Undo() => Step(_session.Undo(), "Undo", "Nothing to undo.");
    private void Redo() => Step(_session.Redo(), "Redo", "Nothing to redo.");

    private void Step(SoundVersion? v, string verb, string none)
    {
        if (Busy()) return;
        if (v == null) { Say(none); return; }
        _player.Stop();
        _player.Load(v.Path);
        var marks = ClearMarks(speak: false);
        Say($"{verb}. {_session.Where}, {v.Description}. {Seconds()}.{marks}{LoudnessNote()}");
        Refresh();
    }

    // ---------- history and branches ----------

    /// <summary>
    /// Control+H: the history list. Enter on a branch's newest version goes
    /// there; Enter on an older one makes it version 0 of a new branch.
    /// </summary>
    private void ShowHistory()
    {
        if (Busy()) return;
        if (_session.Current == null) { Say("No sound yet, so no history."); return; }
        _player.Stop();
        Refresh();
        using var history = new HistoryForm(_session, _speech);
        if (history.ShowDialog(this) != DialogResult.OK || history.ChosenBranch is not { } b)
        {
            Say($"Back to {_session.Where}.");
            _summary.Focus();
            return;
        }
        var index = history.ChosenIndex;
        string said;
        if (index == b.All.Count - 1)
        {
            var already = ReferenceEquals(b, _session.CurrentBranch) && index == _session.CurrentIndex;
            var v = _session.GoTo(b, index);
            said = already ? $"Still on {_session.Where}, {v.Description}." : $"{_session.Where}, {v.Description}.";
        }
        else
        {
            var nb = _session.BranchFrom(b, index);
            said = $"Branch {nb.Number}, from branch {b.Number} version {index}. This is its version 0, {nb.All[0].Description}. What you apply now goes in branch {nb.Number}.";
        }
        _player.Load(_session.Current!.Path);
        var marks = ClearMarks(speak: false);
        Say($"{said} {Seconds()}.{marks}{LoudnessNote()}");
        _summary.Focus();
        Refresh();
    }

    // ---------- speaking and showing the state ----------

    private void SpeakInfo() => Say(_session.Current == null ? "No sound yet." : $"{_session.SourceName}. {Describe()} {MarksWords()}");

    /// <summary>
    /// Said after loading a version that would be too loud to play as it is.
    /// Playback is turned down by exactly the overshoot; the file is untouched.
    /// </summary>
    private string LoudnessNote()
    {
        var broken = _player.BrokenSamples == 0 ? ""
            : $" {_player.BrokenSamples} of its samples are broken, not numbers at all; they play as silence.";
        var db = _player.SafetyCutDb;
        if (db <= 0) return broken;
        return broken + $" It peaks {Num(Math.Max(1, Math.Round(db)))} decibels over full scale, so it plays that much quieter. The file is unchanged; Normalise fixes it for good.";
    }

    private string Seconds() => $"{Num(Math.Round(_player.Seconds, 2))} seconds";

    private string Describe()
    {
        var v = _session.Current!;
        var f = _player.Format;
        var ch = f.Channels switch { 1 => "mono", 2 => "stereo", var n => $"{n} channels" };
        return $"{_session.Where}, {v.Description}, {_session.SaveState}. {Seconds()}, {ch}, {f.SampleRate} hertz.";
    }

    public override void Refresh()
    {
        _undo.Enabled = _session.CanUndo;
        _redo.Enabled = _session.CanRedo;
        var v = _session.Current;
        Text = v == null ? "Dendrite" : $"{_session.SourceName} - Dendrite";
        if (v == null)
        {
            _summary.Text = "No sound. Control O opens one; Alt G opens generators.";
        }
        else
        {
            var state = _work != null ? $"Working on {_workName}"
                : _player.IsPlaying ? (_player.IsLooping ? "Looping" : "Playing") : "Stopped";
            _summary.Text = string.Join(Environment.NewLine,
                $"{_session.SourceName}",
                Describe(),
                PitchWords(_player.Semitones) + " (preview)",
                MarksWords(),
                state);
        }
        base.Refresh();
    }

    private void ShowKeys() => MessageBox.Show(this, string.Join(Environment.NewLine,
        "Space: play or stop",
        "Shift+Space: loop or stop",
        "Alt+Up, Alt+Down: preview pitch a semitone up or down",
        "Alt+Home: reset the pitch preview",
        "Control+Enter: apply the pitch preview as a new version",
        "Escape: stop, or cancel a process that is running",
        "Control+O: open from Places, where sounds play as you arrow and Control+F searches every sound folder at once (F1 there for its keys)",
        "Control+Shift+O: open with the Windows file dialog.  Control+S: save the current version as a new file",
        "Control+Z, Control+Y: undo and redo versions",
        "Control+H: history. Arrow through the versions and each one plays; Enter on an older one",
        "starts a new branch from it. Applying an effect after undoing also starts a new branch,",
        "so nothing you've done is ever dropped.",
        "Control+Shift+Backspace: start over from the original, after a warning",
        "Control+I: say what the sound is",
        "",
        "Scrubbing (no marks set): Left and Right step a tenth of a second and play a",
        "short slice there (Shift: a whole second). Hold to move fast. Silence sounds silent.",
        "The time is said when you stop, and [ or ] marks the spot you scrubbed to.",
        "",
        "Trimming: while it plays, [ marks the start and ] the end, where you hear them.",
        "With marks set, Left and Right nudge the last mark 10 ms (Shift: 100 ms) and play a snippet.",
        "Control+Space plays the marked part; Shift+Space loops it.",
        "Control+T trims to the marks. Delete removes the marked part. Backslash clears the marks.",
        "Effect menus: Alt+G generators, Alt+T time, Alt+S spectral, Alt+D distort,",
        "Alt+C echo and reverb, Alt+R grain, Alt+L filter, Alt+M modulate, Alt+X extend, Alt+V volume",
        "",
        "In a process's settings: arrow a value and it auditions a few seconds",
        "of the sound from where you last stopped. F5 auditions now.",
        "F4 plays the same few seconds without the effect, to compare with F5.",
        "Enter applies to the whole sound. Escape throws it away."), "Dendrite keys");

    private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Windows shutting down can't wait on a question; everything else asks.
        if (e.CloseReason != CloseReason.WindowsShutDown && !OfferToSave("closing"))
            e.Cancel = true;
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _work?.Cancel();
        _player.Dispose();
        _session.Dispose();
        base.OnFormClosed(e);
    }
}
