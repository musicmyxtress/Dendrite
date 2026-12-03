using System.Globalization;
using Kiln.Audio;
using Kiln.Cdp;
using Kiln.Speech;

namespace Kiln.UI;

/// <summary>
/// Kiln's one window: a menu bar and a read-only summary of the sound, which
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

    public MainForm(SpeechManager speech, string? openAtStart)
    {
        _speech = speech;
        Text = "Kiln";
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

        var menu = new MenuStrip();
        MainMenuStrip = menu;
        menu.MenuActivate += (_, _) => _inMenu = true;
        menu.MenuDeactivate += (_, _) => _inMenu = false;
        Controls.Add(menu);

        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.Add(Item("&Open...", Keys.Control | Keys.O, OpenFile));
        file.DropDownItems.Add(Item("&Save as...", Keys.Control | Keys.S, () => SaveAs()));
        file.DropDownItems.Add(Item("Start &over from the original...", Keys.Control | Keys.Shift | Keys.Back, StartOver));
        file.DropDownItems.Add(new ToolStripSeparator());
        file.DropDownItems.Add(Item("E&xit", Keys.Alt | Keys.F4, Close));

        var edit = new ToolStripMenuItem("&Edit");
        _undo = Item("&Undo", Keys.Control | Keys.Z, Undo);
        _redo = Item("&Redo", Keys.Control | Keys.Y, Redo);
        edit.DropDownItems.AddRange(new ToolStripItem[] { _undo, _redo });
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
                Say($"CDP isn't installed where Kiln expects it, {CdpRunner.ProgramsFolder}. Processes won't work.");
            else if (openAtStart != null) Open(openAtStart);
            else Say("Kiln. Press Control O to open a sound, or Alt G for generators.");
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
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void Say(string text) => _speech.Speak(text, true);

    // ---------- files ----------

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
            Say($"{_session.SourceName}. {Describe()}");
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
            $"Start over? This drops all {count} version{(count == 1 ? "" : "s")} and goes back to the original {_session.SourceName}.{unsaved} This can't be undone.",
            "Start over", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
        if (answer != DialogResult.Yes) { Say("Kept everything."); return; }

        _player.Stop();
        _player.Semitones = 0;
        _session.StartOver();
        _player.Load(_session.Current.Path);
        Say($"Started over. {count} version{(count == 1 ? "" : "s")} cleared. Back to the original, {Seconds()}.");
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
            if (loop && !wasLooping) { _player.Play(true); Say("Loop"); }
        }
        else
        {
            _player.Play(loop);
            if (loop) Say("Loop");
        }
        Refresh();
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
            $"pitch {(s > 0 ? "up" : "down")} {Num(Math.Abs(s))} semitones",
            after: () => _player.Semitones = 0);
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
    private async Task Render(ProcessDef def, double[] values, string description, Action? after = null)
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
            var v = _session.Add(output, description, out var dropped);
            _player.Load(v.Path);
            after?.Invoke();
            var lost = dropped > 0 ? $" The {dropped} undone version{(dropped == 1 ? " was" : "s were")} dropped." : "";
            Say($"{def.Name} done. Version {v.Number}, {Seconds()}.{lost}");
            _player.Play(false);
        }
        catch (OperationCanceledException) { /* said when Escape was pressed */ }
        catch (Exception ex) { Say(ex.Message); }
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
        if (values.Length == 0) return def.Name.ToLowerInvariant();
        var parts = def.Params.Select((p, i) => $"{p.Label.ToLowerInvariant()} {Num(values[i])}");
        return $"{def.Name.ToLowerInvariant()}, {string.Join(", ", parts)}";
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
        Say($"{verb}. Version {v.Number}, {v.Description}. {Seconds()}.");
        Refresh();
    }

    // ---------- speaking and showing the state ----------

    private void SpeakInfo() => Say(_session.Current == null ? "No sound yet." : $"{_session.SourceName}. {Describe()}");

    private string Seconds() => $"{Num(Math.Round(_player.Seconds, 2))} seconds";

    private string Describe()
    {
        var v = _session.Current!;
        var f = _player.Format;
        var ch = f.Channels switch { 1 => "mono", 2 => "stereo", var n => $"{n} channels" };
        return $"Version {v.Number}, {v.Description}, {_session.SaveState}. {Seconds()}, {ch}, {f.SampleRate} hertz.";
    }

    public override void Refresh()
    {
        _undo.Enabled = _session.CanUndo;
        _redo.Enabled = _session.CanRedo;
        var v = _session.Current;
        Text = v == null ? "Kiln" : $"{_session.SourceName} - Kiln";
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
        "Control+O: open.  Control+S: save the current version as a new file",
        "Control+Z, Control+Y: undo and redo versions",
        "Control+Shift+Backspace: start over from the original, after a warning",
        "Control+I: say what the sound is",
        "Alt+G, Alt+T, Alt+S, Alt+D: generators, time, spectral and distort menus",
        "",
        "In a process's settings: arrow a value and it auditions a few seconds",
        "of the sound from where you last stopped. F5 auditions now.",
        "Enter applies to the whole sound. Escape throws it away."), "Kiln keys");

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
