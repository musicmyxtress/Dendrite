using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Dendrite.Cdp;

/// <summary>A CDP program that failed, with a message fit to speak.</summary>
public class CdpException : Exception
{
    public CdpException(string message) : base(message) { }
}

/// <summary>
/// CDP refused a setting as out of range. Many of CDP's ranges depend on the
/// sound itself (a chunk can't be longer than half the sound, say), so they
/// can only be learned by asking. CDP numbers its parameters from 1.
/// </summary>
public sealed class CdpRangeException : CdpException
{
    public CdpRangeException(string message, int parameter, double value, double min, double max) : base(message)
    {
        Parameter = parameter;
        Value = value;
        Min = min;
        Max = max;
    }

    public int Parameter { get; }
    public double Value { get; }
    public double Min { get; }
    public double Max { get; }
}

/// <summary>
/// Runs one CDP command-line program and waits for it. CDP programs never
/// open a window: they read an input file, write an output file, print
/// progress times ("0 min  1.98 sec") while they work, and exit 0 on success.
/// Called with the wrong arguments they print their usage text and exit 255,
/// so a non-zero exit always becomes a CdpException carrying whatever CDP
/// said, minus the progress noise.
/// </summary>
public static class CdpRunner
{
    /// <summary>
    /// Where the CDP programs live. The DENDRITE_CDP environment variable
    /// overrides the default install (KILN_CDP, from before the rename, still works).
    /// </summary>
    public static string ProgramsFolder { get; } =
        Environment.GetEnvironmentVariable("DENDRITE_CDP") is { Length: > 0 } env ? env
        : Environment.GetEnvironmentVariable("KILN_CDP") is { Length: > 0 } old ? old
        : @"C:\CDPR8\_cdp\_cdprogs";

    public static bool Installed => File.Exists(Path.Combine(ProgramsFolder, "modify.exe"));

    // Progress lines and the version banner say nothing useful when a run fails.
    private static readonly Regex Progress = new(@"\d+ min\s+[\d.]+ sec", RegexOptions.Compiled);
    private static readonly Regex Noise =new(@"^\s*(\d+ min\s+[\d.]+ sec|CDP Release.*)\s*$", RegexOptions.Compiled);

    /// <summary>
    /// Runs program (e.g. "blur") with the given arguments in workDir.
    /// Cancelling kills the program, so a slow render stops at once.
    /// </summary>
    /// <summary>
    /// Runs a CDP program, trying again if it crashes. Some CDP programs
    /// (gate, on Dendrite's float files) crash now and then on the very same
    /// input: about 1 run in 13 in testing, never twice running. A crash says
    /// nothing, so it's told apart from a refusal by its Windows exit code.
    /// Files the crashed run left behind are removed first, since CDP won't
    /// write over an existing file.
    /// </summary>
    public static async Task RunAsync(string program, IEnumerable<string> args, string workDir, CancellationToken token)
    {
        var argList = args.ToList();
        for (var attempt = 1; ; attempt++)
        {
            var before = new HashSet<string>(Directory.EnumerateFiles(workDir), StringComparer.OrdinalIgnoreCase);
            try
            {
                await RunOnceAsync(program, argList, workDir, token);
                return;
            }
            catch (CdpCrashException) when (attempt < 3)
            {
                Log.Write($"cdp {program} crashed, trying again ({attempt})");
                foreach (var f in Directory.EnumerateFiles(workDir).Where(f => !before.Contains(f)))
                    try { File.Delete(f); } catch { /* still held */ }
            }
        }
    }

    /// <summary>Windows' codes for a program that crashed (access violation and its kin all start 0xC).</summary>
    private static bool IsCrash(int exitCode) => (unchecked((uint)exitCode) & 0xF0000000) == 0xC0000000;

    private sealed class CdpCrashException : CdpException
    {
        public CdpCrashException(string message) : base(message) { }
    }

