// Runs every catalog process the way Dendrite does, on a stereo sound opened through
// Session (so the float-WAV conversion is exercised too), and reports each result.
using Dendrite.Audio;
using Dendrite.Cdp;
using NAudio.Wave;
using Dendrite.Library;

// "-- places": a read-only timing of indexing the real places (not part of the check).
if (args.Contains("gate"))
{
    using var gs = new Session();
    var gv = gs.Open(Path.Combine(Path.GetTempPath(), "dendrite-check-source.wav"));
    var gate = Catalog.All.First(d => d.Name == "Gate");
    var said = new Dictionary<string, int>();
    for (var i = 0; i < 40; i++)
    {
        try { await Engine.RenderAsync(gate, gv.Path, new[] { -40.0 }, gs.NewPath(), 44100, CancellationToken.None); said["worked"] = said.GetValueOrDefault("worked") + 1; }
        catch (Exception ex) { said[ex.Message] = said.GetValueOrDefault(ex.Message) + 1; }
    }
    foreach (var (k, n) in said) Console.WriteLine($"{n} x {k}");
    return 0;
}

if (args.Contains("places"))
{
    var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    var roots = new List<string> { Path.Combine(docs, "Tonic Library", "Samples") };
    roots.AddRange(SoundFolders.Present.Select(f => f.Path));
    roots.AddRange(new[] { Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), Path.Combine(home, "Downloads"), Environment.GetFolderPath(Environment.SpecialFolder.Desktop), docs });
    roots = roots.Where(Directory.Exists).Select(r => Path.GetFullPath(r).TrimEnd('\\')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    var total = System.Diagnostics.Stopwatch.StartNew();
    foreach (var r in roots)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ix = new SoundIndex(r, roots.Where(o => o.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase)));
        await ix.BuildAsync();
        var kicks = ix.Search(SoundName.ParseQuery("kick"), r).Count;
        Console.WriteLine($"{r,-60} {ix.Count,7} sounds {sw.ElapsedMilliseconds,6} ms   kick: {kicks}");
    }
    Console.WriteLine($"all places: {total.ElapsedMilliseconds} ms");
    return 0;
}

var src = Path.Combine(Path.GetTempPath(), "dendrite-check-source.wav");
var fmt = WaveFormat.CreateIeeeFloatWaveFormat(44100, 2);
using (var w = new WaveFileWriter(src, new WaveFormat(44100, 16, 2)))
    for (var i = 0; i < 44100 * 3; i++)
    {
        w.WriteSample((float)(0.4 * Math.Sin(2 * Math.PI * 220 * i / 44100.0)));
        w.WriteSample((float)(0.4 * Math.Sin(2 * Math.PI * 330 * i / 44100.0)));
    }

