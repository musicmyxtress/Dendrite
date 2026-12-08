# Dendrite

Dendrite is an accessible sound mangler for Windows that runs on the keyboard and talks to your screen reader. It's a front end for the [Composers Desktop Project](https://www.composersdesktop.com/) (CDP), the huge collection of experimental sound-transformation programs by Trevor Wishart and others. Usually you drive CDP by typing commands or through visual GUIs. Dendrite puts more than 100 of its processes into menus, and you change their settings by ear.

It was made by a blind producer, for blind producers. It works with JAWS and NVDA, and falls back to Windows' built-in voice when neither is running.

## What it's like

- **Open a sound, pick an effect, arrow through its settings.** Whenever you change a value, you hear a few seconds of the result, starting from where you last stopped playback. F5 plays it again. F4 plays the same few seconds without the effect, so you can compare before and after. Enter applies the effect to the whole sound.
- **Nothing is ever overwritten.** Each effect makes a new version, and your original file stays untouched. Control+Z and Control+Y step through your versions.
- **Branching history.** Control+H opens History. Each version plays as you arrow onto it. Press Enter on an older version to start a new branch from there. If you undo and then apply a different effect, that also starts a new branch, so you never lose anything you've done.
- **No hand-holding on settings.** Settings go all the way to CDP's own limits. Harsh, broken and glitchy results are welcome, because melting a sound into slag and re-forming it is the point. The only guards are for safety: playback is turned down when a file peaks over full scale (the file itself isn't changed, and Dendrite tells you), broken samples play as silence, sounds are capped at 10 minutes, and a CDP run is stopped if it grows past 2 GB.
- **The CDP manual alongside.** Each effect's settings end with the name of the CDP program it uses, for example "In the CDP manual: blur shuffle", so you can look it up.

The effect menus are Generators, Time, Spectral, Distort, Echo and reverb, Grain, Filter, Modulate, Extend and Volume.

## What you need

- Windows 10 or 11, 64-bit.
- **CDP8**, installed at `C:\CDPR8`. Dendrite doesn't include CDP. Download it free from <https://www.unstablesound.net/cdp.html> and unzip it so the programs end up in `C:\CDPR8\_cdp\_cdprogs`. CDP's own instructions say its folder must have no spaces in its path. Some antivirus programs wrongly flag the CDP zips; this is a known false alarm.
  - If you installed CDP somewhere else, set an environment variable called `DENDRITE_CDP` to your `_cdprogs` folder.
  - If Dendrite can't find CDP, it says so when it starts.
- A screen reader (JAWS or NVDA) is recommended, but it isn't required.

## Installing

1. Download the latest `Dendrite-win-x64.zip` from the [Releases page](../../releases/latest).
2. Unzip it anywhere you like. The Dendrite folder holds `Dendrite.exe`, NVDA's helper file `nvdaControllerClient64.dll`, this README and the license. Keep the exe and the helper file together, and run `Dendrite.exe`. You don't need to install .NET separately; it's included.
3. Windows may say "Windows protected your PC" because the app isn't signed. Choose **More info**, then **Run anyway**.

## Keys

Press F1 in any Dendrite window to hear its keys. These are the main ones.

**Playing**
- Space: play or stop. Shift+Space: loop or stop.
- Escape: stop, or cancel a process that's running.
- Alt+Up and Alt+Down: preview the pitch a semitone up or down. Alt+Home resets it. Control+Enter applies the pitch as a new version.

**Files and versions**
- Control+O: open from Places. Sounds play as you arrow onto them, and Control+F searches every sound folder at once. In Places, Control+Shift+F adds a sound folder, and pressing Delete twice removes one.
- Control+Shift+O: open with the Windows file dialog.
- Control+S: save the current version as a new file.
- Control+Z and Control+Y: undo and redo versions.
- Control+H: history and branches.
- Control+Shift+Backspace: start over from the original (Dendrite warns you first).
- Control+I: says what the sound is.

**Scrubbing** (when no marks are set)
- Left and Right step a tenth of a second and play a short slice from that point. Shift moves a whole second. Hold the key to move fast. Dendrite says the time when you stop.

**Trimming**
- While the sound plays, [ marks the start and ] marks the end, at the point you hear.
- With marks set, Left and Right nudge the last mark by 10 ms (Shift: 100 ms) and play a snippet.
- Control+Space plays the marked part. Control+T trims to the marks. Delete removes the marked part. Backslash clears the marks.

**Effect menus**
- Alt+G Generators, Alt+T Time, Alt+S Spectral, Alt+D Distort, Alt+C Echo and reverb, Alt+R Grain, Alt+L Filter, Alt+M Modulate, Alt+X Extend, Alt+V Volume.

**In an effect's settings**
- Up and Down arrows change a value by one step. Page Up and Page Down change it by 10 steps, and Alt+Up and Alt+Down by a tenth of a step. Home and End jump to the ends of the range. Dendrite speaks each value.
- F5 auditions the effect, and F4 plays the same stretch without it.
- Enter applies the effect to the whole sound. Escape throws it away.
- The "Audition as I change settings" checkbox turns automatic auditioning on or off, and Dendrite remembers your choice.

## Where Dendrite keeps things

- Versions, settings (`prefs.json`) and a log of the current run (`dendrite.log`) are in `%LOCALAPPDATA%\Dendrite`. If something goes wrong, the log is the place to look, and it's handy to attach to a bug report.
- The list of sound folders for Places is saved in `%APPDATA%\Tonic\sound-folders.json`. Dendrite shares this list with Tonic, a DAW by the same author.

## Building from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```
dotnet build Dendrite\Dendrite.csproj
dotnet run --project Dendrite.Check
```

`Dendrite.Check` is the test program. It renders every process with its default settings on a test tone and checks the history and branching logic. It needs CDP installed too.

To make a release build like the one on the Releases page:

```
dotnet publish Dendrite\Dendrite.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o publish\Dendrite
```

## Credits and licenses

- Dendrite is released under the MIT license; see [LICENSE](LICENSE).
- [CDP](https://github.com/ComposersDesktop/CDP8), by Trevor Wishart, Richard Dobson, Archer Endrich and others, is LGPL. Dendrite runs CDP's programs but doesn't include them.
- [NAudio](https://github.com/naudio/NAudio), by Mark Heath, is MIT.
- `nvdaControllerClient64.dll` is from [NVDA](https://github.com/nvaccess/nvda), by NV Access, and is LGPL 2.1.
