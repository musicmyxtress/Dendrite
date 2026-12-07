# Implemented features

_Newest first. Browse in AIDE with Ctrl+I._

## 2026-12-07 — Dendrite: F4 in effect dialogs plays the audition stretch without the effect, for A/B with F5
In any effect dialog, F4 plays the same few seconds F5 auditions, but as the current version sounds without the effect, so F4 and F5 compare before and after. F4 stops an audition still being made so it can't cut in; generators say there's nothing to compare. F4 no longer opens a named-choice list's drop-down there (Alt+Down still does).
- Files: Dendrite/UI/ProcessDialog.cs, Dendrite/UI/MainForm.cs
- Commit: 0310ee6

## 2026-12-05 — Dendrite: history window and branches (renamed from Kiln)
Control+H opens History: version 0 shows the file name, later versions the effect and its settings, and each plays as you arrow onto it. Enter on an older version makes it version 0 of a new branch; Left and Right move between branches. Applying an effect after undo now starts a branch instead of dropping versions. Kiln is renamed Dendrite, with a new desktop shortcut.
- Files: Dendrite/Audio/Session.cs, Dendrite/UI/HistoryForm.cs, Dendrite/UI/MainForm.cs, Dendrite/Prefs.cs, Dendrite.Check/Program.cs
- Commit: 3e3c25d, 62b0676

## 2026-12-04 — Kiln: Tune to notes and Tuned filter bank processes (root/chord/progression note lists); dialog jump keys (Page Up/Down, Alt+arrows, Home/End) and remembered audition-as-I-change checkbox with F5
Two new ways to make noise tonal: Spectral > Tune to notes (CDP tunevary) and Filter > Tuned filter bank (CDP filter varibank). Both are driven by a root note, a named chord and a named progression, with a Glide setting. Process dialogs now have Page Up/Down for 10 steps, Alt+Up/Down for a tenth of a step and Home/End for the range ends. They also remember whether settings audition by themselves; when that's off, F5 auditions.
- Files: Kiln/Cdp, Kiln/UI, Kiln/Prefs.cs, Kiln.Check/Program.cs
- Commit: ab4dffa