using var session = new Session();
var v0 = session.Open(src);
Console.WriteLine($"opened -> {Info(v0.Path)}");
var failures = 0;
foreach (var def in Catalog.All)
{
    var values = def.Params.Select(p => p.Default).ToArray();
    var outPath = session.NewPath();
    var sw = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        await Engine.RenderAsync(def, v0.Path, values, outPath, 44100, CancellationToken.None);
        var heard = new Player();
        heard.Load(outPath);
        if (heard.Peak < 0.001) { failures++; Console.WriteLine($"FAIL {def.Name,-24} buried: peak {heard.Peak:0.000000}, {Info(outPath)}"); }
        else Console.WriteLine($"OK   {def.Name,-24} {sw.ElapsedMilliseconds,5} ms  {Info(outPath)}");
    }
    catch (CdpException ex) when (def.Name == "Gate" && ex.Message.Contains("gateable"))
    {
        // A steady tone has nothing quiet to gate: CDP refusing is the right answer.
        Console.WriteLine($"OK   {def.Name,-24} refused as expected on a steady tone: {ex.Message}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL {def.Name,-24} {ex.Message}");
    }
}
// The tones are what their names say. CDP's own labels are crossed (its "sawtooth"
// is a triangle), so measure: a sawtooth has a strong 2nd harmonic, a triangle none.
{
    double SecondHarmonic(string toneName)
    {
        var def = Catalog.All.First(d => d.Name == toneName);
        var path = session.NewPath();
        Engine.RenderAsync(def, null, def.Params.Select(q => q.Default).ToArray(), path, 44100, CancellationToken.None).GetAwaiter().GetResult();
        using var r = new AudioFileReader(path);
        var buf = new float[r.WaveFormat.SampleRate * r.WaveFormat.Channels];
        var n = r.Read(buf, 0, buf.Length) / r.WaveFormat.Channels;
        double Level(double hz)
        {
            double re = 0, im = 0;
            for (var k = 0; k < n; k++) { var x = buf[k * r.WaveFormat.Channels]; var ph = 2 * Math.PI * hz * k / r.WaveFormat.SampleRate; re += x * Math.Cos(ph); im += x * Math.Sin(ph); }
            return Math.Sqrt(re * re + im * im);
        }
        return Level(440) / Level(220); // the tones default to 220 Hz
    }
    var saw = SecondHarmonic("Sawtooth tone");
    var tri = SecondHarmonic("Triangle tone");
    Expect(saw > 0.3 && tri < 0.05, $"sawtooth has a 2nd harmonic ({saw:0.00} of the fundamental), triangle doesn't ({tri:0.00})");
}
// Scrubbing: the cursor stays where the slice starts, and moving it doesn't stop a slice.
{
    var sp = new Player();
    sp.Load(v0.Path);
    sp.Scrub(1.0, 0.15);
    var afterSlice = sp.Position;
    sp.MoveCursor(1.1);
    var stillPlaying = sp.IsPlaying;
    var moved = sp.Position;
    Thread.Sleep(400);
    Expect(Math.Abs(afterSlice - 1.0) < 1e-9 && Math.Abs(moved - 1.1) < 1e-9 && stillPlaying && Math.Abs(sp.Position - 1.1) < 1e-9,
        $"scrub cursor: {afterSlice:0.00} after slice, {moved:0.00} after moving, slice kept playing: {stillPlaying}, {sp.Position:0.00} once it ends");
    sp.PlayRange(0.5, 3, false);
    sp.MoveCursor(2.5); // a real play owns the position
    Thread.Sleep(300);
    var during = sp.Position;
    sp.Stop();
    Expect(during > 0.6 && during < 1.2, $"a real play's position isn't moved by the scrub cursor: {during:0.00}");
    sp.Dispose();
}
// CDP's progress counter shares a line with its reason; only the reason is spoken.
foreach (var raw in new[] { "0 min 17.83 secERROR: Buffer overflow: cycle(set) too long at 23.777234 secs.",
                            "0 min  0.00 sec\r0 min  0.00 secERROR: cycle_search exceeds buffer size.\n" })
{
    var said = CdpRunner.Sentence(CdpRunner.Explain(raw));
    Expect(!said.Contains(" sec") || said.Contains("secs."), $"progress cut from CDP's reason: \"{said}\"");
}
// Every process names itself the way the CDP manual does.
{
    var unnamed = Catalog.All.Where(d => d.CdpName.Length == 0).Select(d => d.Name).ToList();
    if (unnamed.Count > 0) { failures++; Console.WriteLine($"FAIL no manual name: {string.Join(", ", unnamed)}"); }
    string Named(string n) => Catalog.All.First(d => d.Name == n).CdpName;
    foreach (var (dendrite, cdp) in new[] { ("Shuffle the spectrum", "blur shuffle"), ("Stadium echo", "modify revecho mode 3"), ("Blur", "blur blur"), ("Weave the spectrum", "blur weave"), ("Tremolo", "tremolo mode 1") })
    {
        var ok = Named(dendrite) == cdp;
        if (!ok) failures++;
        Console.WriteLine($"{(ok ? "OK  " : "FAIL")} manual name of {dendrite}: {Named(dendrite)}");
    }
    Console.WriteLine("manual names: " + string.Join("; ", Catalog.All.Select(d => $"{d.Name} = {d.CdpName}")));
}
// Player.Read must also read what CDP wrote, and an excerpt must be writable.
var p = new Player();
p.Load(v0.Path);
var ex1 = Path.Combine(session.Folder, "excerpt.wav");
p.WriteExcerpt(ex1, 2);
Console.WriteLine($"excerpt -> {Info(ex1)}");
// Save state and Start over, on a session of its own.
void Expect(bool ok, string what) { if (!ok) failures++; Console.WriteLine($"{(ok ? "OK  " : "FAIL")} {what}"); }
using (var s = new Session())
{
    var orig = s.Open(src);
    Expect(!s.CurrentIsUnsaved && s.SaveState == "unchanged", "fresh open is not unsaved work");
    var files = new List<string>();
    for (var i = 1; i <= 3; i++)
    {
        var path = s.NewPath();
        File.Copy(orig.Path, path);
        files.Add(path);
        s.Add(path, $"step {i}");
    }
    Expect(s.CurrentIsUnsaved && s.SaveState == "not saved", "three steps in: current is unsaved");
    s.MarkSaved(@"C:\somewhere\bell edit.wav");
    Expect(!s.CurrentIsUnsaved && s.SaveState == "saved as bell edit", "after save: saved as bell edit");
    s.Undo();
    Expect(s.CurrentIsUnsaved, "undo off the saved version: unsaved again");
    var dropped = s.StartOver();
    Expect(dropped == 3, $"start over drops 3 versions (got {dropped})");
    Expect(s.Current!.OnDisk && s.Current.Number == 0 && !s.CanRedo && !s.CanUndo, "start over lands on the original, no undo or redo");
    Expect(files.All(f => !File.Exists(f)), "dropped versions' files are deleted");
    Expect(File.Exists(s.Current.Path), "the original's copy is kept");
    Expect(s.StartOver() == 0, "start over at the original does nothing");
}
// Branches: nothing is dropped by going back and working again.
using (var s = new Session())
{
    var orig = s.Open(src);
    Expect(s.Current!.HistoryLine == "0. " + Path.GetFileName(src), $"version 0 is the file name ({s.Current.HistoryLine})");
    string Step()
    {
        var path = s.NewPath();
        File.Copy(orig.Path, path);
        return path;
    }
    for (var i = 1; i <= 5; i++) s.Add(Step(), "Blur", $"amount {i}");
    Expect(s.Current!.HistoryLine == "5. Blur, amount 5", $"later versions name the effect ({s.Current.HistoryLine})");
    var trunk = s.CurrentBranch!;
    var five = s.Current;

    // Enter on an older version: version 3 becomes version 0 of branch 2.
    var b2 = s.BranchFrom(trunk, 3);
    Expect(b2.Number == 2 && s.CurrentIndex == 0 && s.Current!.Path == trunk.All[3].Path && s.Current.Number == 0,
        "branching from version 3 makes it version 0 of branch 2, same file");
    Expect(s.Where == "Branch 2, version 0", $"where says the branch ({s.Where})");
    Expect(trunk.All.Count == 6, "branch 1 keeps all its versions");
    Expect(ReferenceEquals(s.BranchFrom(trunk, 3), b2) && s.Branches.Count == 2, "branching again from the same spot reuses the empty branch");
    s.Add(Step(), "Shred", "chunk 0.1", out var started);
    Expect(started == null && s.Current!.Number == 1 && b2.All.Count == 2, "applying in a branch adds its version 1");

    // Undo then apply: starts branch 3 instead of dropping branch 2's version 1.
    s.Undo();
    s.Add(Step(), "Reverse", "", out started);
    Expect(started?.Number == 3 && started.GrewFrom == b2 && started.GrewAt == 0 && b2.All.Count == 2,
        "applying after undo starts a new branch and drops nothing");
    Expect(started!.Words == "Branch 3, from branch 2 version 0, 1 change", $"branch words ({started.Words})");

    // Saving a version marks the same sound saved in every branch that holds it.
    s.GoTo(trunk, 3);
    s.MarkSaved(@"C:\somewhere	hree.wav");
    s.GoTo(b2, 0);
    Expect(!s.CurrentIsUnsaved, "a branch's version 0 shares its source's saved state");
    Expect(ReferenceEquals(s.GoTo(trunk, 5), five), "go to returns to the newest version untouched");

    var all = s.Branches.SelectMany(b => b.All).Select(v => v.Path).Distinct().Where(p => p != orig.Path).ToList();
    Expect(s.StartOver() == 7 && s.Branches.Count == 1 && all.All(f => !File.Exists(f)), "start over drops every branch and its files");
}
using (var g = new Session())
{
    var path = g.NewPath();
    File.Copy(src, path);
    g.Add(path, "sine tone");
    Expect(g.CurrentIsUnsaved, "a generated first sound counts as unsaved");
}

