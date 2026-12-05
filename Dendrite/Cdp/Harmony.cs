using static Dendrite.Cdp.ProcessDef;

namespace Dendrite.Cdp;

/// <summary>
/// Writes the note lists that tunevary and filter varibank read, from settings
/// that can be arrowed by ear: a root note, a chord shape and a progression of
/// root movements. Each line is a time followed by MIDI notes.
///
/// CDP glides between one line and the next. To make a chord hold and then
/// change, each chord is written twice: once where it starts, and again where
/// it starts to move toward the next. Glide sets how much of each chord's time
/// is spent moving, so 0 jumps and 1 slides the whole way.
/// </summary>
public static class Harmony
{
    /// <summary>The longest sound Dendrite makes; the list covers all of it.</summary>
    private const double Cover = 600;

    /// <summary>The closest two lines may be, in seconds; see Timeline.</summary>
    private const double MinGap = 0.001;

    /// <summary>Every chord has this many notes in the file; CDP wants the same count on every line.</summary>
    public const int Voices = 4;

    private const int DiatonicTriads = 16, DiatonicSevenths = 17;

    public static readonly string[] Chords =
    {
        "Single note", "Octaves", "Power chord", "Major", "Minor", "Sus4", "Sus2",
        "Major seventh", "Minor seventh", "Dominant seventh", "Diminished seventh", "Augmented",
        "Stacked fourths", "Whole-tone cluster", "Semitone cluster",
        "Triads in the key", "Sevenths in the key",
    };

    private static readonly int[][] Shapes =
    {
        new[] { 0 }, new[] { 0, 12, 24 }, new[] { 0, 7, 12 }, new[] { 0, 4, 7, 12 }, new[] { 0, 3, 7, 12 },
        new[] { 0, 5, 7, 12 }, new[] { 0, 2, 7, 12 },
        new[] { 0, 4, 7, 11 }, new[] { 0, 3, 7, 10 }, new[] { 0, 4, 7, 10 }, new[] { 0, 3, 6, 9 }, new[] { 0, 4, 8, 12 },
        new[] { 0, 5, 10, 15 }, new[] { 0, 2, 4, 6 }, new[] { 0, 1, 2, 3 },
    };

    public static readonly string[] Progressions =
    {
        "Hold one chord", "I IV", "I V", "I IV V I", "I vi IV V", "I V vi IV", "ii V I",
        "I flat-VII flat-VI flat-VII", "Rising semitones", "Rising whole tones", "Falling minor thirds", "Circle of fifths",
    };

    /// <summary>Root movements in semitones from the root note, kept near it so a loop doesn't drift out of range.</summary>
    private static readonly int[][] Moves =
    {
        new[] { 0 }, new[] { 0, 5 }, new[] { 0, -5 }, new[] { 0, 5, 7, 0 }, new[] { 0, -3, 5, 7 }, new[] { 0, -5, -3, -7 }, new[] { 2, -5, 0 },
        new[] { 0, -2, -4, -2 }, Enumerable.Range(0, 12).ToArray(), new[] { 0, 2, 4, 6, 8, 10 }, new[] { 0, -3, -6, -9 },
        Enumerable.Range(0, 12).Select(k => k * 5 % 12 is var m && m > 6 ? m - 12 : m).ToArray(),
    };

    /// <summary>
    /// The chord a "in the key" shape builds on a root that is this many
    /// semitones above the key note: the major scale's own chord on that
    /// degree, and a major (or dominant) chord on notes outside the scale,
    /// which is how flat-VII and flat-VI are usually played.
    /// </summary>
    private static int[] InKey(int offset, bool sevenths)
    {
        return (((offset % 12) + 12) % 12) switch
        {
            0 or 5 => sevenths ? new[] { 0, 4, 7, 11 } : new[] { 0, 4, 7, 12 },
            2 or 4 or 9 => sevenths ? new[] { 0, 3, 7, 10 } : new[] { 0, 3, 7, 12 },
            11 => sevenths ? new[] { 0, 3, 6, 10 } : new[] { 0, 3, 6, 12 },
            _ => sevenths ? new[] { 0, 4, 7, 10 } : new[] { 0, 4, 7, 12 }, // 7 (V), and notes outside the scale
        };
    }

