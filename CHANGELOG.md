# Changelog

What users of GaiaMesen notice. The GaiaLabs site shows these texts in its news and posts them to Discord, so write for someone who does not know this repository.

## Unreleased

- One call to start mapping a game: `open` loads the region's original ROM and its GaiaLabs map, and refuses a rebuilt or patched ROM unless you ask for it; loading a map onto such a ROM now warns
- `call` runs one routine of the game with the registers and memory you choose, returns what it left behind, and puts the emulator back as it was

## 0.10.2 (2026-12-30)

- The list of ready-made scripts now says which only read and which press buttons or change memory, so a mapping session can keep its record clean

## 0.10.1 (2026-12-29)

- Playthrough recordings now mark the parts that a Lua script or a manual CPU change may have influenced, so they are not counted as normal play
- macOS builds are added to a release after the Windows and Linux ones, so a busy macOS build machine no longer delays a release

## 0.10.0 (2026-12-29)

- The first GaiaMesen release: the Mesen Community Edition emulator with a built-in server through which AI tools can run, inspect and debug a game
- Tool-assisted runs: edit input frame by frame, with a TAS Player window and BizHawk .bk2 import and export (SNES controller only for now)
- Playthrough recording for games that have a GaiaLabs map. It is on by default and can be turned off in Preferences
- Downloads for Windows and Linux