// Two sessions made in the same instant must not share (and so delete) a folder.
{
    var a = new Session();
    var b = new Session();
    var bv = b.Open(src);
    a.Dispose();
    Expect(a.Folder != b.Folder && File.Exists(bv.Path), "disposing one session leaves another's files alone");
    b.Dispose();
}

// A setting CDP rejects as out of range becomes a sentence naming the setting.
{
    var shred = Catalog.All.First(d => d.Name == "Shred");
    var bad = new[] { 3.0, 0.01 };
    try
    {
        await Engine.RenderAsync(shred, v0.Path, bad, session.NewPath(), 44100, CancellationToken.None);
        Expect(false, "shred with a 0.01 s chunk should be refused");
    }
    catch (CdpRangeException r)
    {
        var which = Engine.SettingFor(shred, bad, r);
        var said = Engine.Explain(shred, bad, r);
        Expect(which == 1, $"range error maps to Chunk length (got {which?.ToString() ?? "none"})");
        // The floor depends on the sample rate (0.016 at 48 kHz, 0.017 at 44.1), so check the shape.
        Expect(said.StartsWith("Chunk length can't go below 0.01") && said.EndsWith("seconds for this sound."), $"says: {said}");
    }
}

// Ear safety: a file far over full scale plays turned down, and broken samples count as broken.
{
    var hot = Path.Combine(session.Folder, "hot.wav");
    using (var w = new WaveFileWriter(hot, WaveFormat.CreateIeeeFloatWaveFormat(44100, 1)))
        for (var i = 0; i < 4410; i++) w.WriteSample((float)(4.0 * Math.Sin(i * 0.1)));
    var hp = new Player();
    hp.Load(hot);
    Expect(Math.Abs(hp.Peak - 4) < 0.01 && Math.Abs(hp.SafetyCutDb - 12.5) < 0.3, $"a 4x-hot file plays {hp.SafetyCutDb:0.0} dB down");
    hp.Load(v0.Path);
    Expect(hp.SafetyCutDb == 0, "a normal file isn't turned down");
    var inf = Path.Combine(session.Folder, "inf.wav");
    using (var w = new WaveFileWriter(inf, WaveFormat.CreateIeeeFloatWaveFormat(44100, 1)))
        for (var i = 0; i < 4410; i++) w.WriteSample(i == 100 ? float.PositiveInfinity : i == 200 ? float.NaN : (float)(0.5 * Math.Sin(i * 0.1)));
    hp.Load(inf);
    Expect(hp.BrokenSamples == 2 && Math.Abs(hp.Peak - 0.5) < 0.01 && hp.SafetyCutDb == 0, $"broken samples are counted, not measured: {hp.BrokenSamples} broken, peak {hp.Peak:0.00}");

    // distort hung forever on a Shred version full of NaN; CDP must get zeros instead.
    var holes = Path.Combine(session.Folder, "holes.wav");
    using (var w = new WaveFileWriter(holes, WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)))
        for (var i = 0; i < 88200; i++) w.WriteSample(i / 2000 % 3 == 1 ? float.NaN : (float)(0.5 * Math.Sin(i * 0.05)));
    var multiply = Catalog.All.First(d => d.Name == "Multiply wavecycles");
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    var sw = System.Diagnostics.Stopwatch.StartNew();
    try
    {
        await Engine.RenderAsync(multiply, holes, new[] { 5.0 }, session.NewPath(), 44100, limit.Token);
        Expect(true, $"wavecycles on a sound with broken samples finishes ({sw.Elapsed.TotalSeconds:0.0} s)");
    }
    catch (OperationCanceledException) { Expect(false, "wavecycles on a sound with broken samples hung for 30 s"); }

    // Stadium echo came out ~65 dB down on a sound that swells up from near silence
    // (CDP's -n normaliser divides the wrong way). It must stay audible.
    var swell = Path.Combine(session.Folder, "swell.wav");
    using (var w = new WaveFileWriter(swell, WaveFormat.CreateIeeeFloatWaveFormat(44100, 2)))
        for (var i = 0; i < 44100 * 4; i++)
        {
            var env = Math.Pow(10, -6 + 6.0 * i / (44100 * 4)); // -120 dB up to full scale
            var s = (float)(env * Math.Sin(i * 0.05));
            w.WriteSample(s); w.WriteSample(s);
        }
    var stadium = Catalog.All.First(d => d.Name == "Stadium echo");
    var echoed = session.NewPath();
    await Engine.RenderAsync(stadium, swell, stadium.Params.Select(q => q.Default).ToArray(), echoed, 44100, CancellationToken.None);
    hp.Load(echoed);
    Expect(hp.Peak > 0.1, $"stadium echo on a swelling sound stays audible: peak {hp.Peak:0.0000}");
}

