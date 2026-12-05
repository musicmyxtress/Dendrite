using static Dendrite.Cdp.ProcessDef;

namespace Dendrite.Cdp;

/// <summary>
/// The processes Dendrite offers. Every command line here was written from the
/// program's own usage text, and Dendrite.Check runs each one, with its default
/// settings, on a real stereo sound. Menu names carry their Alt letter (&amp;),
/// and no two top-level menus share one.
///
/// Processes that use randomness take a Variation setting, passed to CDP as
/// its seed: the same number always gives the same result, so an audition
/// matches what Enter makes, and both channels of a stereo sound get the same
/// random choices and stay in step.
/// </summary>
public static class Catalog
{
    public const string Generators = "&Generators";
    public const string Time = "&Time";
    public const string Spectral = "&Spectral";
    public const string Distort = "&Distort";
    public const string Echo = "E&cho and reverb";
    public const string Grain = "G&rain";
    public const string Filter = "Fi&lter";
    public const string Modulate = "&Modulate";
    public const string Extend = "E&xtend";
    public const string Volume = "&Volume";

    /// <summary>The menu order of the process menus.</summary>
    public static readonly string[] Menus = { Generators, Time, Spectral, Distort, Echo, Grain, Filter, Modulate, Extend, Volume };

    // ---- small helpers so each process reads as one entry ----

    private static ParamDef P(string label, double min, double max, double def, double step, int decimals = 0, string unit = "") =>
        new(label, min, max, def, step, decimals, unit);

    private static ParamDef Seconds(string label, double min, double max, double def, double step = 0.1, int decimals = 2) =>
        new(label, min, max, def, step, decimals, "seconds");

    private static ParamDef Hz(string label, double min, double max, double def, double step = 10) =>
        new(label, min, max, def, step, 0, "hertz");

    private static ParamDef Ms(string label, double min, double max, double def, double step = 5) =>
        new(label, min, max, def, step, 0, "milliseconds");

    /// <summary>A named list; its value is the chosen option's position, from 1.</summary>
    private static ParamDef Choice(string label, IReadOnlyList<string> options, int def) =>
        new(label, 1, options.Count, def, 1, Choices: options);

    // The settings tunevary and filter varibank share: which notes, and how they move.
    private static ParamDef[] NoteSettings(double root, int chord) => new[]
    {
        P("Root note", 0, 127, root, 1, 1, "MIDI note, 60 is middle C"),
        Choice("Chord", Harmony.Chords, chord),
        Choice("Progression", Harmony.Progressions, 1),
        Seconds("Chord change every", 0.01, 600, 2, 0.25),
        P("Glide", 0, 1, 0, 0.05, 2, "0 jumps, 1 slides the whole way"),
    };

    private static readonly ParamDef Variation = new("Variation", 1, 256, 1, 1, 0, "a different random take for each number");

    private static ProcessDef D(string name, string menu, ProcessKind kind, string description, ParamDef[] ps,
        Func<string?, string, double[], (string, string[])> build) => new()
    {
        Name = name, Menu = menu, Kind = kind, Description = description, Params = ps, Build = build,
    };

    private static readonly ParamDef[] None = Array.Empty<ParamDef>();
    private const ProcessKind Wave = ProcessKind.Wave, Mono = ProcessKind.MonoWave, Spec = ProcessKind.Spectral;

    private static string[] A(params string[] a) => a;

    /// <summary>
    /// blur shuffle's domain-image, e.g. "abcd-acbbdaca": the first letters
    /// name consecutive groups, the image replays them in a seeded random order.
    /// Same numbers, same pattern, so a take can be found again.
    /// </summary>
    internal static string ShufflePattern(int letters, int length, int seed)
    {
        var rng = new Random(seed);
        var domain = new string(Enumerable.Range(0, letters).Select(k => (char)('a' + k)).ToArray());
        var image = new string(Enumerable.Range(0, length).Select(_ => domain[rng.Next(letters)]).ToArray());
        return domain + "-" + image;
    }

    /// <summary>
    /// A blur weave step list that obeys CDP's rules: the path never goes back
    /// before where it started, and ends somewhere after it. Lean is the chance
    /// each step goes forward.
    /// </summary>
    internal static string WeavePath(int steps, int largest, double lean, int seed)
    {
        var rng = new Random(seed);
        var at = 0;
        var path = new List<int>();
        for (var k = 0; k < steps; k++)
        {
            var size = rng.Next(1, largest + 1);
            var step = rng.NextDouble() < lean ? size : -size;
            if (at + step < 0) step = -step; // rule 2: never before the start window
            at += step;
            path.Add(step);
        }
        if (at <= 0) path[^1] += 1 - at; // rule 3: finish after the start window
        return string.Join("\n", path) + "\n";
    }

    // ---- generators ----

    private static ProcessDef Tone(string name, int mode, string description) => new()
    {
        Name = name,
        Menu = Generators,
        Kind = ProcessKind.Generator,
        Description = description,
        Params = new ParamDef[]
        {
            new("Length", 0.01, 600, 3, 0.5, 2, "seconds", IsDuration: true),
            new("Frequency", 0.1, 22000, 220, 10, 1, "hertz"),
            new("Level", 0.05, 1, 0.7, 0.05, 2),
        },
        // synth wave mode outfile sr chans dur freq -aamp; the rate comes last (see Engine).
        Build = (_, o, v) => ("synth", new[] { "wave", mode.ToString(), o, N(v[3]), "1", N(v[0]), N(v[1]), "-a" + N(v[2]) }),
    };

    // ---- processes other parts of Dendrite call directly ----

    public static readonly ProcessDef TransposeSpectrum = D("Transpose, keep length", Spectral, Spec,
        "Moves the pitch without changing the length.",
        new[] { P("Transposition", -24, 24, 7, 1, 2, "semitones") },
        (i, o, v) => ("repitch", A("transpose", "3", i!, o, N(v[0]))));

    /// <summary>Keeps only the marked part. Values: start, end (seconds). Driven by the marks, not a dialog.</summary>
    public static readonly ProcessDef Trim = D("Trim", "", Wave, "",
        new[] { P("Start", 0, 1e6, 0, 0.01, 3), P("End", 0, 1e6, 0, 0.01, 3) },
        // sfedit cut fades each edge over 15 ms (its default), so the cut doesn't click.
        (i, o, v) => ("sfedit", A("cut", "1", i!, o, N(v[0]), N(v[1]))));

