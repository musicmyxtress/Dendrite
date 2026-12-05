using NAudio.Wave;

namespace Dendrite.Cdp;

/// <summary>
/// Renders a process to a file. Every run gets its own empty folder and only
/// short relative file names, because CDP dislikes spaces in paths and
/// refuses to overwrite an existing output. The folder is removed afterwards,
/// whether the run worked, failed or was cancelled.
/// </summary>
public static class Engine
{
    public static async Task RenderAsync(ProcessDef def, string? input, double[] values, string output,
        int generatorSampleRate, CancellationToken token)
    {
        var work = Path.Combine(Path.GetTempPath(), "Dendrite", "run-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(work);
        try
        {
            if (def.Files != null)
                foreach (var (name, text) in def.Files(values))
                    File.WriteAllText(Path.Combine(work, name), text);

            if (def.Kind == ProcessKind.Generator)
            {
                var (prog, args) = def.Build(null, "out.wav", WithRate(values, generatorSampleRate));
                await CdpRunner.RunAsync(prog, args, work, token);
            }
            else
            {
                if (input == null) throw new CdpException("Open or generate a sound first.");
                CopyForCdp(input, Path.Combine(work, "in.wav"));

                if (def.Kind == ProcessKind.Wave)
                {
                    var (prog, args) = def.Build("in.wav", "out.wav", values);
                    await CdpRunner.RunAsync(prog, args, work, token);
                    await GatherSeriesAsync("out.wav", work, token);
                }
                else
                {
                    await PerChannelAsync(def, values, work, ChannelCount(input), token);
                }
            }

            var result = Path.Combine(work, "out.wav");
            if (!File.Exists(result)) throw new CdpException($"{def.Name} finished but made no sound file.");
            File.Move(result, output, overwrite: true);
        }
        finally
        {
            try { Directory.Delete(work, recursive: true); } catch { /* a killed program may still hold a file */ }
        }
    }

    /// <summary>
    /// Mono processes on a sound with any channel count: housekeep splits
    /// in.wav into in_c1.wav, in_c2.wav..., each channel runs at the same
    /// time, and submix interleaves the results into out.wav.
    /// </summary>
    private static async Task PerChannelAsync(ProcessDef def, double[] values, string work, int channels, CancellationToken token)
    {
        if (channels == 1)
        {
            await MonoAsync(def, values, "in.wav", "out.wav", "m", work, token);
            return;
        }

        await CdpRunner.RunAsync("housekeep", new[] { "chans", "2", "in.wav" }, work, token);
        var outs = Enumerable.Range(1, channels).Select(c => $"out_c{c}.wav").ToArray();
        await Task.WhenAll(Enumerable.Range(1, channels).Select(c =>
            MonoAsync(def, values, $"in_c{c}.wav", outs[c - 1], $"c{c}", work, token)));
        await CdpRunner.RunAsync("submix", new[] { "interleave" }.Concat(outs).Append("out.wav"), work, token);
    }

    private static async Task MonoAsync(ProcessDef def, double[] values, string inWav, string outWav, string tag,
        string work, CancellationToken token)
    {
        if (def.Kind == ProcessKind.MonoWave)
        {
            var (prog, args) = def.Build(inWav, outWav, values);
            await CdpRunner.RunAsync(prog, args, work, token);
            await GatherSeriesAsync(outWav, work, token);
            return;
        }

        // Spectral: into the frequency domain, process there, and back.
        string a = $"{tag}_a.ana", b = $"{tag}_b.ana";
        await CdpRunner.RunAsync("pvoc", new[] { "anal", "1", inWav, a }, work, token);
        var (p, pargs) = def.Build(a, b, values);
        await CdpRunner.RunAsync(p, pargs, work, token);
        await CdpRunner.RunAsync("pvoc", new[] { "synth", b, outWav }, work, token);
    }

    /// <summary>
    /// A few CDP programs (cantor, for one) write a numbered series instead of
    /// the file they were asked for: out0.wav, out1.wav and on. Their help
    /// doesn't say so. When that happens, join the series in number order into
    /// the expected name, so to the rest of Dendrite it's one sound like any other.
    /// </summary>
    private static async Task GatherSeriesAsync(string outWav, string work, CancellationToken token)
    {
        if (File.Exists(Path.Combine(work, outWav))) return;
        var stem = Path.GetFileNameWithoutExtension(outWav);
        var series = Directory.EnumerateFiles(work, stem + "*.wav")
            .Select(Path.GetFileName)
            .Select(n => (Name: n!, Digits: Path.GetFileNameWithoutExtension(n)![stem.Length..]))
            .Where(x => x.Digits.Length > 0 && x.Digits.All(char.IsDigit))
            .OrderBy(x => int.Parse(x.Digits))
            .Select(x => x.Name)
            .ToList();
        if (series.Count == 0) return;
        if (series.Count == 1) { File.Move(Path.Combine(work, series[0]), Path.Combine(work, outWav)); return; }
        await CdpRunner.RunAsync("sfedit", new[] { "join" }.Concat(series).Append(outWav), work, token);
    }

    /// <summary>
    /// Which of the process's settings a range error is about. CDP counts its
    /// own parameters, which don't always line up with Dendrite's (a generator's
    /// list includes the sample rate and channel count), so the reported value
    /// decides: the setting holding that value, preferring CDP's position for it.
    /// </summary>
    public static int? SettingFor(ProcessDef def, double[] values, CdpRangeException r)
    {
        bool Holds(int i) => i >= 0 && i < def.Params.Count && i < values.Length
            && Math.Abs(values[i] - r.Value) <= Math.Max(1e-4, Math.Abs(r.Value) * 1e-4);
        if (Holds(r.Parameter - 1)) return r.Parameter - 1;
        var matches = Enumerable.Range(0, Math.Min(def.Params.Count, values.Length)).Where(Holds).ToList();
        return matches.Count == 1 ? matches[0] : null;
    }

    /// <summary>A failure as a sentence: range errors name the setting and the allowed limit.</summary>
    public static string Explain(ProcessDef def, double[] values, Exception ex)
    {
        if (ex is CdpRangeException r && SettingFor(def, values, r) is int i)
        {
            var p = def.Params[i];
            var unit = p.Unit.Length > 0 && !p.Unit.Contains(' ') ? " " + p.Unit : "";
            return r.Value < r.Min
                ? $"{p.Label} can't go below {CdpRunner.Num(r.Min)}{unit} for this sound."
                : $"{p.Label} can't go above {CdpRunner.Num(r.Max)}{unit} for this sound.";
        }
        return ex.Message;
    }

    /// <summary>
    /// Copies the sound CDP will read, with broken float samples (NaN and
    /// infinity) set to zero. Several CDP programs hang forever on them:
    /// distort's wavecycle search never finds the next zero crossing, because
    /// every comparison with NaN is false. Dendrite already plays those samples as
    /// silence, so zero is what she heard. Huge but real values pass through
    /// untouched: they're slag, not breakage, and CDP copes with them.
    /// Returns how many samples were zeroed.
    /// </summary>
    public static int CopyForCdp(string source, string dest)
    {
        var d = File.ReadAllBytes(source);
        var fixedCount = 0;
        if (d.Length >= 12 && Tag(d, 0) == "RIFF" && Tag(d, 8) == "WAVE")
        {
            var isFloat32 = false;
            for (var pos = 12; pos + 8 <= d.Length;)
            {
                var id = Tag(d, pos);
                var size = (int)Math.Min(BitConverter.ToUInt32(d, pos + 4), (uint)(d.Length - pos - 8));
                var body = pos + 8;
                if (id == "fmt " && size >= 16)
                {
                    var format = BitConverter.ToUInt16(d, body);
                    var bits = BitConverter.ToUInt16(d, body + 14);
                    if (format == 0xFFFE && size >= 26) format = BitConverter.ToUInt16(d, body + 24); // extensible: sub-format
                    isFloat32 = format == 3 && bits == 32;
                }
                else if (id == "data" && isFloat32)
                {
                    for (var k = body; k + 4 <= body + size; k += 4)
                    {
                        if (float.IsFinite(BitConverter.ToSingle(d, k))) continue;
                        d[k] = d[k + 1] = d[k + 2] = d[k + 3] = 0;
                        fixedCount++;
                    }
                }
                pos = body + size + (size & 1);
            }
        }
        File.WriteAllBytes(dest, d);
        if (fixedCount > 0) Log.Write($"zeroed {fixedCount} broken samples before CDP");
        return fixedCount;
    }

    private static string Tag(byte[] d, int at) => System.Text.Encoding.ASCII.GetString(d, at, 4);

    private static int ChannelCount(string path)
    {
        using var r = new WaveFileReader(path);
        return r.WaveFormat.Channels;
    }

    /// <summary>Generators get the sample rate appended after their own values.</summary>
    private static double[] WithRate(double[] values, int rate) => values.Append(rate).ToArray();
}
