using System;

namespace Dendrite.Speech;

/// <summary>
/// One concrete speech route — JAWS, NVDA, or SAPI. Implementations should
/// fail their Initialize() quietly (return false) if their target isn't
/// available, so SpeechManager can move on to the next candidate.
/// </summary>
public interface ISpeechBackend : IDisposable
{
    /// <summary>Short name for the status bar, e.g. "JAWS", "NVDA", "SAPI".</summary>
    string Name { get; }

    /// <summary>
    /// Returns true if this backend successfully attached to its target.
    /// Should not speak, prompt, or launch anything on failure.
    /// </summary>
    bool Initialize();

    /// <summary>
    /// Speak the given text. If interrupt is true, cancel any in-flight speech
    /// first so this text takes priority.
    /// </summary>
    void Speak(string text, bool interrupt);

    /// <summary>Cut off whatever's currently being spoken.</summary>
    void Silence();
}