// Disk safety: with the limit lowered to 5 MB, a huge stretch is stopped with a sentence.
{
    var saved = CdpRunner.MaxRunBytes;
    CdpRunner.MaxRunBytes = 5_000_000;
    try
    {
        var stretch = Catalog.All.First(d => d.Name == "Time stretch");
        await Engine.RenderAsync(stretch, v0.Path, new[] { 200.0 }, session.NewPath(), 44100, CancellationToken.None);
        Expect(false, "a 200x stretch past the limit should be stopped");
    }
    catch (CdpException ex) { Expect(ex.Message.StartsWith("Stopped: the result passed"), $"disk guard: {ex.Message}"); }
    finally { CdpRunner.MaxRunBytes = saved; }
}

// Places: a place inside another is skipped by the outer one's index, so each sound has one home.
{
    var root = Path.Combine(Path.GetTempPath(), "dendrite-places-" + Guid.NewGuid().ToString("N")[..6]);
    Directory.CreateDirectory(Path.Combine(root, "Kicks"));
    Directory.CreateDirectory(Path.Combine(root, "Inner", "Snares"));
    Directory.CreateDirectory(Path.Combine(root, "node_modules"));
    File.Copy(src, Path.Combine(root, "Kicks", "Big_Kick_01.wav"));
    File.Copy(src, Path.Combine(root, "Inner", "Snares", "Kick_Snare_Layer.wav"));
    File.Copy(src, Path.Combine(root, "node_modules", "test_kick.wav"));
    var outer = new SoundIndex(root, new[] { Path.Combine(root, "Inner") });
    await outer.BuildAsync();
    var inner = new SoundIndex(Path.Combine(root, "Inner"));
    await inner.BuildAsync();
    var q = SoundName.ParseQuery("kick");
    Expect(outer.Search(q).Select(m => m.Sound.Name).SequenceEqual(new[] { "Big_Kick_01" }), $"outer place finds only its own kick, not the nested place's or node_modules' (got {string.Join(", ", outer.Search(q).Select(m => m.Sound.Name))})");
    Expect(inner.Search(q).Count == 1, "the nested place finds its own");
    Directory.Delete(root, true);
}

