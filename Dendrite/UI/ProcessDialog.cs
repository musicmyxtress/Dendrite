using Dendrite.Audio;
using Dendrite.Cdp;
using Dendrite.Speech;

namespace Dendrite.UI;

/// <summary>
/// The settings for one process, with live auditioning. Each setting is a
/// labelled spin box: arrow it, and a moment after you stop, Dendrite runs the
/// process on a few seconds of the sound (from where you last stopped
/// playing) and plays the result. Arrow again and the run in progress is
/// killed and a new one starts, so you hear your latest value. Auditions are
/// scratch files and never become versions. Enter applies the process to the
/// whole sound; Escape throws everything away.
///
/// Untick "Audition as I change settings" (Dendrite remembers it) and only F5
/// auditions. In a number box, Page Up and Down move ten steps, Alt+Up and
/// Down a tenth of a step, and Home and End go to the lowest and highest value.
///
/// F4 plays the same stretch without the effect, for A/B against F5.
/// </summary>
public sealed class ProcessDialog : Form
{
    private const int AuditionSeconds = 6;
    private const int GeneratorAuditionSeconds = 3;
    private const int SettleMs = 350;

    private readonly ProcessDef _def;
    private readonly Player _player;
    private readonly Session _session;
    private readonly SpeechManager _speech;
    private readonly int _generatorRate;
    // One entry per setting: a spin box, or null for a named choice (read from _choices instead).
    private readonly List<NumericUpDown?> _boxes = new();
    private readonly Dictionary<int, ComboBox> _choices = new();
    private readonly CheckBox _auto;
    private readonly System.Windows.Forms.Timer _settle = new() { Interval = SettleMs };
    private readonly List<string> _scratch = new();
    private CancellationTokenSource? _run;
    // The audition being rendered: its settings and when it started, so F5 with
    // the same settings lets it finish rather than starting over.
    private double[]? _runValues;
    private DateTime _runStarted;
    private readonly System.Windows.Forms.Timer _slow = new() { Interval = 1500 };
    private string? _excerpt;

    public double[] Values => _boxes.Select((b, i) => b != null ? (double)b.Value : _choices[i].SelectedIndex + 1).ToArray();

    public ProcessDialog(ProcessDef def, Player player, Session session, SpeechManager speech, int generatorRate)
    {
        _def = def;
        _player = player;
        _session = session;
        _speech = speech;
        _generatorRate = generatorRate;

        Text = def.Name;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        KeyPreview = true;

        var layout = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown,
            AutoSize = true,
            Padding = new Padding(12),
            WrapContents = false,
        };
        Controls.Add(layout);

        // The manual's name goes last, so the plain description is heard first.
        var manual = def.CdpName.Length > 0 ? $" In the CDP manual: {def.CdpName}." : "";
        layout.Controls.Add(new Label { Text = def.Description + manual, AutoSize = true, MaximumSize = new Size(420, 0) });

