using Dendrite.Speech;
using Dendrite.UI;

namespace Dendrite;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Log.Start();
        SpeechManager.Spoken = text => Log.Write("said: " + text);
        Application.ThreadException += (_, e) => Log.Write("UI exception: " + e.Exception);
        using var speech = new SpeechManager();
        speech.Initialize(allowSapi: false);
        Log.Write("speech: " + (speech.BackendName ?? "none"));
        var open = args.Length > 0 && File.Exists(args[0]) ? args[0] : null;
        Application.Run(new MainForm(speech, open));
    }
}
