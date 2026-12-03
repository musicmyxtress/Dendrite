using Kiln.Speech;
using Kiln.UI;

namespace Kiln;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        using var speech = new SpeechManager();
        speech.Initialize(allowSapi: false);
        var open = args.Length > 0 && File.Exists(args[0]) ? args[0] : null;
        Application.Run(new MainForm(speech, open));
    }
}