        foreach (var p in def.Params)
        {
            var unit = p.Unit.Length > 0 ? $" ({p.Unit})" : "";
            layout.Controls.Add(new Label { Text = p.Label + unit, AutoSize = true, Margin = new Padding(3, 10, 3, 0) });
            if (p.Choices != null)
            {
                // A list says the option's name as you arrow, where a spin box would only say its number.
                var list = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 260, AccessibleName = p.Label };
                list.Items.AddRange(p.Choices.ToArray<object>());
                list.SelectedIndex = (int)p.Default - 1;
                list.SelectedIndexChanged += (_, _) => { if (_auto!.Checked) { _settle.Stop(); _settle.Start(); } };
                _choices[_boxes.Count] = list;
                _boxes.Add(null);
                layout.Controls.Add(list);
                continue;
            }
            var box = new NumericUpDown
            {
                Minimum = (decimal)p.Min,
                Maximum = (decimal)p.Max,
                Value = (decimal)p.Default,
                Increment = (decimal)p.Step,
                DecimalPlaces = p.Decimals,
                Width = 160,
                AccessibleName = p.Label + (p.Unit.Length > 0 ? ", " + p.Unit : ""),
            };
            box.ValueChanged += (_, _) => { if (_auto!.Checked) { _settle.Stop(); _settle.Start(); } };
            _boxes.Add(box);
            layout.Controls.Add(box);
        }

        _auto = new CheckBox { Text = "&Audition as I change settings", Checked = Prefs.Current.AuditionAsIChange, AutoSize = true, Margin = new Padding(3, 12, 3, 3) };
        _auto.CheckedChanged += (_, _) =>
        {
            Prefs.Current.AuditionAsIChange = _auto.Checked;
            Prefs.Current.Save();
            if (!_auto.Checked) { _settle.Stop(); _speech.Speak("F5 auditions.", false); }
        };
        layout.Controls.Add(_auto);

        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0, 10, 0, 0) };
        var apply = new Button { Text = "A&pply", DialogResult = DialogResult.OK, AutoSize = true };
        var audition = new Button { Text = "Audition &now (F5)", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        audition.Click += (_, _) => AuditionNow();
        buttons.Controls.AddRange(new Control[] { apply, audition, cancel });
        layout.Controls.Add(buttons);
        AcceptButton = apply;
        CancelButton = cancel;

        _settle.Tick += (_, _) => { _settle.Stop(); StartAudition(); };
        // A long render is otherwise silent, which sounds like F5 did nothing.
        _slow.Tick += (_, _) => { _slow.Stop(); if (_runValues != null) _speech.Speak("Working.", false); };
    }

    /// <summary>
    /// Bigger and smaller moves in a number box, which Windows' own spin box
    /// doesn't have: Page Up/Down ten steps, Alt+Up/Down a tenth of a step (no
    /// finer than the box shows), Home/End to the ends of the range. Dendrite says
    /// the new value, since the screen reader doesn't know these keys move it.
    /// </summary>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Caught here, before a named-choice list sees it: F4 would open its drop-down.
        if (keyData == Keys.F4) { PlayOriginal(); return true; }
        var box = _boxes.FirstOrDefault(b => b != null && b.ContainsFocus);
        if (box != null)
        {
            var step = box.Increment;
            var fine = Math.Max(step / 10, (decimal)Math.Pow(10, -box.DecimalPlaces));
            decimal? to = keyData switch
            {
                Keys.PageUp => box.Value + step * 10,
                Keys.PageDown => box.Value - step * 10,
                Keys.Alt | Keys.Up => box.Value + fine,
                Keys.Alt | Keys.Down => box.Value - fine,
                Keys.Home => box.Minimum,
                Keys.End => box.Maximum,
                _ => null,
            };
            if (to is decimal v)
            {
                v = Math.Clamp(Math.Round(v, box.DecimalPlaces), box.Minimum, box.Maximum);
                box.Value = v;
                var end = v == box.Maximum ? ", highest" : v == box.Minimum ? ", lowest" : "";
                _speech.Speak(v.ToString(System.Globalization.CultureInfo.InvariantCulture) + end, true);
                return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F5) { e.Handled = true; AuditionNow(); }
        base.OnKeyDown(e);
    }

    /// <summary>F5 or the button: audition, unless this same audition is already being made.</summary>
    private void AuditionNow()
    {
        if (_runValues != null && _runValues.SequenceEqual(Values))
        {
            var secs = (int)Math.Round((DateTime.Now - _runStarted).TotalSeconds);
            _speech.Speak($"Still working, {secs} {(secs == 1 ? "second" : "seconds")}.", true);
            return;
        }
        StartAudition();
    }

    /// <summary>
    /// F4: the stretch auditions work on, as it is now (the current version),
    /// so F4 then F5 compares the sound without and with the effect. It runs
    /// nothing and stops any audition being made, which would otherwise cut in.
    /// </summary>
    private void PlayOriginal()
    {
        if (_def.Kind == ProcessKind.Generator) { _speech.Speak("Nothing to compare. This effect makes a new sound.", true); return; }
        if (_session.Current == null) { _speech.Speak("No sound open.", true); return; }
        _settle.Stop();
        if (_runValues != null) { _run?.Cancel(); _runValues = null; _slow.Stop(); }
        _player.PlayFile(Excerpt());
        Log.Write($"audition original: {_def.Name}");
    }

    /// <summary>The same few seconds every time the dialog auditions, written once.</summary>
    private string Excerpt()
    {
        if (_excerpt == null)
        {
            _excerpt = Track(_session.ScratchPath("excerpt"));
            _player.WriteExcerpt(_excerpt, AuditionSeconds);
        }
        return _excerpt;
    }

    private async void StartAudition()
    {
        _run?.Cancel();
        var cts = _run = new CancellationTokenSource();
        var values = Values;
        _runValues = values.ToArray(); // a copy: generators shorten values below
        var started = _runStarted = DateTime.Now;
        _slow.Stop();
        _slow.Start();
        Log.Write($"audition start: {_def.Name} [{string.Join(" ", values.Select(ProcessDef.N))}]");
        var outcome = "cancelled";
        try
        {
            string? input = null;
            if (_def.Kind == ProcessKind.Generator)
            {
                for (var i = 0; i < _def.Params.Count; i++)
                    if (_def.Params[i].IsDuration) values[i] = Math.Min(values[i], GeneratorAuditionSeconds);
            }
            else
            {
                if (_session.Current == null) { outcome = "no sound open"; _speech.Speak("Nothing to audition on. Open or generate a sound first.", true); return; }
                input = Excerpt();
            }

            var output = Track(_session.ScratchPath("result"));
            _player.Stop();
            await Engine.RenderAsync(_def, input, values, output, _generatorRate, cts.Token);
            if (cts.IsCancellationRequested || IsDisposed) return;
            _player.PlayFile(output);
            outcome = "played";
        }
        catch (OperationCanceledException) { /* a newer audition replaced this one */ }
        catch (CdpRangeException r) when (!cts.IsCancellationRequested && Engine.SettingFor(_def, values, r) is int i)
        {
            outcome = "out of range";
            FitToRange(i, r, values);
        }
        catch (Exception ex) when (!cts.IsCancellationRequested)
        {
            outcome = "failed: " + ex.Message;
            _speech.Speak(Engine.Explain(_def, values, ex), true);
        }
        finally
        {
            Log.Write($"audition {outcome} after {(DateTime.Now - started).TotalSeconds:0.0} s: {_def.Name}");
            if (cts == _run) { _runValues = null; _slow.Stop(); }
        }
    }

    /// <summary>
    /// CDP said a setting is out of range for this sound. The spin box learns
    /// the limit it broke (only that one: the other may depend on the sound's
    /// length, and the audition is only an excerpt), and moves inside it.
    /// Moving it changes the value, which auditions again, so you hear the
    /// nearest sound CDP will make rather than an error.
    /// </summary>
    private void FitToRange(int index, CdpRangeException r, double[] values)
    {
        var box = _boxes[index];
        var p = _def.Params[index];
        if (box == null) { _speech.Speak(Engine.Explain(_def, values, r), true); return; } // a named choice has no range to fit
        var scale = (decimal)Math.Pow(10, p.Decimals);
        if (r.Value < r.Min)
        {
            // Round up to what the box can show, so the next arrow press lands inside too.
            var min = Math.Ceiling((decimal)r.Min * scale) / scale;
            if (min <= box.Maximum) box.Minimum = min; // raises Value with it
        }
        else
        {
            var max = Math.Floor((decimal)r.Max * scale) / scale;
            if (max >= box.Minimum) box.Maximum = max; // lowers Value with it
        }
        var now = box.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        _speech.Speak($"{Engine.Explain(_def, values, r)} Set to {now}.", true);
    }

    private string Track(string path)
    {
        _scratch.Add(path);
        return path;
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _settle.Stop();
        _slow.Stop();
        _run?.Cancel();
        _player.Stop();
        foreach (var f in _scratch)
            try { File.Delete(f); } catch { /* may still be open; the session folder goes later anyway */ }
        base.OnFormClosed(e);
    }
}
