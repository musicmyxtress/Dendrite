using System.Globalization;

namespace Kiln.Cdp;

/// <summary>
/// How a process meets CDP. Most of CDP's spectral and distortion programs
/// only accept mono, so Kiln hides that: it splits a stereo sound into its
/// channels, runs the process on each, and interleaves them back.
/// </summary>
public enum ProcessKind
{
    /// <summary>Works straight on a sound file of any channel count.</summary>
    Wave,
    /// <summary>Works on a sound file, but only a mono one: run per channel.</summary>
    MonoWave,
    /// <summary>Works on spectral (.ana) data: analyse, process, resynthesise, per channel.</summary>
    Spectral,
    /// <summary>Makes a sound from nothing; no input file.</summary>
    Generator,
}

/// <summary>One setting in a process's dialog: a number with a range.</summary>
public sealed record ParamDef(
    string Label,
    double Min,
    double Max,
    double Default,
    double Step,
    int Decimals = 0,
    string Unit = "",
    bool IsDuration = false);

/// <summary>
/// One CDP process as Kiln shows it: a menu name, its settings, and how to
/// build the command line. Build gets the input and output file names (input
/// is null for generators) and the chosen values, in the order of Params, and
/// returns the program name and its arguments.
/// </summary>
public sealed class ProcessDef
{
    public required string Name { get; init; }
    public required string Menu { get; init; }
    public required ProcessKind Kind { get; init; }
    public IReadOnlyList<ParamDef> Params { get; init; } = Array.Empty<ParamDef>();
    public required Func<string?, string, double[], (string Program, string[] Args)> Build { get; init; }

    /// <summary>A short line said when the dialog opens, so the process is known before its settings.</summary>
    public string Description { get; init; } = "";

    /// <summary>A number as CDP wants it: invariant culture, no exponent.</summary>
    public static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
}
