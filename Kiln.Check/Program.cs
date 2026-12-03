// Runs every catalog process the way Kiln does, on a stereo sound opened through
// Session (so the float-WAV conversion is exercised too), and reports each result.
using Kiln.Audio;
using Kiln.Cdp;
using NAudio.Wave;

var src = Path.Combine(Path.GetTempPath(), "kiln-check-source.wav");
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
        Console.WriteLine($"OK   {def.Name,-24} {sw.ElapsedMilliseconds,5} ms  {Info(outPath)}");
    }
    catch (Exception ex)
    {
        failures++;
        Console.WriteLine($"FAIL {def.Name,-24} {ex.Message}");
    }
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
using (var g = new Session())
{
    var path = g.NewPath();
    File.Copy(src, path);
    g.Add(path, "sine tone");
    Expect(g.CurrentIsUnsaved, "a generated first sound counts as unsaved");
}

Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures;

static string Info(string path)
{
    using var r = new AudioFileReader(path);
    float peak = 0; var buf = new float[8192]; int n;
    while ((n = r.Read(buf, 0, buf.Length)) > 0) for (var i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(buf[i]));
    return $"{r.WaveFormat.Channels} ch, {r.TotalTime.TotalSeconds:0.00} s, peak {peak:0.00}";
}