// Trim and remove, through CDP, on the 3-second stereo source.
using (var t = new Session())
{
    var o = t.Open(src);
    var trimmed = t.NewPath();
    await Engine.RenderAsync(Catalog.Trim, o.Path, new[] { 0.5, 1.5 }, trimmed, 44100, CancellationToken.None);
    var trimSecs = Secs(trimmed);
    Expect(Math.Abs(trimSecs - 1.0) < 0.02, $"trim 0.5 to 1.5 leaves 1 second (got {trimSecs:0.000})");
    var removed = t.NewPath();
    await Engine.RenderAsync(Catalog.Remove, o.Path, new[] { 0.5, 1.5 }, removed, 44100, CancellationToken.None);
    var remSecs = Secs(removed);
    Expect(Math.Abs(remSecs - 2.0) < 0.05, $"removing 0.5 to 1.5 leaves 2 seconds (got {remSecs:0.000})");
}

// Ranged playback: Position (from the device) stays inside the range, and
// stopping keeps it for the next mark. Needs a working output device.
{
    var rp = new Player();
    rp.Load(src);
    rp.PlayRange(1.0, 2.0, loop: true);
    Thread.Sleep(1500); // past one lap, so the loop has wrapped
    var pos = rp.Position;
    rp.Stop();
    Expect(pos >= 1.0 && pos <= 2.0, $"looping 1 to 2 s, position stays inside (got {pos:0.000})");
    Expect(Math.Abs(rp.LastPosition - pos) < 0.1, $"stop keeps the position (got {rp.LastPosition:0.000})");
    rp.Preview(0.2, 0.4);
    Thread.Sleep(300);
    rp.Stop();
    Expect(Math.Abs(rp.LastPosition - pos) < 0.1, "a nudge preview leaves the position alone");
}

