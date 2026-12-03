using static Kiln.Cdp.ProcessDef;

namespace Kiln.Cdp;

/// <summary>
/// The processes Kiln offers, hand-written for this first version. Every
/// command line here was checked against the program's own usage text. Later
/// this list can be generated from Soundshaper's process grid and cdparams.
/// </summary>
public static class Catalog
{
    public const string Generators = "&Generators";
    public const string Time = "&Time";
    public const string Spectral = "&Spectral";
    public const string Distort = "&Distort";

    /// <summary>The menu order of the process menus.</summary>
    public static readonly string[] Menus = { Generators, Time, Spectral, Distort };

    private static ProcessDef Tone(string name, int mode, string description) => new()
    {
        Name = name,
        Menu = Generators,
        Kind = ProcessKind.Generator,
        Description = description,
        Params = new ParamDef[]
        {
            new("Length", 0.1, 60, 3, 0.5, 1, "seconds", IsDuration: true),
            new("Frequency", 20, 8000, 220, 10, 0, "hertz"),
            new("Level", 0.05, 1, 0.7, 0.05, 2),
        },
        // synth wave mode outfile sr chans dur freq -aamp; the rate comes last (see Engine).
        Build = (_, o, v) => ("synth", new[] { "wave", mode.ToString(), o, N(v[3]), "1", N(v[0]), N(v[1]), "-a" + N(v[2]) }),
    };

    public static readonly ProcessDef TransposeSpectrum = new()
    {
        Name = "Transpose, keep length",
        Menu = Spectral,
        Kind = ProcessKind.Spectral,
        Description = "Moves the pitch without changing the length.",
        Params = new ParamDef[] { new("Transposition", -24, 24, 7, 1, 2, "semitones") },
        Build = (i, o, v) => ("repitch", new[] { "transpose", "3", i!, o, N(v[0]) }),
    };

    /// <summary>Keeps only the marked part. Values: start, end (seconds). Driven by the marks, not a dialog.</summary>
    public static readonly ProcessDef Trim = new()
    {
        Name = "Trim",
        Menu = "",
        Kind = ProcessKind.Wave,
        Params = new ParamDef[] { new("Start", 0, 1e6, 0, 0.01, 3), new("End", 0, 1e6, 0, 0.01, 3) },
        // sfedit cut fades each edge over 15 ms (its default), so the cut doesn't click.
        Build = (i, o, v) => ("sfedit", new[] { "cut", "1", i!, o, N(v[0]), N(v[1]) }),
    };

    /// <summary>Removes the marked part and closes the gap. Values: start, end (seconds).</summary>
    public static readonly ProcessDef Remove = new()
    {
        Name = "Remove marked part",
        Menu = "",
        Kind = ProcessKind.Wave,
        Params = new ParamDef[] { new("Start", 0, 1e6, 0, 0.01, 3), new("End", 0, 1e6, 0, 0.01, 3) },
        Build = (i, o, v) => ("sfedit", new[] { "excise", "1", i!, o, N(v[0]), N(v[1]) }),
    };

    public static readonly IReadOnlyList<ProcessDef> All = new[]
    {
        Tone("Sine tone", 1, "A pure sine wave."),
        Tone("Square tone", 2, "A hollow, buzzy square wave."),
        Tone("Sawtooth tone", 3, "A bright sawtooth wave."),
        Tone("Ramp tone", 4, "A ramp wave, the sawtooth turned around."),

        new ProcessDef
        {
            Name = "Reverse", Menu = Time, Kind = ProcessKind.Wave,
            Description = "Plays the sound backwards.",
            Build = (i, o, _) => ("modify", new[] { "radical", "1", i!, o }),
        },
        new ProcessDef
        {
            Name = "Time stretch", Menu = Time, Kind = ProcessKind.Spectral,
            Description = "Makes the sound longer or shorter without changing its pitch.",
            Params = new ParamDef[] { new("Stretch", 0.1, 20, 2, 0.1, 2, "times") },
            Build = (i, o, v) => ("stretch", new[] { "time", "1", i!, o, N(v[0]) }),
        },
        new ProcessDef
        {
            Name = "Tape speed", Menu = Time, Kind = ProcessKind.Wave,
            Description = "Changes speed and pitch together, like a tape played faster or slower.",
            Params = new ParamDef[] { new("Transposition", -48, 48, -12, 1, 2, "semitones") },
            Build = (i, o, v) => ("modify", new[] { "speed", "2", i!, o, N(v[0]) }),
        },

        new ProcessDef
        {
            Name = "Blur", Menu = Spectral, Kind = ProcessKind.Spectral,
            Description = "Averages the spectrum over time, smearing detail into a wash.",
            Params = new ParamDef[] { new("Blurring", 1, 500, 20, 1, 0, "windows") },
            Build = (i, o, v) => ("blur", new[] { "blur", i!, o, N(v[0]) }),
        },
        TransposeSpectrum,

        new ProcessDef
        {
            Name = "Ring modulate", Menu = Distort, Kind = ProcessKind.Wave,
            Description = "Multiplies the sound by a sine wave, giving metallic sidebands.",
            Params = new ParamDef[] { new("Modulator frequency", 1, 5000, 120, 5, 0, "hertz") },
            Build = (i, o, v) => ("modify", new[] { "radical", "5", i!, o, N(v[0]) }),
        },
        new ProcessDef
        {
            Name = "Lo-fi", Menu = Distort, Kind = ProcessKind.Wave,
            Description = "Lowers the bit depth and sample rate.",
            Params = new ParamDef[]
            {
                new("Bit depth", 1, 16, 6, 1, 0, "bits"),
                new("Sample rate division", 1, 64, 4, 1, 0, "rounded to a power of 2"),
            },
            Build = (i, o, v) => ("modify", new[] { "radical", "4", i!, o, N(v[0]), N(v[1]) }),
        },
        new ProcessDef
        {
            Name = "Shred", Menu = Distort, Kind = ProcessKind.Wave,
            Description = "Cuts the sound into chunks and shuffles them, keeping its length.",
            Params = new ParamDef[]
            {
                new("Repeats", 1, 20, 3, 1, 0, "passes"),
                // CDP's own floor is about 0.016 s; its ceiling is half the sound's length.
                new("Chunk length", 0.02, 1, 0.1, 0.01, 2, "seconds"),
            },
            Build = (i, o, v) => ("modify", new[] { "radical", "2", i!, o, N(v[0]), N(v[1]) }),
        },
        new ProcessDef
        {
            Name = "Multiply wavecycles", Menu = Distort, Kind = ProcessKind.MonoWave,
            Description = "Raises each wavecycle's frequency by a whole number, for a gritty octave-up.",
            Params = new ParamDef[] { new("Multiplier", 2, 16, 3, 1, 0, "times") },
            Build = (i, o, v) => ("distort", new[] { "multiply", i!, o, N(v[0]) }),
        },
    };
}