    /// <summary>The notes of each chord in the progression, in order. Choices are 1-based, as the dialog gives them.</summary>
    public static List<double[]> Steps(double root, int chord, int progression)
    {
        var moves = Moves[Math.Clamp(progression, 1, Moves.Length) - 1];
        var steps = new List<double[]>();
        foreach (var move in moves)
        {
            var shape = chord switch
            {
                DiatonicTriads => InKey(move, false),
                DiatonicSevenths => InKey(move, true),
                _ => Shapes[Math.Clamp(chord, 1, Shapes.Length) - 1],
            };
            steps.Add(shape.Select(s => Fit(root + move + s)).ToArray());
        }
        return steps;
    }

    /// <summary>Drops a note by octaves until it is a MIDI note CDP accepts, and raises a negative one.</summary>
    private static double Fit(double midi)
    {
        while (midi > 127) midi -= 12;
        while (midi < 0) midi += 12;
        return midi;
    }

    /// <summary>
    /// The times and chords, with each chord written where it starts and again
    /// where its glide toward the next begins. A held chord gets two lines too,
    /// since some CDP readers want more than one.
    /// </summary>
    public static IEnumerable<(double Time, double[] Notes)> Timeline(List<double[]> steps, double change, double glide)
    {
        if (steps.Count == 1)
        {
            yield return (0, steps[0]);
            yield return (Cover, steps[0]);
            yield break;
        }
        change = Math.Max(change, 0.005);
        // The hold ends at least MinGap before the next chord. tunevary slows a
        // hundredfold when two lines are 0.1 ms apart (12 s instead of 0.12 s on
        // a 10 s sound) and never finishes at 0.02 ms; at 0.2 ms and wider it runs
        // at full speed. A 1 ms slide still sounds like a jump.
        var glideTime = Math.Max(change * Math.Clamp(glide, 0, 1), MinGap);
        var hold = change - glideTime;
        for (var k = 0; k * change <= Cover; k++)
        {
            var notes = steps[k % steps.Count];
            var t = k * change;
            yield return (t, notes);
            if (hold >= MinGap) yield return (t + hold, notes);
        }
    }

    /// <summary>
    /// How many of the asked-for harmonics filter varibank can take: CDP refuses
    /// any harmonic above the sound's top frequency, so the highest note sets the
    /// limit. 22 kHz fits under both 44.1 and 48 kHz sounds.
    /// </summary>
    public static int HarmonicsThatFit(double root, int chord, int progression, int asked)
    {
        var top = Steps(root, chord, progression).SelectMany(s => s).Max();
        var hz = 440 * Math.Pow(2, (top - 69) / 12);
        return Math.Clamp((int)(22000 / hz), 1, Math.Max(asked, 1));
    }

    /// <summary>tunevary's pitch template: time, then notes. Short chords repeat their top note, which CDP allows.</summary>
    public static string TuneTemplate(double root, int chord, int progression, double change, double glide)
    {
        var lines = Timeline(Steps(root, chord, progression), change, glide).Select(line =>
        {
            var notes = Enumerable.Range(0, Voices).Select(v => line.Notes[Math.Min(v, line.Notes.Length - 1)]);
            return N(line.Time) + " " + string.Join(" ", notes.Select(N));
        });
        return string.Join("\n", lines) + "\n";
    }

    /// <summary>
    /// filter varibank's data: time, then pitch and level pairs. Short chords
    /// fill the spare bands with silent copies of the root (level 0), since
    /// doubled bands would make one note louder than the rest.
    /// </summary>
    public static string FilterData(double root, int chord, int progression, double change, double glide)
    {
        var lines = Timeline(Steps(root, chord, progression), change, glide).Select(line =>
        {
            var pairs = Enumerable.Range(0, Voices).Select(v =>
                v < line.Notes.Length ? N(line.Notes[v]) + " 1" : N(line.Notes[0]) + " 0");
            return N(line.Time) + " " + string.Join(" ", pairs);
        });
        return string.Join("\n", lines) + "\n";
    }
}