// Tuning noise: Tune to notes and Tuned filter bank put noise's energy on the
// chosen note. A single note on A 220 must stand well above the semitones beside it.
// Then every chord and every progression must be accepted by CDP, and so must the
// fastest chord change (the longest note list Dendrite writes).
{
    var noiseDef = Catalog.All.First(d => d.Name == "Noise");
    var noise = session.NewPath();
    await Engine.RenderAsync(noiseDef, null, noiseDef.Params.Select(q => q.Default).ToArray(), noise, 44100, CancellationToken.None);
    double Level(string path, double hz)
    {
        using var r = new AudioFileReader(path);
        var ch = r.WaveFormat.Channels; var rate = r.WaveFormat.SampleRate;
        var buf = new float[rate * ch * 2];
        var n = r.Read(buf, 0, buf.Length) / ch;
        double re = 0, im = 0;
        for (var k = rate / 2; k < n; k++) { var ph = 2 * Math.PI * hz * k / rate; re += buf[k * ch] * Math.Cos(ph); im += buf[k * ch] * Math.Sin(ph); }
        return Math.Sqrt(re * re + im * im);
    }
    foreach (var name in new[] { "Tune to notes", "Tuned filter bank" })
    {
        var def = Catalog.All.First(d => d.Name == name);
        var v = def.Params.Select(q => q.Default).ToArray();
        v[0] = 57; v[1] = 1; // A below middle C, single note
        var outPath = session.NewPath();
        await Engine.RenderAsync(def, noise, v, outPath, 44100, CancellationToken.None);
        var on = Level(outPath, 220);
        var off = Math.Max(Level(outPath, 207.65), Level(outPath, 233.08));
        Expect(on > 4 * off, $"{name} puts noise on A 220: {on / Math.Max(off, 1e-9):0.0} times the semitones beside it");

        var bad = new List<string>();
        async Task Try(string what, Action<double[]> set)
        {
            var w = def.Params.Select(q => q.Default).ToArray();
            set(w);
            try { await Engine.RenderAsync(def, noise, w, session.NewPath(), 44100, CancellationToken.None); }
            catch (Exception ex) { bad.Add($"{what}: {ex.Message}"); }
        }
        for (var c = 1; c <= Harmony.Chords.Length; c++) { var cc = c; await Try(Harmony.Chords[c - 1], w => { w[1] = cc; w[2] = Harmony.Progressions.Length; w[3] = 0.25; }); }
        for (var g = 1; g <= Harmony.Progressions.Length; g++) { var gg = g; await Try(Harmony.Progressions[g - 1], w => { w[1] = Harmony.Chords.Length; w[2] = gg; w[3] = 0.25; w[4] = 0.5; }); }
        await Try("fastest change", w => { w[2] = 9; w[3] = 0.01; });
        await Try("top and bottom notes", w => { w[0] = 127; w[1] = 2; w[2] = 8; });
        await Try("bottom note", w => { w[0] = 0; w[1] = 15; w[2] = 11; });
        Expect(bad.Count == 0, $"{name} takes every chord, progression and extreme: {(bad.Count == 0 ? "all" : string.Join("; ", bad))}");
    }
}

