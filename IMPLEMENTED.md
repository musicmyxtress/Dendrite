# Implemented features

_Newest first. Browse in AIDE with Ctrl+I._

## 2026-12-04 — Kiln: Tune to notes and Tuned filter bank processes (root/chord/progression note lists); dialog jump keys (Page Up/Down, Alt+arrows, Home/End) and remembered audition-as-I-change checkbox with F5
Two new ways to make noise tonal: Spectral > Tune to notes (CDP tunevary) and Filter > Tuned filter bank (CDP filter varibank). Both are driven by a root note, a named chord and a named progression, with a Glide setting. Process dialogs now have Page Up/Down for 10 steps, Alt+Up/Down for a tenth of a step and Home/End for the range ends. They also remember whether settings audition by themselves; when that's off, F5 auditions.
- Files: Kiln/Cdp, Kiln/UI, Kiln/Prefs.cs, Kiln.Check/Program.cs
- Commit: ab4dffa
