using System.Globalization;

namespace Dendrite.Cdp;

/// <summary>
/// How a process meets CDP. Most of CDP's spectral and distortion programs
/// only accept mono, so Dendrite hides that: it splits a stereo sound into its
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

/// <summary>
/// One setting in a process's dialog: a number with a range, or, when Choices
/// is set, a list of named options whose value is the 1-based position of the
/// chosen one (so "Minor" is heard, not "5").
/// </summary>
public sealed record ParamDef(
    string Label,
    double Min,
    double Max,
    double Default,
    double Step,
    int Decimals = 0,
    string Unit = "",
    bool IsDuration = false,
    IReadOnlyList<string>? Choices = null)
{
    /// <summary>The value as it should be said: the option's name for a choice, else the number.</summary>
    public string Say(double value) =>
        Choices != null && value >= 1 && value <= Choices.Count ? Choices[(int)value - 1] : ProcessDef.N(value);
}

/// <summary>
/// One CDP process as Dendrite shows it: a menu name, its settings, and how to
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

    /// <summary>
    /// Text files the command line names (a weave's step list, say), written into
    /// the run's folder before CDP starts. Null for most processes.
    /// </summary>
    public Func<double[], IEnumerable<(string Name, string Text)>>? Files { get; init; }

    /// <summary>
    /// The process's name in the CDP manual, such as "blur shuffle" or
    /// "modify revecho mode 3", read off its own command line so it can't
    /// drift from what Dendrite actually runs.
    /// </summary>
    public string CdpName
    {
        get
        {
            try
            {
                var values = Params.Select(p => p.Default).Append(44100).ToArray(); // generators read the rate last
                var (prog, args) = Build(Kind == ProcessKind.Generator ? null : "in.wav", "out.wav", values);
                var name = prog;
                // One-job programs repeat their own name ("tremolo tremolo 1") and the manual
                // says it once; families like blur keep it ("blur blur" is a real entry).
                if (args.Length > 0 && !args[0].Contains('.') && !(args[0] == prog && OneJob.Contains(prog))) name += " " + args[0];
                if (args.Length > 1 && args[1].Length <= 2 && args[1].All(char.IsDigit)) name += " mode " + args[1];
                return name;
            }
            catch { return ""; }
        }
    }

    private static readonly HashSet<string> OneJob = new()
    {
        "caltrain", "superaccu", "selfsim", "glisten", "specfold", "distshift", "distwarp", "quirk", "scramble",
        "clip", "tremolo", "newdelay", "tunevary", "bounce", "hover", "gate", "constrict", "rmverb",
    };

    /// <summary>A number as CDP wants it: invariant culture, no exponent.</summary>
    public static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
}