// Dialog keys: Page Up/Down ten steps, Alt+Up/Down a tenth of a step, Home/End
// the ends of the range. Keys go through the dialog's own key handling (the
// modifier state can't be faked with a posted message, so it's called directly).
{
    string? seen = null;
    var t = new Thread(() =>
    {
        using var sp = new Dendrite.Speech.SpeechManager(); // never initialised: silent
        using var pl = new Player();
        using var se = new Session();
        IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(k => All(k).Prepend(k));
        string Run(string name, params Keys[] keys)
        {
            using var dlg = new Dendrite.UI.ProcessDialog(Catalog.All.First(d => d.Name == name), pl, se, sp, 44100)
                { StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-3000, -3000), ShowInTaskbar = false };
            dlg.Show();
            var box = All(dlg).OfType<NumericUpDown>().First();
            box.Focus();
            Application.DoEvents();
            var cmd = typeof(Form).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            var got = new List<string>();
            foreach (var k in keys)
            {
                var m = new Message();
                cmd.Invoke(dlg, new object[] { m, k });
                got.Add(box.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            dlg.Close();
            return string.Join(" ", got);
        }
        seen = Run("Low pass", Keys.PageUp, Keys.Alt | Keys.Up, Keys.Alt | Keys.Down, Keys.PageDown, Keys.End, Keys.PageUp, Keys.Home, Keys.PageDown)
             + " | " + Run("Tune to notes", Keys.Alt | Keys.Up, Keys.Alt | Keys.Up, Keys.PageUp);
    });
    t.SetApartmentState(ApartmentState.STA);
    t.Start();
    t.Join();
    Expect(seen == "1100 1101 1100 1000 20000 20000 20 20 | 48.1 48.2 58.2", $"dialog jump keys: {seen}");
}

// F5 during a slow audition with the same settings lets it finish rather than
// starting over (pressing it again used to restart the wait every time).
{
    string? seen = null;
    var t = new Thread(() =>
    {
        using var sp = new Dendrite.Speech.SpeechManager();
        using var pl = new Player();
        using var se = new Session();
        se.Open(src);
        pl.Load(src);
        var def = Catalog.All.First(d => d.Name == "Harmonic resonator");
        using var dlg = new Dendrite.UI.ProcessDialog(def, pl, se, sp, 44100)
            { StartPosition = FormStartPosition.Manual, Location = new System.Drawing.Point(-3000, -3000), ShowInTaskbar = false };
        dlg.Show();
        IEnumerable<Control> All(Control c) => c.Controls.Cast<Control>().SelectMany(k => All(k).Prepend(k));
        var wasAuto = Dendrite.Prefs.Current.AuditionAsIChange;
        All(dlg).OfType<CheckBox>().First().Checked = false; // F5 only; the remembered choice is put back below
        var boxes = All(dlg).OfType<NumericUpDown>().ToList();
        boxes[0].Value = 30; boxes[2].Value = 16000; // many harmonics: a slow render
        var f = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var now = typeof(Dendrite.UI.ProcessDialog).GetMethod("AuditionNow", f)!;
        var started = typeof(Dendrite.UI.ProcessDialog).GetField("_runStarted", f)!;
        var running = typeof(Dendrite.UI.ProcessDialog).GetField("_runValues", f)!;
        now.Invoke(dlg, null);
        var first = (DateTime)started.GetValue(dlg)!;
        var until = DateTime.Now.AddSeconds(0.5);
        while (DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(10); }
        var busy = running.GetValue(dlg) != null;
        now.Invoke(dlg, null);
        var kept = (DateTime)started.GetValue(dlg)! == first;
        until = DateTime.Now.AddSeconds(90);
        while (running.GetValue(dlg) != null && DateTime.Now < until) { Application.DoEvents(); Thread.Sleep(10); }
        var played = pl.IsPlaying;
        pl.Stop();
        All(dlg).OfType<CheckBox>().First().Checked = wasAuto;
        dlg.Close();
        seen = $"busy {busy}, kept {kept}, played {played}";
    });
    t.SetApartmentState(ApartmentState.STA);
    t.Start();
    t.Join();
    Expect(seen == "busy True, kept True, played True", $"second F5 lets a slow audition finish: {seen}");
}

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");

static double Secs(string path)
{
    using var r = new AudioFileReader(path);
    return r.TotalTime.TotalSeconds;
}
return failures;

static string Info(string path)
{
    using var r = new AudioFileReader(path);
    float peak = 0; var buf = new float[8192]; int n;
    while ((n = r.Read(buf, 0, buf.Length)) > 0) for (var i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(buf[i]));
    return $"{r.WaveFormat.Channels} ch, {r.TotalTime.TotalSeconds:0.00} s, peak {peak:0.00}";
}
