using System;
using System.Collections.Generic;

namespace Dendrite.Speech;

/// <summary>
/// Picks the best available speech backend at startup and routes Speak/Silence
/// calls to it. Probe order is NVDA → JAWS → SAPI; the first one whose
/// Initialize() returns true wins. We only attach to a screen reader that's
/// already running so Dendrite never launches one for the user.
///
/// SAPI is only probed when explicitly allowed (the "SAPI fallback" setting).
/// Without it, a machine that has no screen reader running stays silent rather
/// than surprising a sighted user with the system voice.
/// </summary>
public sealed class SpeechManager : IDisposable
{
    private ISpeechBackend? _backend;
    private bool _disposed;

    public bool Available => _backend != null;

    public string? BackendName => _backend?.Name;

    public bool InterruptMode { get; set; } = false;

    public bool Muted { get; set; }

    public void Initialize(bool allowSapi = false)
    {
        var candidates = new List<ISpeechBackend>
        {
            new NvdaBackend(),
            new JawsBackend(),
        };
        if (allowSapi)
            candidates.Add(new SapiBackend());

        foreach (var c in candidates)
        {
            if (c.Initialize())
            {
                _backend = c;
                foreach (var other in candidates)
                    if (!ReferenceEquals(other, c))
                        other.Dispose();
                return;
            }
            c.Dispose();
        }
    }

    public void Reinitialize(bool allowSapi)
    {
        _backend?.Dispose();
        _backend = null;
        Initialize(allowSapi);
    }

    /// <summary>
    /// Everything Dendrite tells the user, from any window, passes through Speak:
    /// this hears each line, muted or not — Program hands it to the activity
    /// log (Diagnostics.SessionLog). A hook rather than a call so this class
    /// stays free of the rest of Dendrite, as the test harnesses compile it alone.
    /// </summary>
    public static Action<string>? Spoken { get; set; }

    public void Speak(string text, bool? interrupt = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        Spoken?.Invoke(text);
        if (_backend == null || Muted) return;
        _backend.Speak(text, interrupt ?? InterruptMode);
    }

    public void Silence() => _backend?.Silence();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _backend?.Dispose();
        _backend = null;
    }
}
