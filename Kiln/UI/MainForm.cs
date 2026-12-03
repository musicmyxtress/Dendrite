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
        Controls.Add(menu);

        var file = new ToolStripMenuItem("&File");
        file.DropDownItems.Add(Item("&Open...", Keys.Control | Keys.O, OpenFile));
        file.DropDownItems.Add(Item("&Save as...", Keys.Control | Keys.S, SaveAs));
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

    private void SaveAs()
    {
        var v = _session.Current;
        if (v == null) { Say("Nothing to save yet."); return; }
        using var dlg = new SaveFileDialog
        {
            Title = "Save the current version as",
            Filter = "WAV file|*.wav",
            FileName = (_session.SourceName ?? "sound") + " edit.wav",
            InitialDirectory = _lastFolder ?? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
            OverwritePrompt = true,
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            File.Copy(v.Path, dlg.FileName, overwrite: true);
            _lastFolder = Path.GetDirectoryName(dlg.FileName);
            Say("Saved as " + Path.GetFileNameWithoutExtension(dlg.FileName));
        }
        catch (Exception ex) { Say("Couldn't save: " + ex.Message); }
    }

    // ---------- playing ----------

    private void TogglePlay(bool loop)
    {
        if (_session.Current == null) { Say("No sound yet. Control O opens one."); return; }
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
        return $"Version {v.Number}, {v.Description}. {Seconds()}, {ch}, {f.SampleRate} hertz.";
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
        "Control+I: say what the sound is",
        "Alt+G, Alt+T, Alt+S, Alt+D: generators, time, spectral and distort menus",
        "",
        "In a process's settings: arrow a value and it auditions a few seconds",
        "of the sound from where you last stopped. F5 auditions now.",
        "Enter applies to the whole sound. Escape throws it away."), "Kiln keys");

    private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _work?.Cancel();
        _player.Dispose();
        _session.Dispose();
        base.OnFormClosed(e);
    }
}
