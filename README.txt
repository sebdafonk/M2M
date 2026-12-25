M2M: Maschine patterns (.mxgrp) to MPC (.mpcpattern) and MIDI (.mid)

HOW TO USE
1. Start M2M.exe (nothing to install).
2. Drop one or more Maschine library folders into the top area (subfolders are read).
3. Choose the output folder.
4. "Match pads" (optional): folder of your existing .xpm kits (example: O:\MPC\MPC_Expansions). No kit is created or changed.
   It is used to put each note on the right pad. Without it, the standard Akai pad order is used.
   A large folder can take several minutes to search: point to the expansion you need to go faster.
5. Convert.

RESULT
<output>\<Library>\Kit-Name 1-96 Bpm.mpcpattern            kit pattern
<output>\<Library>\Kit-Name 1-96 Bpm - Sound.mpcpattern    pattern of an instrument (bass, synth...), if there is one
<output>\<Library>\MIDI\Kit-Name 1-96 Bpm.mid              the same pattern for other software
A .mpcpattern holds a single track, without tempo or kit name: load the kit into the track first, then the pattern.
The tempo is in the pattern name when the library gives it, and always in the .mid file.
In the .mid file, the kit is on channel 10: sound 1 = note 36 (C1), sound 2 = 37, etc.
Basses and melodies have their own track, with their real notes.
"Also copy the .mpcpattern files next to the .xpm kits" never replaces an existing file.
Maschine files are never changed.

SHOWING THE PATTERNS IN MPC
Close MPC before converting into an expansion folder. MPC keeps an index of each expansion and does not see new files:
M2M sets the old index aside (index_backup folder, next to the exe) and MPC rebuilds it when it starts.
If MPC is running, M2M leaves the index alone and tells you: close MPC and convert again.

LIMITS (reported in the log)
- Pad played at several pitches: the .mpcpattern keeps the rhythm, not the pitch. The .mid has the real notes if the sound
  plays at least 3 pitches; otherwise it also keeps the fixed note of the sound.
- Synth sounds (Massive, Monark...): the notes are there, but you have to choose an instrument in MPC.
- "Unknown tempo": the library gives no BPM, the value set in the window is written.
- Swing: computed from a MIDI export made by Maschine. A different swing cycle is reported, not applied.
- Knob automation is not converted.

COMMAND LINE
M2M.exe --out <output> [--kits <folder>] [--bpm 120] [--no-swing] [--next-to-kit] [--log <file>] <folders...>

Rebuild: build.bat (Core.cs, Program.cs, M2M.ico, logo.png). icone.py redraws the icon. mxgrp.py and verif.py are test tools.

LICENSE
GNU General Public License v3, see the LICENSE file.