    /// <summary>Removes the marked part and closes the gap. Values: start, end (seconds).</summary>
    public static readonly ProcessDef Remove = D("Remove marked part", "", Wave, "",
        new[] { P("Start", 0, 1e6, 0, 0.01, 3), P("End", 0, 1e6, 0, 0.01, 3) },
        (i, o, v) => ("sfedit", A("excise", "1", i!, o, N(v[0]), N(v[1]))));

    // The sweeping filter's gain, from CDP's rule of thumb: acuity (1/3)^n wants gain (2/3)^n.
    private static double SweepGain(double acuity) => Math.Pow(2.0 / 3, Math.Log(acuity) / Math.Log(1.0 / 3));

    // filter variable: one filter held at a frequency. Sharpness is CDP's acuity
    // (smaller is tighter); the gain follows CDP's rule of thumb so a tight
    // filter isn't silent, except the notch, which removes so little it needs none.
    private static ProcessDef Still(string name, int mode, string description, double freq, double sharp) =>
        D(name, Filter, Wave, description,
            new[] { Hz("Frequency", 0.1, 24000, freq), P("Sharpness", 0.0001, 1, sharp, 0.01, 4, "smaller is sharper"), Seconds("Ring-out tail", 0, 600, 0, 0.5) },
            (i, o, v) => ("filter", A("variable", mode.ToString(), i!, o, N(v[1]), N(mode == 1 ? 1 : SweepGain(v[1])), N(v[0]), "-t" + N(v[2]))));
    public static readonly IReadOnlyList<ProcessDef> All = new[]
    {
        // ================= Generators =================
        Tone("Sine tone", 1, "A pure sine wave."),
        Tone("Square tone", 2, "A hollow, buzzy square wave."),
        // CDP's labels are crossed: its "sawtooth" (mode 3) draws a triangle and its
        // "ramp" (mode 4) is the real, falling sawtooth (synth/wave.c, gentable).
        Tone("Triangle tone", 3, "A soft triangle wave, between sine and square. CDP's manual calls it a sawtooth."),
        Tone("Sawtooth tone", 4, "A bright, buzzy sawtooth wave. CDP's manual calls it a ramp."),
        new ProcessDef
        {
            Name = "Noise", Menu = Generators, Kind = ProcessKind.Generator,
            Description = "White noise: raw material to filter, granulate or melt.",
            Params = new ParamDef[]
            {
                new("Length", 0.01, 600, 3, 0.5, 2, "seconds", IsDuration: true),
                new("Level", 0.01, 1, 0.5, 0.05, 2),
                new("Channels", 1, 2, 2, 1, 0, "1 mono, 2 stereo"),
            },
            Build = (_, o, v) => ("synth", new[] { "noise", o, N(v[3]), N(v[2]), N(v[0]), "-a" + N(v[1]) }),
        },

        // ================= Time =================
        D("Reverse", Time, Wave, "Plays the sound backwards.", None,
            (i, o, _) => ("modify", A("radical", "1", i!, o))),
        D("Time stretch", Time, Spec, "Makes the sound longer or shorter without changing its pitch.",
            new[] { P("Stretch", 0.001, 1000, 2, 0.1, 3, "times") },
            (i, o, v) => ("stretch", A("time", "1", i!, o, N(v[0])))),
        D("Tape speed", Time, Wave, "Changes speed and pitch together, like a tape played faster or slower.",
            new[] { P("Transposition", -120, 120, -12, 1, 2, "semitones") },
            (i, o, v) => ("modify", A("speed", "2", i!, o, N(v[0])))),
        D("Accelerate", Time, Wave, "Speeds up (or slows down) gradually, like a tape motor running up.",
            new[] { P("Speed reached", 0.001, 1000, 2, 0.1, 3, "times"), Seconds("Reached at", 0.01, 600, 2) },
            (i, o, v) => ("modify", A("speed", "5", i!, o, N(v[0]), N(v[1])))),
        D("Tape scrub", Time, Wave, "Hand-winds the sound back and forth over a tape head, pitch sliding with the speed.",
            new[] { Seconds("Length", 0.01, 600, 6, 0.5), P("Lowest pitch", -120, 0, -12, 1, 1, "semitones"), P("Highest pitch", 0, 120, 12, 1, 1, "semitones") },
            (i, o, v) => ("modify", A("radical", "3", i!, o, N(v[0]), "-l" + N(v[1]), "-h" + N(v[2])))),

        // ================= Spectral =================
        D("Blur", Spectral, Spec, "Averages the spectrum over time, smearing detail into a wash.",
            new[] { P("Blurring", 1, 100000, 20, 1, 0, "windows") },
            (i, o, v) => ("blur", A("blur", i!, o, N(v[0])))),
        TransposeSpectrum,
        D("Spectral chorus", Spectral, Spec, "Randomly wobbles the loudness and pitch of every partial.",
            new[] { P("Loudness scatter", 1, 1028, 20, 1), P("Pitch scatter", 1, 4, 1.05, 0.01, 2, "ratio") },
            (i, o, v) => ("blur", A("chorus", "5", i!, o, N(v[0]), N(v[1])))),
        D("Drunken spectrum", Spectral, Spec, "Lurches randomly backwards and forwards through the sound's spectrum.",
            new[] { P("Largest step", 1, 100000, 10, 1, 0, "windows"), Seconds("Start at", 0, 600, 0), Seconds("Length", 0.01, 600, 4, 0.5) },
            (i, o, v) => ("blur", A("drunk", i!, o, N(v[0]), N(v[1]), N(v[2])))),
        D("Thin the spectrum", Spectral, Spec, "Keeps only a few randomly chosen bands in each moment: sparkly and hollow.",
            new[] { P("Bands kept", 1, 8192, 20, 1) },
            (i, o, v) => ("blur", A("scatter", i!, o, N(v[0])))),
        D("Spectral noise", Spectral, Spec, "Mixes noise into the spectrum itself, from a breath to a hiss.",
            new[] { P("Noise", 0, 1, 0.3, 0.05, 2) },
            (i, o, v) => ("blur", A("noise", i!, o, N(v[0])))),
        D("Remove loudest partials", Spectral, Spec, "Takes out the strongest partials moment by moment, leaving the ghost.",
            new[] { P("Partials removed", 1, 8192, 5, 1) },
            (i, o, v) => ("blur", A("suppress", i!, o, N(v[0])))),
        D("Spread the spectrum", Spectral, Spec, "Smears each spectral peak into the frequencies around it: pitch dissolving into noise.",
            new[] { P("Spreading", 0, 1, 1, 0.05, 2), P("Bands per octave", 1, 12, 12, 1, 0, "for finding the peaks; CDP allows 12 at most") },
            (i, o, v) => ("blur", A("spread", i!, o, "-p" + N(v[1]), "-s" + N(v[0])))),
        D("Shuffle the spectrum", Spectral, Spec,
            "Cuts time into small groups of moments and replays them in a random repeating pattern, some repeated, some dropped.",
            new[] { P("Pattern letters", 2, 26, 4, 1, 0, "groups in each pattern"), P("Pattern length", 1, 64, 8, 1, 0, "groups played"),
                    P("Group size", 1, 10000, 8, 1, 0, "windows"), Variation },
            (i, o, v) => ("blur", A("shuffle", i!, o, ShufflePattern((int)v[0], (int)v[1], (int)v[3]), N(v[2])))),
        new ProcessDef
        {
            Name = "Weave the spectrum", Menu = Spectral, Kind = Spec,
            Description = "Steps forwards and backwards through the sound's moments in a random repeating path, stuttering and doubling back as it goes.",
            Params = new[] { P("Steps in the path", 2, 64, 8, 1), P("Largest step", 1, 1000, 12, 1, 0, "windows"), P("Forward lean", 0, 1, 0.6, 0.05, 2, "0 any way, 1 always forward"), Variation },
            Build = (i, o, v) => ("blur", A("weave", i!, o, "weave.txt")),
            Files = v => new[] { ("weave.txt", WeavePath((int)v[0], (int)v[1], v[2], (int)v[3])) },
        },
        new ProcessDef
        {
            Name = "Tune to notes", Menu = Spectral, Kind = Spec,
            Description = "Pulls every partial onto the harmonics of the notes you choose, so noise and clatter sing a note, a chord or a progression.",
            Params = NoteSettings(48, 4).Concat(new[]
            {
                P("Focus", 0, 1, 1, 0.05, 2, "how far partials move onto the notes"),
                P("Clarity", 0, 1, 0.5, 0.05, 2, "how much the rest is pushed down"),
                P("Partials retuned", 0, 4096, 0, 1, 0, "the loudest few each moment, 0 for all"),
                Hz("Ignore below", 10, 20000, 10),
            }).ToArray(),
            Build = (i, o, v) => ("tunevary", A(new[] { "tunevary", i!, o, "notes.txt", "-f" + N(v[5]), "-c" + N(v[6]), "-b" + N(v[8]) }
                .Concat(v[7] >= 1 ? new[] { "-t" + N(v[7]) } : Array.Empty<string>()).ToArray())),
            Files = v => new[] { ("notes.txt", Harmony.TuneTemplate(v[0], (int)v[1], (int)v[2], v[3], v[4])) },
        },
        D("Trace loudest partials", Spectral, Spec, "Keeps only the strongest partials: a clean, whistling outline.",
            new[] { P("Partials kept", 1, 8192, 10, 1) },
            (i, o, v) => ("hilite", A("trace", "1", i!, o, N(v[0])))),
        D("Accumulate", Spectral, Spec, "Each frequency rings on until something louder replaces it: a sustaining smear.",
            new[] { P("Decay per second", 0.001, 1, 0.5, 0.05, 3), P("Glide", -11.7, 11.7, 0, 0.1, 2, "octaves per second") },
            (i, o, v) => ("focus", A("accu", i!, o, "-d" + N(v[0]), "-g" + N(v[1])))),
        D("Resonate in tune", Spectral, Spec, "Like Accumulate, but the ringing starts on notes of the tempered scale.",
            new[] { P("Decay per second", 0.001, 0.9, 0.5, 0.05, 3), P("Glide", -11.7, 11.7, 0, 0.1, 2, "octaves per second") },
            (i, o, v) => ("superaccu", A("superaccu", "2", i!, o, "-d" + N(v[0]), "-g" + N(v[1])))),
        D("Exaggerate contour", Spectral, Spec, "Deepens the spectrum's shape: positive widens troughs, negative widens peaks.",
            new[] { P("Exaggeration", -1000, 1000, 3, 0.5, 1) },
            (i, o, v) => ("focus", A("exag", i!, o, N(v[0])))),
        D("Step freeze", Spectral, Spec, "Freezes the spectrum at regular steps, like a stuttering film.",
            new[] { Seconds("Step", 0.001, 600, 0.2, 0.02, 3) },
            (i, o, v) => ("focus", A("step", i!, o, N(v[0])))),
        D("Fold into range", Spectral, Spec, "Moves every partial by octaves until it lies between two frequencies.",
            new[] { Hz("Lowest", 1, 22000, 200), Hz("Highest", 2, 24000, 800) },
            (i, o, v) => ("focus", A("fold", i!, o, N(v[0]), N(v[1])))),
        D("Arpeggiate spectrum", Spectral, Spec, "A band sweeps up and down the spectrum, picking out partials like an arpeggio.",
            new[] { P("Sweep shape", 1, 4, 2, 1, 0, "1 down, 2 sine, 3 saw, 4 up"), P("Sweeps per second", 0.01, 1000, 4, 0.1, 2) },
            (i, o, v) => ("hilite", A("arpeg", "1", i!, o, N(v[0]), N(v[1])))),
        D("Shepard glissando", Spectral, Spec, "Endlessly rising (or falling) tones inside the sound's own spectral shape.",
            new[] { P("Glide", -1000, 1000, 6, 1, 1, "semitones per second") },
            (i, o, v) => ("strange", A("glis", "1", i!, o, "-p12", N(v[0])))),
        D("Invert spectrum", Spectral, Spec, "Turns the spectrum upside down: loud partials become quiet and quiet loud.", None,
            (i, o, _) => ("strange", A("invert", "2", i!, o))),
        D("Stretch spectrum", Spectral, Spec, "Pulls the partials apart above a frequency, making the sound bell-like or clangorous.",
            new[] { Hz("Stretch above", 1, 22000, 200), P("Top partial moves by", 0.01, 100, 1.5, 0.05, 2, "ratio"), P("Curve", 0.01, 100, 1, 0.1, 2) },
            (i, o, v) => ("stretch", A("spectrum", "1", i!, o, N(v[0]), N(v[1]), N(v[2])))),
        D("Blur the highs", Spectral, Spec, "Smears only the upper part of the spectrum, keeping the low end clear.",
            new[] { Seconds("Blur time", 0.001, 600, 0.5, 0.05, 3), Hz("Above", 1, 24000, 1000, 50) },
            (i, o, v) => ("caltrain", A("caltrain", i!, o, N(v[0]), N(v[1])))),
        D("Self-similarity", Spectral, Spec, "Replaces moments with louder moments that resemble them: the sound repeats its best bits.",
            new[] { P("Replacements", 1, 10000, 5, 1) },
            (i, o, v) => ("selfsim", A("selfsim", i!, o, N(v[0])))),
        D("Glisten", Spectral, Spec, "Splits the spectrum into random sets of bands and plays them in turn: glittering.",
            new[] { P("Sets", 2, 1024, 4, 1), P("Windows per set", 1, 1024, 8, 1), P("Pitch scatter", 0, 12, 0, 0.5, 1, "semitones") },
            (i, o, v) => ("glisten", A("glisten", i!, o, N(v[0]), N(v[1]), "-p" + N(v[2])))),
        D("Randomise spectrum", Spectral, Spec, "Shuffles which frequency band each partial lives in: the spectrum turned to rubble.",
            new[] { P("Lowest band", 1, 4096, 1, 1), P("Bands shuffled", 4, 4096, 256, 4), Variation },
            (i, o, v) => ("specfold", A("specfold", "3", i!, o, N(v[0]), N(v[1]), N(v[2])))),
        D("Fold spectrum", Spectral, Spec, "Folds bands of the spectrum over onto each other, again and again.",
            new[] { P("Lowest band", 1, 4096, 1, 1), P("Bands folded", 4, 4096, 256, 2, 0, "an even number"), P("Folds", 1, 4095, 2, 1) },
            (i, o, v) => ("specfold", A("specfold", "1", i!, o, N(v[0]), N(v[1]), N(v[2])))),
        D("Inharmonic glide", Spectral, Spec, "Evenly spaced, inharmonic partials glide inside the sound's spectral shape.",
            new[] { P("Glide", -1000, 1000, 6, 1, 1, "semitones per second"), Hz("Partial spacing", 1, 12000, 200) },
            (i, o, v) => ("strange", A("glis", "2", i!, o, "-p12", N(v[0]), N(v[1])))),

        // ================= Distort =================
        D("Lo-fi", Distort, Wave, "Lowers the bit depth and sample rate.",
            new[] { P("Bit depth", 1, 16, 6, 1, 0, "bits"), P("Sample rate division", 1, 256, 4, 1, 0, "rounded to a power of 2") },
            (i, o, v) => ("modify", A("radical", "4", i!, o, N(v[0]), N(v[1])))),
        D("Shred", Distort, Wave, "Cuts the sound into chunks and shuffles them, keeping its length.",
            // CDP's own floor is about 0.016 s; its ceiling is half the sound's length.
            new[] { P("Repeats", 1, 10000, 3, 1, 0, "passes"), Seconds("Chunk length", 0.016, 600, 0.1, 0.01, 3) },
            (i, o, v) => ("modify", A("radical", "2", i!, o, N(v[0]), N(v[1])))),
        D("Multiply wavecycles", Distort, Mono, "Raises each wavecycle's frequency by a whole number, for a gritty octave-up.",
            new[] { P("Multiplier", 2, 16, 3, 1, 0, "times") },
            (i, o, v) => ("distort", A("multiply", i!, o, N(v[0])))),
        D("Divide wavecycles", Distort, Mono, "Lowers each wavecycle by a whole number: growling sub-octaves.",
            new[] { P("Divider", 2, 16, 2, 1, 0, "times") },
            (i, o, v) => ("distort", A("divide", i!, o, N(v[0]), "-i"))),
        D("Fractal", Distort, Mono, "Lays tiny copies of each wavecycle on top of itself: fizzing, crystalline grit.",
            new[] { P("Scale division", 2, 24000, 4, 1), P("Loudness of copies", 0, 1000, 0.5, 0.05, 2) },
            (i, o, v) => ("distort", A("fractal", i!, o, N(v[0]), N(v[1])))),
        D("Average wavecycles", Distort, Mono, "Averages the wave shape over several cycles: smooth, organ-like distortion.",
            new[] { P("Cycles averaged", 2, 100000, 4, 1) },
            (i, o, v) => ("distort", A("average", i!, o, N(v[0])))),
        D("Square wavecycles", Distort, Mono, "Turns every wavecycle into a square wave, keeping the loudness shape.", None,
            (i, o, _) => ("distort", A("reform", "2", i!, o))),
        D("Triangle wavecycles", Distort, Mono, "Turns every wavecycle into a triangle wave.", None,
            (i, o, _) => ("distort", A("reform", "4", i!, o))),
        D("Sine wavecycles", Distort, Mono, "Turns every wavecycle into a sine: the pitch contour played by a pure tone.", None,
            (i, o, _) => ("distort", A("reform", "7", i!, o))),
        D("Click stream", Distort, Mono, "Turns every wavecycle into a click.", None,
            (i, o, _) => ("distort", A("reform", "6", i!, o))),
        D("Exaggerate wave shape", Distort, Mono, "Sharpens or softens the shape of each wavecycle.",
            new[] { P("Exaggeration", 0.001, 1000, 2, 0.1, 3) },
            (i, o, v) => ("distort", A("reform", "8", i!, o, N(v[0])))),
        D("Repeat wavecycles", Distort, Mono, "Repeats each group of wavecycles, stretching the sound with a buzzy stutter.",
            new[] { P("Repeats", 2, 10000, 3, 1), P("Cycles per group", 1, 10000, 1, 1) },
            (i, o, v) => ("distort", A("repeat", i!, o, N(v[0]), "-c" + N(v[1])))),
        D("Interpolate wavecycles", Distort, Mono, "Stretches by repeating each wavecycle and morphing between them: smoother than Repeat.",
            new[] { P("Repeats", 2, 10000, 4, 1) },
            (i, o, v) => ("distort", A("interpolate", i!, o, N(v[0])))),
        D("Reverse wavecycles", Distort, Mono, "Reverses wavecycles in small groups, keeping the overall direction.",
            new[] { P("Cycles per group", 1, 100000, 3, 1) },
            (i, o, v) => ("distort", A("reverse", i!, o, N(v[0])))),
        D("Telescope", Distort, Mono, "Squashes groups of wavecycles into one, making the sound shorter and stranger.",
            new[] { P("Cycles per group", 2, 100000, 4, 1) },
            (i, o, v) => ("distort", A("telescope", i!, o, N(v[0])))),
        D("Omit wavecycles", Distort, Mono, "Silences some wavecycles out of every group: gappy and rough.",
            new[] { P("Cycles silenced", 1, 9999, 1, 1), P("Out of every", 2, 10000, 3, 1) },
            (i, o, v) => ("distort", A("omit", i!, o, N(v[0]), N(v[1])))),
        D("Keep strongest wavecycles", Distort, Mono, "Keeps only the strongest wavecycle in each group: shorter and harsher.",
            new[] { P("Group size", 2, 10000, 3, 1) },
            (i, o, v) => ("distort", A("delete", "2", i!, o, N(v[0])))),
        D("Overload", Distort, Mono, "Clips the sound and fills the clipped parts with noise.",
            new[] { P("Clip level", 0.01, 1, 0.3, 0.01, 2), P("Noise depth", 0, 1, 0.5, 0.05, 2) },
            (i, o, v) => ("distort", A("overload", "1", i!, o, N(v[0]), N(v[1])))),
        D("Shift half-cycles", Distort, Mono, "Pushes alternate half-wavecycles later in time: buzzy, broken textures.",
            new[] { P("Group size", 1, 10000, 2, 1), P("Shift by", 1, 10000, 1, 1, 0, "groups") },
            (i, o, v) => ("distshift", A("distshift", "1", i!, o, N(v[0]), N(v[1])))),
        D("Warp", Distort, Mono, "A progressive warp of the samples that grows through the sound.",
            new[] { P("Warp", 0.0001, 0.1, 0.01, 0.001, 4) },
            (i, o, v) => ("distwarp", A("distwarp", "1", i!, o, N(v[0])))),
        D("Power distortion", Distort, Mono, "Raises the samples to a power: below 1 sharpens the wave, above 1 rounds it off.",
            new[] { P("Power", 0.01, 100, 0.5, 0.05, 2) },
            (i, o, v) => ("quirk", A("quirk", "1", i!, o, N(v[0])))),
        D("Scramble wavecycles", Distort, Mono, "Reassembles the sound's wavecycles in random order: a pitched, grainy jumble.",
            new[] { Seconds("Length", 0.01, 600, 4, 0.5), P("Cycles per group", 1, 256, 1, 1), Variation },
            (i, o, v) => ("scramble", A("scramble", "2", i!, o, N(v[0]), N(v[2] - 1), "-c" + N(v[1])))),
        D("Wavecycles by pitch", Distort, Mono, "Reorders the wavecycles from lowest to highest pitch: a strange rising sweep.", None,
            (i, o, _) => ("scramble", A("scramble", "4", i!, o, "1"))),
        D("Wavecycles by loudness", Distort, Mono, "Reorders the wavecycles from loudest to quietest: the sound collapses into a decaying smear.", None,
            (i, o, _) => ("scramble", A("scramble", "10", i!, o, "1"))),
        D("Quantise", Distort, Wave, "Crushes the sound to a few bits, without lowering the sample rate.",
            new[] { P("Bit depth", 1, 16, 3, 1, 0, "bits") },
            (i, o, v) => ("modify", A("radical", "7", i!, o, N(v[0])))),
        D("Hard clip", Distort, Mono, "Flattens everything above a level. Low levels square the sound off entirely.",
            new[] { P("Clip level", 0.0001, 1, 0.1, 0.01, 4) },
            (i, o, v) => ("clip", A("clip", "1", i!, o, N(v[0])))),
        D("Clip half-waves", Distort, Mono, "Clips each half-wavecycle at a fraction of its own height: harsh even on quiet parts.",
            new[] { P("Fraction kept", 0, 1, 0.3, 0.05, 2, "1 is no change") },
            (i, o, v) => ("clip", A("clip", "2", i!, o, N(v[0])))),
        D("Power distortion, whole signal", Distort, Mono, "Like Power distortion, but measured against the whole sound rather than each wavecycle.",
            new[] { P("Power", 0.01, 100, 0.3, 0.05, 2) },
            (i, o, v) => ("quirk", A("quirk", "2", i!, o, N(v[0])))),

        // ================= Echo and reverb =================
        D("Delay", Echo, Wave, "Echoes with feedback: short delays ring, long ones repeat.",
            new[] { Ms("Delay", 0.01, 60000, 350, 10), P("Echo level", 0, 1, 0.5, 0.05, 2), P("Feedback", -1, 1, 0.5, 0.05, 2), Seconds("Tail", 0, 600, 3, 0.5) },
            (i, o, v) => ("modify", A("revecho", "1", i!, o, N(v[0]), N(v[1]), N(v[2]), N(v[3])))),
        D("Swept delay", Echo, Wave, "A delay whose time sweeps back and forth: flanging and chorus.",
            new[] { Ms("Delay", 0.01, 60000, 10, 1), P("Echo level", 0, 1, 0.5, 0.05, 2), P("Feedback", -1, 1, 0.6, 0.05, 2),
                    P("Sweep depth", 0, 1, 0.5, 0.05, 2), P("Sweep rate", -1000, 1000, 0.5, 0.05, 2, "hertz, negative is random"), Seconds("Tail", 0, 600, 1, 0.5) },
            (i, o, v) => ("modify", A("revecho", "2", i!, o, N(v[0]), N(v[1]), N(v[2]), N(v[3]), N(v[4]), "0", "0", N(v[5])))),
        D("Stadium echo", Echo, Wave, "The scattered echoes of a big stadium's speakers.",
            new[] { P("Echo spacing", 0.001, 1000, 1, 0.1, 3, "times the usual"), P("Roll-off", 0.001, 1000, 1, 0.1, 3), P("Echoes", 1, 1000, 100, 10) },
            (i, o, v) => ("modify", A("revecho", "3", i!, o, "-s" + N(v[0]), "-r" + N(v[1]), "-e" + N(v[2])))), // no -n: CDP's normaliser divides the wrong way and buries the result ~65 dB down
        D("Room reverb", Echo, Wave, "A room or hall around the sound.",
            new[] { P("Room size", 1, 3, 2, 1, 0, "1 small, 2 medium, 3 large"), P("Reverb amount", 0, 1, 0.5, 0.05, 2),
                    P("Decay", 0, 1, 0.6, 0.02, 2), Hz("Brightness", 0, 24000, 4200, 100), Seconds("Tail", 0, 600, 3, 0.5) },
            // rmverb's mix runs from 1 (all dry) to 0 (all reverb).
            (i, o, v) => ("rmverb", A(i!, o, N(v[0]), "0.7", N(1 - v[1]), N(v[2]), N(v[3]), "0", N(v[4])))),
        D("Tuned resonator", Echo, Wave, "A very short delay with feedback, tuned to a note, so the sound rings at that pitch.",
            new[] { P("Pitch", 0, 136, 60, 1, 1, "MIDI note, 60 is middle C"), P("Resonance level", 0, 1, 0.5, 0.05, 2), P("Feedback", -1, 1, 0.85, 0.01, 2) },
            (i, o, v) => ("newdelay", A("newdelay", i!, o, N(v[0]), N(v[1]), N(v[2])))),

        // ================= Grain =================
        D("Granulate", Grain, Mono, "Puts a grainy surface on the sound. Below 1 opens gaps between grains.",
            new[] { P("Density", 0.001, 2, 1, 0.05, 3) },
            (i, o, v) => ("modify", A("brassage", "5", i!, o, N(v[0])))),
        D("Grain stretch", Grain, Mono, "Stretches the sound with grains, keeping its pitch: the classic granular time-stretch.",
            new[] { P("Stretch", 0.001, 100000, 4, 0.25, 3, "times") },
            (i, o, v) => ("modify", A("brassage", "2", i!, o, N(1 / v[0])))),
        D("Grain pitch shift", Grain, Mono, "Shifts the pitch with grains, keeping the length.",
            new[] { P("Transposition", -120, 120, 7, 1, 2, "semitones") },
            (i, o, v) => ("modify", A("brassage", "1", i!, o, N(v[0])))),
        D("Grain reverb", Grain, Wave, "Overlapping, slightly detuned grains make a granular halo.",
            new[] { P("Density", 0.001, 1000, 4, 0.5, 3), P("Detune", -0.33, 0.33, 0.1, 0.01, 2), P("Grain level", 0, 1, 1, 0.05, 2) },
            (i, o, v) => ("modify", A("brassage", "3", i!, o, N(v[0]), N(v[1]), N(v[2])))),
        D("Grain scramble", Grain, Mono, "Reorders grains at random within a time window.",
            new[] { Ms("Grain size", 2, 1997, 60, 5), Ms("Scramble window", 0, 600000, 500, 50) },
            (i, o, v) => ("modify", A("brassage", "4", i!, o, N(v[0]), "-r" + N(v[1])))),
        D("Brassage", Grain, Wave, "The full granular engine: speed, density, grain size, pitch and scatter together.",
            new[] { P("Speed through the sound", 0, 1000, 0.5, 0.05, 3, "times, 0 freezes"), P("Density", 0.001, 1000, 1.5, 0.1, 3), Ms("Grain size", 2, 1997, 50, 5),
                    P("Pitch shift", -120, 120, 0, 1, 1, "semitones"), P("Scatter", 0, 1, 0.5, 0.05, 2), Ms("Search range", 0, 600000, 0, 50), Seconds("Length limit", 0, 600, 0, 1, 1) },
            (i, o, v) => ("modify", A("brassage", "6", i!, o, N(v[0]), N(v[1]), N(v[2]), N(v[3]), "1", "0.5", "5", "5",
                "-r" + N(v[5]), "-j" + N(v[4]), "-l" + N(v[0] == 0 && v[6] == 0 ? 10 : v[6])))),

        // ================= Filter =================
        D("Low pass", Filter, Wave, "Keeps the frequencies below the cutoff.",
            new[] { Hz("Cutoff", 20, 20000, 1000) },
            (i, o, v) => ("filter", A("lohi", "1", i!, o, "-60", N(v[0]), N(Math.Min(v[0] * 1.3, 22000))))),
        D("High pass", Filter, Wave, "Keeps the frequencies above the cutoff.",
            new[] { Hz("Cutoff", 20, 20000, 500) },
            (i, o, v) => ("filter", A("lohi", "1", i!, o, "-60", N(v[0]), N(v[0] / 1.3)))),
        Still("Band pass", 2, "Keeps only a band around the frequency and removes the rest. Very sharp settings ring like a struck pipe.", 1000, 0.05),
        Still("Notch", 1, "Removes a band around the frequency and keeps the rest.", 1000, 0.1),
        Still("Resonant low pass", 3, "A low pass that rings at its cutoff. The sharper it is, the more it sings.", 1000, 0.05),
        Still("Resonant high pass", 4, "A high pass that rings at its cutoff. The sharper it is, the more it sings.", 500, 0.05),
        D("Boost or cut a band", Filter, Wave, "Raises or lowers a band of frequencies around a centre.",
            new[] { Hz("Centre", 1, 24000, 1000), Hz("Width", 1, 24000, 300), P("Gain", -96, 96, 10, 1, 0, "decibels") },
            (i, o, v) => ("filter", A("fixed", "3", i!, o, N(v[1]), N(v[2]), N(v[0])))),
        D("Low shelf", Filter, Wave, "Raises or lowers everything below a frequency.",
            new[] { Hz("Frequency", 1, 24000, 200), P("Gain", -96, 96, 6, 1, 0, "decibels") },
            (i, o, v) => ("filter", A("fixed", "1", i!, o, N(v[1]), N(v[0])))),
        D("High shelf", Filter, Wave, "Raises or lowers everything above a frequency.",
            new[] { Hz("Frequency", 1, 24000, 4000), P("Gain", -96, 96, 6, 1, 0, "decibels") },
            (i, o, v) => ("filter", A("fixed", "2", i!, o, N(v[1]), N(v[0])))),
        D("Harmonic resonator", Filter, Wave, "A bank of tight filters on a harmonic series, so the sound sings that chord.",
            new[] { Hz("Fundamental", 1, 16000, 110, 1), P("Tightness", 0.001, 9999, 50, 5, 3, "Q"), Hz("Highest", 2, 16000, 8000, 100), P("Gain", 0.001, 10000, 1, 0.1, 3) },
            (i, o, v) => ("filter", A("bank", "1", i!, o, N(v[1]), N(v[3]), N(v[0]), N(v[2])))),
        new ProcessDef
        {
            Name = "Tuned filter bank", Menu = Filter, Kind = Wave,
            Description = "A bank of tight filters on the notes you choose, and their harmonics, so the sound rings a note, a chord or a progression. Very high notes get only the harmonics that fit below 22 kilohertz.",
            Params = NoteSettings(48, 4).Concat(new[]
            {
                P("Tightness", 0.001, 10000, 200, 10, 3, "Q"),
                P("Gain", 0.001, 10000, 4, 0.5, 3),
                P("Harmonics per note", 1, 200, 4, 1),
                P("Harmonic roll-off", -96, 0, -6, 1, 1, "decibels per harmonic"),
                Seconds("Tail", 0, 600, 1, 0.25),
                Choice("Double filtering", new[] { "Off", "On" }, 1),
            }).ToArray(),
            Build = (i, o, v) => ("filter", A(new[] { "varibank", "2", i!, o, "notes.txt", N(v[5]), N(v[6]),
                "-t" + N(v[9]), "-h" + N(Harmony.HarmonicsThatFit(v[0], (int)v[1], (int)v[2], (int)v[7])), "-r" + N(v[8]) }.Concat(v[10] >= 2 ? new[] { "-d" } : Array.Empty<string>()).ToArray())),
            Files = v => new[] { ("notes.txt", Harmony.FilterData(v[0], (int)v[1], (int)v[2], v[3], v[4])) },
        },
        D("Sweeping band pass", Filter, Wave, "A narrow band sweeps up and down, like a slow wah.",
            new[] { Hz("Lowest", 20, 10000, 200), Hz("Highest", 50, 20000, 4000, 50), P("Sweeps per second", 0, 50, 0.5, 0.05, 2), P("Sharpness", 0.0001, 1, 0.05, 0.01, 4, "smaller is sharper") },
            (i, o, v) => ("filter", A("sweeping", "2", i!, o, N(v[3]), N(SweepGain(v[3])), N(v[0]), N(v[1]), N(v[2])))),
        D("Sweeping low pass", Filter, Wave, "A low pass filter whose cutoff sweeps up and down.",
            new[] { Hz("Lowest", 20, 10000, 200), Hz("Highest", 50, 20000, 4000, 50), P("Sweeps per second", 0, 50, 0.5, 0.05, 2), P("Sharpness", 0.0001, 1, 0.1, 0.01, 4, "smaller is sharper") },
            (i, o, v) => ("filter", A("sweeping", "3", i!, o, N(v[3]), N(SweepGain(v[3])), N(v[0]), N(v[1]), N(v[2])))),
        D("Sweeping notch", Filter, Wave, "A notch sweeps through the sound, carving a moving hole.",
            new[] { Hz("Lowest", 20, 10000, 200), Hz("Highest", 50, 20000, 4000, 50), P("Sweeps per second", 0, 50, 0.5, 0.05, 2), P("Sharpness", 0.0001, 1, 0.1, 0.01, 4, "smaller is sharper") },
            (i, o, v) => ("filter", A("sweeping", "1", i!, o, N(v[3]), "1", N(v[0]), N(v[1]), N(v[2])))),
        D("Phasing", Filter, Wave, "Mixes the sound with a phase-shifted copy, giving a hollow comb.",
            new[] { P("Amount", -1, 1, 0.6, 0.05, 2), P("Delay", 0.001, 10000, 3, 0.1, 3, "milliseconds") },
            (i, o, v) => ("filter", A("phasing", "2", i!, o, N(v[0]), N(v[1])))),

        // ================= Modulate =================
        D("Tremolo", Modulate, Wave, "Pulses the loudness up and down.",
            new[] { P("Rate", 0, 500, 6, 0.5, 1, "hertz"), P("Depth", 0, 1, 0.8, 0.05, 2), P("Narrowing", 1, 10000, 1, 1, 0, "1 is smooth, higher is choppier") },
            (i, o, v) => ("tremolo", A("tremolo", "1", i!, o, N(v[0]), N(v[1]), "1", N(v[2])))),
        D("Vibrato", Modulate, Wave, "Wobbles the pitch up and down.",
            new[] { P("Rate", 0, 1000, 5.5, 0.5, 1, "hertz"), P("Depth", 0, 120, 0.5, 0.1, 1, "semitones") },
            (i, o, v) => ("modify", A("speed", "6", i!, o, N(v[0]), N(v[1])))),
        D("Ring modulate", Modulate, Wave, "Multiplies the sound by a sine wave, giving metallic sidebands.",
            new[] { Hz("Modulator frequency", 0.01, 24000, 120, 5) },
            (i, o, v) => ("modify", A("radical", "5", i!, o, N(v[0])))),
        D("Frequency shift", Modulate, Spec, "Moves every partial by the same number of hertz: harmonics turn inharmonic and bell-like.",
            new[] { Hz("Shift", -24000, 24000, 100, 5) },
            (i, o, v) => ("strange", A("shift", "1", i!, o, N(v[0])))),
        D("Waver", Modulate, Spec, "Oscillates between the sound's harmonic self and a stretched, inharmonic one.",
            new[] { P("Rate", 0.001, 1000, 2, 0.05, 3, "hertz"), P("Stretch", 0.01, 100, 1.5, 0.05, 2, "ratio"), Hz("Stretch above", 1, 22000, 200) },
            (i, o, v) => ("strange", A("waver", "1", i!, o, N(v[0]), N(v[1]), N(v[2])))),

        // ================= Extend =================
        D("Iterate", Extend, Wave, "Repeats the sound over and over, overlapping, with small random changes.",
            new[] { Seconds("Length", 0.01, 600, 8, 0.5), Seconds("Gap between repeats", 0.001, 600, 0.3, 0.01, 3), P("Gap randomness", 0, 1, 0.3, 0.05, 2),
                    P("Pitch scatter", 0, 12, 1, 0.5, 1, "semitones"), P("Fade per repeat", 0, 1, 0.1, 0.05, 2), Variation },
            (i, o, v) => ("extend", A("iterate", "1", i!, o, N(v[0]), "-d" + N(v[1]), "-r" + N(v[2]), "-p" + N(v[3]), "-f" + N(v[4]), "-s" + N(v[5])))),
        D("Freeze a moment", Extend, Wave, "Holds one stretch of the sound, iterating it so it hangs in the air.",
            new[] { Seconds("Length", 0.01, 600, 8, 0.5), Seconds("Freeze from", 0, 600, 0.2, 0.05), Seconds("Freeze to", 0.001, 600, 0.4, 0.05, 3),
                    Seconds("Gap between repeats", 0.0001, 600, 0.05, 0.005, 4), P("Gap randomness", 0, 1, 0.3, 0.05, 2), P("Pitch scatter", 0, 12, 0.5, 0.5, 1, "semitones"), Variation },
            (i, o, v) => ("extend", A("freeze", "1", i!, o, N(v[0]), N(v[3]), N(v[4]), N(v[5]), "0.2", N(v[1]), N(v[2]), "1", "-s" + N(v[6])))),
        D("Zigzag", Extend, Wave, "Reads back and forth through the sound at random, like rocking a tape over the head.",
            new[] { Seconds("From", 0, 600, 0, 0.1), Seconds("To", 0.001, 600, 1, 0.1), Seconds("Length", 0.01, 600, 8, 0.5), Seconds("Shortest zig", 0.001, 600, 0.1, 0.01, 3), Variation },
            (i, o, v) => ("extend", A("zigzag", "1", i!, o, N(v[0]), N(v[1]), N(v[2]), N(v[3]), "-r" + N(v[4])))),
        D("Loop", Extend, Wave, "Loops a short segment, creeping forward through the sound.",
            new[] { Seconds("Length", 0.01, 600, 8, 0.5), Seconds("Start at", 0, 600, 0, 0.1), Ms("Loop length", 1, 600000, 200, 10), Ms("Step forward", 0, 600000, 50, 5) },
            (i, o, v) => ("extend", A("loop", "2", i!, o, N(v[0]), N(v[1]), N(v[2]), "-l" + N(v[3])))),
        D("Drunken walk", Extend, Wave, "Splices short pieces chosen by a staggering walk around one point in the sound.",
            new[] { Seconds("Length", 0.01, 600, 8, 0.5), Seconds("Around", 0, 600, 0.5, 0.1), Seconds("Wander width", 0.001, 600, 0.5, 0.05, 3),
                    Seconds("Largest step", 0.002, 600, 0.1, 0.01, 3), Seconds("Piece length", 0.001, 600, 0.08, 0.01, 3), Variation },
            (i, o, v) => ("extend", A("drunk", "1", i!, o, N(v[0]), N(v[1]), N(v[2]), N(v[3]), N(v[4]), "-r" + N(v[5])))),
        D("Scramble", Extend, Wave, "Cuts random chunks and splices them end to end.",
            new[] { Seconds("Shortest chunk", 0.001, 600, 0.05, 0.01, 3), Seconds("Longest chunk", 0.002, 600, 0.3, 0.01, 3), Seconds("Length", 0.01, 600, 8, 0.5), Variation },
            (i, o, v) => ("extend", A("scramble", "1", i!, o, N(v[0]), N(v[1]), N(v[2]), "-s" + N(v[3])))),
        D("Doublets", Extend, Wave, "Cuts the sound into segments and repeats each one: a stammer.",
            new[] { Seconds("Segment", 0.001, 600, 0.1, 0.01, 3), P("Repeats", 1, 10000, 2, 1) },
            (i, o, v) => ("extend", A("doublets", i!, o, N(v[0]), N(v[1])))),
        D("Bounce", Extend, Wave, "Repeats the sound faster and quieter, like a dropped ball.",
            new[] { P("Bounces", 2, 10000, 12, 1), Seconds("First gap", 0.04, 10, 0.5, 0.05), P("Gap shrink", 0.001, 1, 0.8, 0.02, 3, "times each bounce"),
                    P("Last bounce level", 0, 1, 0.1, 0.05, 2), P("Decay curve", 0.001, 1000, 1, 0.1, 3) },
            (i, o, v) => ("bounce", A("bounce", i!, o, N(v[0]), N(v[1]), N(v[2]), N(v[3]), N(v[4])))),
        D("Hover", Extend, Mono, "Hovers around one point, reading tiny zigzags forward and back: a buzzing drone.",
            new[] { P("Zigzag rate", 0.01, 24000, 8, 0.5, 2, "hertz"), Seconds("Around", 0, 600, 0.5, 0.1), P("Rate randomness", 0, 1, 0.1, 0.05, 2),
                    P("Place randomness", 0, 1, 0.1, 0.05, 2), Seconds("Length", 0.01, 600, 6, 0.5) },
            (i, o, v) => ("hover", A("hover", i!, o, N(v[0]), N(v[1]), N(v[2]), N(v[3]), N(Math.Min(5, 500 / v[0] * 0.9)), N(v[4])))),
        D("Cantor holes", Extend, Mono, "Cuts a hole in the middle third, then in the middle of what's left, and so on: the sound eaten away in a fractal pattern.",
            new[] { P("Hole size", 1, 99, 33, 1, 0, "percent of each piece"), P("Dig depth", 0.01, 1, 0.5, 0.05, 2), P("Next hole when depth reaches", 0, 1, 0.1, 0.05, 2),
                    Ms("Splice", 1, 100, 5, 1), Seconds("Length limit", 0.1, 600, 20, 1, 1) },
            // cantor's help puts the mode after the file names, but its code reads it first, like every other CDP program.
            (i, o, v) => ("cantor", A("set", "1", i!, o, N(v[0]), N(v[1]), N(v[2]), N(v[3]), N(v[4])))),

        // ================= Volume =================
        D("Normalise", Volume, Wave, "Raises the level so the loudest moment is as loud as it can be.", None,
            (i, o, _) => ("modify", A("loudness", "3", i!, o))),
        D("Gain", Volume, Wave, "Makes the whole sound louder or quieter.",
            new[] { P("Gain", -96, 96, 6, 1, 1, "decibels") },
            (i, o, v) => ("modify", A("loudness", "2", i!, o, N(v[0])))),
        D("Fade in and out", Volume, Wave, "Fades the start in and the end out.",
            new[] { Seconds("Fade in", 0, 600, 0.5, 0.1), Seconds("Fade out", 0, 600, 0.5, 0.1) },
            (i, o, v) => ("envel", A("dovetail", "1", i!, o, N(v[0]), N(v[1]), "1", "1"))),
        D("Swell", Volume, Wave, "Fades in to a peak moment and out again.",
            new[] { Seconds("Peak at", 0, 600, 1, 0.1) },
            (i, o, v) => ("envel", A("swell", i!, o, N(v[0]), "1"))),
        D("Emphasise attack", Volume, Wave, "Boosts the loudest moment's attack, so it hits harder.",
            new[] { P("Boost", 0.001, 1000, 3, 0.5, 3, "times"), Ms("Onset", 5, 32767, 10, 5), Ms("Decay", 5, 600000, 100, 10) },
            (i, o, v) => ("envel", A("attack", "4", i!, o, N(v[0]), N(v[1]), N(v[2])))),
        D("Gate", Volume, Mono, "Silences everything quieter than a level.",
            new[] { P("Threshold", -96, 0, -40, 1, 0, "decibels") },
            (i, o, v) => ("gate", A("gate", "1", i!, o, N(v[0])))),
        D("Shorten silences", Volume, Wave, "Shortens silent stretches; above 100 the sounds either side overlap.",
            new[] { P("Shortening", 0, 200, 50, 5, 0, "percent") },
            (i, o, v) => ("constrict", A("constrict", i!, o, N(v[0])))),
        D("Stereo width", Volume, Wave, "Narrows a stereo sound: 1 leaves it, 0 makes it mono, negative flips left and right. Stereo only.",
            new[] { P("Width", -1, 1, 0.5, 0.05, 2) },
            (i, o, v) => ("modify", A("space", "4", i!, o, N(v[0])))),
        D("Swap left and right", Volume, Wave, "Mirrors a stereo sound. Stereo only.", None,
            (i, o, _) => ("modify", A("space", "2", i!, o))),
    };
}
