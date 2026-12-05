using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

// Copied from Tonic (Tonic/Audio/Library/SoundName.cs), so search reads names the same way in both.
namespace Dendrite.Library;

/// <summary>A musical key read from a name. Mode is null when the name gives a root but not major or minor.</summary>
public readonly record struct SoundKey(int PitchClass, bool? Minor)
{
    private static readonly string[] Names = { "C", "C sharp", "D", "E flat", "E", "F", "F sharp", "G", "A flat", "A", "B flat", "B" };

    public override string ToString() => Names[PitchClass] + (Minor switch { true => " minor", false => " major", null => "" });
}

/// <summary>
/// Reads what a sample's file and folder names say: the words in them, and
/// the tempo and key that sample packs write into names. Built on the names
/// Splice packs actually use, which never say "bpm":
///   GRSP_ZO_123_bass_synth_kbazz_funk_runs_Emin   tempo 123, E minor
///   KSHMR_Hip_Hop_Drum_Loop_19_128                tempo 128 (19 is a loop number)
///   KSHMR_Distorted_Kick_01_C                     a one-shot tuned to C
///   SS_LL_80_synth_loop_kit04_lullaby_bell_plucks_D#Maj
/// </summary>
public static class SoundName
{
    private static readonly Regex Separators = new(@"[_\-\s.,()\[\]{}&+~'!]+", RegexOptions.Compiled);
    // Case-insensitive, because packs write both "D#maj" and "D#Maj"; a lone
    // capital M is still refused in Key ("AM" is an abbreviation, not A minor).
    private static readonly Regex KeyToken = new(
        @"^([A-Ga-g])(#|b|sharp|flat)?(maj|major|min|minor|m)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The tempos sample packs label loops with: anything outside this is a take or kit number.</summary>
    public const int MinBpm = 60, MaxBpm = 200;

    /// <summary>A name split into lower-case words: "KSHMR_Hip_Hop_Kick_01" → kshmr, hip, hop, kick, 01. Keys keep their case-free form ("d#maj").</summary>
    public static List<string> Words(string name) =>
        Separators.Split(name).Where(w => w.Length > 0).Select(w => w.ToLowerInvariant()).ToList();

    /// <summary>The first standalone number in the tempo range, or null. "19" in "Loop_19_128" is passed over.</summary>
    public static int? Tempo(IEnumerable<string> words)
    {
        foreach (var w in words)
        {
            var digits = w.EndsWith("bpm", StringComparison.Ordinal) ? w[..^3] : w;
            if (digits.Length is >= 2 and <= 3 && digits.All(char.IsDigit) && int.TryParse(digits, out var n) && n is >= MinBpm and <= MaxBpm)
                return n;
        }
        return null;
    }

    /// <summary>
    /// The key, from the last word that reads as one — keys come at the end of
    /// Splice names. Only a capital letter counts on its own ("_C" yes, "_c"
    /// no), since a lone lower-case letter is as likely a take ("_a", "_b").
    /// </summary>
    public static SoundKey? Key(string rawName)
    {
        var raw = Separators.Split(rawName).Where(w => w.Length > 0).ToList();
        for (var i = raw.Count - 1; i >= 0; i--)
        {
            var word = raw[i];
            var match = KeyToken.Match(word);
            if (!match.Success) continue;
            var mode = match.Groups[3].Value.ToLowerInvariant();
            var bareLetter = match.Groups[2].Length == 0 && mode.Length == 0;
            if (bareLetter && !char.IsUpper(word[0])) continue;
            // "Am" is A minor, but "AM" is an abbreviation (Americana): a capital M isn't a mode.
            if (mode == "m" && match.Groups[3].Value == "M") continue;
            return new SoundKey(PitchClass(match.Groups[1].Value, match.Groups[2].Value),
                mode.Length == 0 ? null : mode.StartsWith("min", StringComparison.Ordinal) || mode == "m");
        }
        return null;
    }

    private static int PitchClass(string letter, string accidental)
    {
        var pc = char.ToUpperInvariant(letter[0]) switch { 'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, _ => 11 };
        var acc = accidental.ToLowerInvariant();
        if (acc is "#" or "sharp") pc++;
        else if (acc is "b" or "flat") pc--;
        return (pc + 12) % 12;
    }

    /// <summary>
    /// A search typed in plain words: a key ("a minor", "am", "f sharp major",
    /// "bb"), a tempo ("120", "120 bpm"), and everything else as words that
    /// must all appear in the file or folder names.
    /// </summary>
    public sealed record Query(List<string> Words, SoundKey? Key, int? Tempo)
    {
        public bool IsEmpty => Words.Count == 0 && Key == null && Tempo == null;
    }

    private static readonly Regex QueryKey = new(
        @"(?<![a-z0-9])([a-g])\s*(#|sharp|b(?![a-z])|flat)?\s*(major|maj|minor|min|m(?![a-z]))(?![a-z])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static Query ParseQuery(string text)
    {
        var rest = text.Trim();
        SoundKey? key = null;
        var k = QueryKey.Match(rest);
        if (k.Success)
        {
            var mode = k.Groups[3].Value.ToLowerInvariant();
            key = new SoundKey(PitchClass(k.Groups[1].Value, k.Groups[2].Value.Trim()), mode.StartsWith("min", StringComparison.Ordinal) || mode == "m");
            rest = rest.Remove(k.Index, k.Length);
        }
        var words = Words(rest);
        int? tempo = null;
        for (var i = 0; i < words.Count; i++)
        {
            var w = words[i];
            if (w == "bpm") { words.RemoveAt(i--); continue; }
            var digits = w.EndsWith("bpm", StringComparison.Ordinal) ? w[..^3] : w;
            if (tempo == null && digits.All(char.IsDigit) && int.TryParse(digits, out var n) && n is >= MinBpm and <= MaxBpm)
            {
                tempo = n;
                words.RemoveAt(i--);
            }
        }
        return new Query(words, key, tempo);
    }
}
