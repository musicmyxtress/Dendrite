using NAudio.Wave;

namespace Kiln.Cdp;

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
        var work = Path.Combine(Path.GetTempPath(), "Kiln", "run-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(work);
        try
        {
            if (def.Kind == ProcessKind.Generator)
            {
                var (prog, args) = def.Build(null, "out.wav", WithRate(values, generatorSampleRate));
                await CdpRunner.RunAsync(prog, args, work, token);
            }
            else
            {
                if (input == null) throw new CdpException("Open or generate a sound first.");
                File.Copy(input, Path.Combine(work, "in.wav"));

                if (def.Kind == ProcessKind.Wave)
                {
                    var (prog, args) = def.Build("in.wav", "out.wav", values);
                    await CdpRunner.RunAsync(prog, args, work, token);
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
            return;
        }

        // Spectral: into the frequency domain, process there, and back.
        string a = $"{tag}_a.ana", b = $"{tag}_b.ana";
        await CdpRunner.RunAsync("pvoc", new[] { "anal", "1", inWav, a }, work, token);
        var (p, pargs) = def.Build(a, b, values);
        await CdpRunner.RunAsync(p, pargs, work, token);
        await CdpRunner.RunAsync("pvoc", new[] { "synth", b, outWav }, work, token);
    }

    private static int ChannelCount(string path)
    {
        using var r = new WaveFileReader(path);
        return r.WaveFormat.Channels;
    }

    /// <summary>Generators get the sample rate appended after their own values.</summary>
    private static double[] WithRate(double[] values, int rate) => values.Append(rate).ToArray();
}
