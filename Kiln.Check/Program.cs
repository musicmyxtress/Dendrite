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
Console.WriteLine(failures == 0 ? "ALL PASSED" : $"{failures} FAILED");
return failures;

static string Info(string path)
{
    using var r = new AudioFileReader(path);
    float peak = 0; var buf = new float[8192]; int n;
    while ((n = r.Read(buf, 0, buf.Length)) > 0) for (var i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(buf[i]));
    return $"{r.WaveFormat.Channels} ch, {r.TotalTime.TotalSeconds:0.00} s, peak {peak:0.00}";
}
