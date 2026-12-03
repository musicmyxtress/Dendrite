using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Kiln.Cdp;

/// <summary>A CDP program that failed, with a message fit to speak.</summary>
public sealed class CdpException : Exception
{
    public CdpException(string message) : base(message) { }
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
    /// <summary>Where the CDP programs live. KILN_CDP overrides the default install.</summary>
    public static string ProgramsFolder { get; } =
        Environment.GetEnvironmentVariable("KILN_CDP") is { Length: > 0 } env ? env : @"C:\CDPR8\_cdp\_cdprogs";

    public static bool Installed => File.Exists(Path.Combine(ProgramsFolder, "modify.exe"));

    // Progress lines and the version banner say nothing useful when a run fails.
    private static readonly Regex Noise = new(@"^\s*(\d+ min\s+[\d.]+ sec|CDP Release.*)\s*$", RegexOptions.Compiled);

    /// <summary>
    /// Runs program (e.g. "blur") with the given arguments in workDir.
    /// Cancelling kills the program, so a slow render stops at once.
    /// </summary>
    public static async Task RunAsync(string program, IEnumerable<string> args, string workDir, CancellationToken token)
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

        try
        {
            await proc.WaitForExitAsync(token);
        }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch { /* already gone */ }
            throw;
        }

        if (proc.ExitCode != 0)
        {
            string text;
            lock (output) text = output.ToString();
            throw new CdpException($"{program} failed: {Explain(text)}");
        }
    }

    /// <summary>The meaningful lines of CDP's output, joined into one short paragraph.</summary>
    private static string Explain(string text)
    {
        var lines = text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !Noise.IsMatch(l))
            .Take(4)
            .ToList();
        return lines.Count == 0 ? "it gave no reason." : string.Join(" ", lines);
    }
}