    private static async Task RunOnceAsync(string program, IEnumerable<string> args, string workDir, CancellationToken token)
    {
        var exe = Path.Combine(ProgramsFolder, program + ".exe");
        if (!File.Exists(exe))
            throw new CdpException($"Can't find the CDP program {program} in {ProgramsFolder}.");

        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = workDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        var output = new StringBuilder();
        using var proc = new Process { StartInfo = psi };
        proc.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        proc.Start();
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        // Disk safety: a setting like a 100000-times stretch can ask CDP for
        // hours of audio. Watch the run's folder and stop CDP once it passes
        // the limit, rather than let it fill the disk.
        using var tooBig = CancellationTokenSource.CreateLinkedTokenSource(token);
        var over = new System.Runtime.CompilerServices.StrongBox<bool>();
        var watch = WatchSizeAsync(workDir, tooBig, over);
        try
        {
            await proc.WaitForExitAsync(tooBig.Token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            if (!token.IsCancellationRequested && over.Value)
                throw new CdpException($"Stopped: the result passed {Size(MaxRunBytes)}, about {MinutesOfStereo(MaxRunBytes)} minutes of stereo sound. Try a smaller setting.");
            throw;
        }
        finally
        {
            tooBig.Cancel();
            try { await watch; } catch { /* cancelled */ }
        }

        // The async wait returns when the program exits, which can be before
        // its last lines of output have been read: a failing program's reason
        // is often exactly that last line. The plain wait drains the output.
        proc.WaitForExit();

        if (proc.ExitCode != 0)
        {
            string text;
            lock (output) text = output.ToString();
            Log.Write($"cdp {program} {string.Join(' ', psi.ArgumentList)} exited {proc.ExitCode}: {text.Trim()}");
            var range = RangeError.Match(text);
            if (range.Success
                && double.TryParse(range.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
                && double.TryParse(range.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var lo)
                && double.TryParse(range.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var hi))
            {
                throw new CdpRangeException($"A setting was out of range: {Num(v)}, where this sound allows {Num(lo)} to {Num(hi)}.",
                    int.Parse(range.Groups[1].Value), v, lo, hi);
            }
            var reason = Explain(text);
            if (reason.Length == 0 && IsCrash(proc.ExitCode))
                throw new CdpCrashException($"CDP's {program} crashed, three times running. It happens with some settings and sounds; try a small change.");
            throw new CdpException(reason.Length > 0 ? Sentence(reason) : $"CDP's {program} stopped without saying why (exit code {proc.ExitCode}).");
        }
    }

    /// <summary>The most disk one CDP run may use before Dendrite stops it.</summary>
    public static long MaxRunBytes { get; set; } = 2_000_000_000;

    private static string MinutesOfStereo(long bytes) => Num(Math.Round(bytes / (48000.0 * 2 * 4 * 60), bytes < 100_000_000 ? 1 : 0));

    private static string Size(long bytes) => bytes >= 1_000_000_000 ? $"{Num(bytes / 1e9)} gigabytes" : $"{Num(bytes / 1e6)} megabytes";

    private static async Task WatchSizeAsync(string dir, CancellationTokenSource stop, System.Runtime.CompilerServices.StrongBox<bool> over)
    {
        while (!stop.IsCancellationRequested)
        {
            await Task.Delay(500, stop.Token).ConfigureAwait(false);
            long total = 0;
            try { foreach (var f in new DirectoryInfo(dir).EnumerateFiles()) total += f.Length; }
            catch { continue; }
            if (total > MaxRunBytes)
            {
                over.Value = true;
                stop.Cancel();
                return;
            }
        }
    }

    // "Parameter[2] Value (0.010000) out of range (0.016000 to 1.020748)"
    private static readonly Regex RangeError = new(
        @"Parameter\[(\d+)\]\s*Value\s*\(\s*([-\d.eE+]+)\s*\)\s*out of range\s*\(\s*([-\d.eE+]+)\s*to\s*([-\d.eE+]+)\s*\)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    // CDP's shouted prefixes, which say nothing a listener needs.
    private static readonly Regex Shouting = new(@"\b(ERROR|INCORRECT USE|WARNING|CANNOT ACHIEVE TASK|INVALID DATA)\s*:?\s*", RegexOptions.Compiled);

    /// <summary>CDP's reason with a capital and a full stop, ready to speak after "Gate didn't work."</summary>
    internal static string Sentence(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return s;
        s = char.ToUpperInvariant(s[0]) + s[1..];
        return s.EndsWith('.') ? s : s + ".";
    }

    public static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The meaningful lines of CDP's output, joined into one short paragraph.</summary>
    internal static string Explain(string text)
    {
        // Progress times are overwritten in place with \r or backspaces, so the
        // reason can share a line with them: "0 min 17.83 secERROR: ...". Cut them anywhere.
        var lines = Progress.Replace(text.Replace('\b', '\n').Replace('\r', '\n'), "\n").Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !Noise.IsMatch(l))
            .Select(l => Shouting.Replace(l, "").Trim())
            .Where(l => l.Length > 0)
            .Take(4)
            .ToList();
        return string.Join(" ", lines);
    }
}
