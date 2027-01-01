# GaiaMesen MCP server

> Ported from [mesen2-mcp](https://github.com/Azarem/mesen2-mcp) (a Mesen2 fork) onto GaiaMesen (a MesenCE fork).
> Tool names, parameters and result shapes are unchanged. What differs from mesen2-mcp: the host targets
> **.NET 10** (like MesenCE), and every host runs in its own **instance folder** so several agents can run
> servers on the same machine side by side (see [Running several hosts](#running-several-hosts-per-agent-isolation)).
> Releases: `GaiaMesen-MCP-<version>-<rid>.zip` on the [GaiaMesen releases page](https://github.com/GaiaLabsDev/GaiaMesen/releases) (each zip holds a `gaiamesen-mcp` folder). The examples below use `gaiamesen-mcp` as the server and folder name; any name works.

A [Model Context Protocol](https://modelcontextprotocol.io) (MCP) server that lets an AI client drive the Mesen emulator and its debugger. It runs headless, talks JSON-RPC over stdio, and exposes 119 tools: load ROMs, step the CPU, read and write memory, set breakpoints, trace execution, take screenshots, record and replay input, and run Lua scripts, all with frame-exact, scriptable control.

GaiaMesen is a fork of [MesenCE](https://github.com/nesdev-org/MesenCE), the community edition of [Mesen2](https://github.com/SourMesen/Mesen2): it keeps the emulator and its desktop UI unchanged and adds the server on top. The server is a regular **.NET 10** application (`dotnet MesenMcpHost.dll`); the server needs no installer and opens no window.

## Features

- **Run and step:** load ROMs and save states, advance frames (optionally without the frame limiter, 200-370 frames per second), step instructions, scanlines or cycles, run until a condition holds.
- **Inspect:** read and write any memory type, snapshot and diff memory, disassemble, call stack, labels (`.mlb`, `.sym`, `.json`), PPU, DMA and sprite state, palettes, tilemaps.
- **Debug:** halting breakpoints with conditions, non-halting count and log breakpoints, execution traces to files, code/data log (CDL), profiler, access counters.
- **See:** in-process PNG screenshots with crop, scale and per-layer rendering.
- **Control input:** hold buttons, play frame-exact sequences, record input to a file and replay it, with the ROM SHA-1 verified.
- **Make TASes:** frame-exact movie editing with a greenzone, lag-frame detection, branches, `tas_try` input searches, RAM search, determinism verification and BizHawk `.bk2` import/export (see "TAS tooling").
- **Script:** Lua scripting with a helper kit and ready-made recipes; atomic `run_script` experiments.
- **Compare:** two ROMs in two slots, replaying the same input and reporting the first divergence (useful for ROM hacks and rebuilds).
- **Stay safe:** save states and recordings are bound to the ROM they were made with, output files are sandboxed to a results folder, and a built-in `self_test` verifies the setup.

The server works with the systems Mesen emulates. The PPU, DMA, OAM and tilemap tools are written for the SNES, and most of the testing was done there; the memory, CPU, breakpoint, trace and scripting tools are generic.

## Quick start

1. Install the [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0). On Linux and macOS also install SDL2.
2. Download the zip for your platform from the [latest release](https://github.com/GaiaLabsDev/GaiaMesen/releases/latest) (`GaiaMesen-MCP-<version>-<rid>.zip`) and extract it to a permanent folder.
3. Add the server to your MCP client (Cursor shown; other clients are covered [below](#5-register-the-server-with-your-mcp-client)):

```json
{
  "mcpServers": {
    "gaiamesen-mcp": {
      "command": "dotnet",
      "args": ["C:/Tools/gaiamesen-mcp/MesenMcpHost.dll"]
    }
  }
}
```

4. Ask the client to `load_rom` one of your ROM files, then `advance_frame` and `take_screenshot`.

No ROMs are included. Use only ROMs you are entitled to use. Games with a DSP or ST01x chip (Super Mario Kart, Pilotwings, Top Gear 3000, ...) also need a dump of the chip's firmware: see [step 3 of the installation](#3-firmware-for-expansion-chip-games).

## Installation

### 1. Requirements

- The [.NET 10 Runtime](https://dotnet.microsoft.com/download/dotnet/10.0) (the "Runtime", not the SDK, is enough). Check with `dotnet --list-runtimes`; you need a `Microsoft.NETCore.App 10.x` line.
- A 64-bit OS: Windows x64, Linux x64 or arm64, macOS x64 or Apple Silicon. Pick the release zip that matches.
- **Linux and macOS only:** SDL2, which the native emulation core links against even when running headless. Linux: `sudo apt install libsdl2-2.0-0` (Debian/Ubuntu) or your distribution's `SDL2` package. macOS: `brew install sdl2`. Windows needs nothing besides .NET.
- An MCP client that can start a stdio server (Cursor, Claude Desktop, Claude Code, VS Code, Codex CLI, ...).
- Your own ROM files. No ROMs are included.
- For games with a DSP-1/2/3/4, ST010, ST011 or ST018 chip: a dump of that chip's firmware (see step 3). No firmware is included either.

### 2. Download

1. Open the [latest release](https://github.com/GaiaLabsDev/GaiaMesen/releases/latest) (all versions: [Releases](https://github.com/GaiaLabsDev/GaiaMesen/releases)).
2. Download the MCP zip for your platform, for example `GaiaMesen-MCP-<version>-win-x64.zip`, `...-linux-x64.zip`, `...-osx-arm64.zip`.
3. Extract it to a **permanent** folder (your MCP client will point at it), not to Downloads or a temp folder:

| OS | Suggested folder |
|---|---|
| Windows | `C:\Tools\gaiamesen-mcp` |
| Linux | `~/.local/share/gaiamesen-mcp` |
| macOS | `~/Library/Application Support/gaiamesen-mcp` or `~/gaiamesen-mcp` |

The zip holds a framework-dependent .NET 10 publish: `MesenMcpHost.dll` (the server), `Mesen.dll` (the emulator integration), the native core (`MesenCore.dll`, `.so` or `.dylib`), the Skia/HarfBuzz libraries, and `lua/lib/` (the Lua kit and recipes). You start the server with `dotnet MesenMcpHost.dll`; there is nothing to install and no installer to run. Each release also lists `SHA256SUMS.txt` to verify the downloads.

Per-OS steps after extracting:

- **Windows:** if SmartScreen or "blocked file" warnings appear, unblock the zip before extracting (right click, Properties, Unblock) or run `Get-ChildItem C:\Tools\gaiamesen-mcp -Recurse | Unblock-File` in PowerShell.
- **macOS:** remove the download quarantine flag: `xattr -dr com.apple.quarantine ~/gaiamesen-mcp`.
- **Linux:** make sure SDL2 is installed (see Requirements). If the native libraries still fail to load, install `libfontconfig1` (needed by SkiaSharp).

### 3. Firmware for expansion-chip games

Most games, including SA-1, Super FX, Cx4, S-DD1 and SPC7110 games, need nothing more. Games with a NEC DSP or Seta ST01x chip run that chip's own program, which is not in the ROM: the emulator needs a dump of it, and none is included. Without it, `load_rom` fails with the code `missing_firmware`, names the file it looked for, and leaves no game loaded.

| Firmware type | File name | Size | Games |
|---|---|---|---|
| `DSP1B` | `dsp1b.rom` | 8,192 bytes | Super Mario Kart and most other DSP-1 games |
| `DSP1` | `dsp1.rom` | 8,192 bytes | Pilotwings |
| `DSP2` | `dsp2.rom` | 8,192 bytes | Dungeon Master |
| `DSP3` | `dsp3.rom` | 8,192 bytes | SD Gundam GX |
| `DSP4` | `dsp4.rom` | 8,192 bytes | Top Gear 3000 |
| `ST010` | `st010.rom` | 53,248 bytes | F1 ROC II |
| `ST011` | `st011.rom` | 53,248 bytes | Hayazashi Nidan Morita Shougi |
| `ST018` | `st018.rom` | 163,840 bytes | Hayazashi Nidan Morita Shougi 2 |

The file must be a combined dump (program ROM followed by data ROM) of exactly that size; split `<name>.program.rom` + `<name>.data.rom` files also work when you place them by hand. Dump the firmware from hardware you own.

There are two ways to provide it:

- **Once for every agent (recommended):** put the file in the `Firmware` folder of your desktop GaiaMesen home folder (Windows: `Documents\MesenCE\Firmware`, or `Documents\Mesen2\Firmware` if you still use a Mesen 2 settings folder; Linux and macOS: `~/.config/MesenCE/Firmware`. A portable desktop install keeps its own folder, which the server does not read. `list_firmware` shows the folder the server reads as `userFirmwareDir`). The desktop UI also puts it there when it asks for the file. Each MCP host copies new files from that folder into its own instance folder before every `load_rom`, so a file added there while hosts are running is picked up on their next load.
- **Per agent:** an agent calls `install_firmware {type: "DSP1B", sourcePath: "<path of the dump>"}`. It copies the file into that host's own instance folder only (`<instance>/Firmware`, the folder set with `--mcp-instance-dir`); it never writes to your Mesen home folder, so it does not affect other agents or the desktop UI. The size must match; a file whose SHA-256 is not the known good dump is still installed, with a warning.

`list_firmware` shows every firmware file, which ones the host has, and whether each matches the known good dump. After loading, `get_rom_info.coprocessor.firmware` (or `get_coprocessor_info`) says which dump the chip runs.

### 4. Check that it starts

The server speaks JSON-RPC on stdin/stdout, so it simply waits for a client. This sends one `initialize` request and should print a JSON line containing `"serverInfo"`:

```
# Linux / macOS (bash, zsh)
echo '{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"check","version":"1"}}}' | dotnet ~/gaiamesen-mcp/MesenMcpHost.dll

# Windows (PowerShell)
'{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05","capabilities":{},"clientInfo":{"name":"check","version":"1"}}}' | dotnet C:\Tools\gaiamesen-mcp\MesenMcpHost.dll
```

Each server process runs in its own instance folder (a new folder under `<temp>/GaiaMesen-mcp/` unless `--mcp-instance-dir` is given) and never writes to the desktop Mesen home folder; native libraries are loaded from next to the host or from a shared read-only cache (`<temp>/GaiaMesen-mcp/.native/`). A ROM is not needed to start. Load one with the `load_rom` tool, or pass `--mcp-rom=<file>` in the client configuration.

### 5. Register the server with your MCP client

Every client needs the same three things: the command `dotnet`, the **absolute** path to `MesenMcpHost.dll` as the first argument, and optional [startup flags](#startup-flags). Use forward slashes in JSON on Windows. Restart the client (or reload its MCP servers) after editing a config file.

**Cursor**: edit `~/.cursor/mcp.json` (all projects) or `<project>/.cursor/mcp.json` (one project), or use Settings, Tools & MCP, Add. Toggle the server on and look for the tool list.

```json
{
  "mcpServers": {
    "gaiamesen-mcp": {
      "command": "dotnet",
      "args": ["C:/Tools/gaiamesen-mcp/MesenMcpHost.dll"]
    }
  }
}
```

**Claude Desktop**: Settings, Developer, Edit Config opens `claude_desktop_config.json` (Windows `%APPDATA%\Claude\`, macOS `~/Library/Application Support/Claude/`, Linux `~/.config/Claude/` where Claude Desktop is available). Same `mcpServers` block as above. Fully quit and restart Claude Desktop.

**Claude Code** (CLI):

```
claude mcp add gaiamesen-mcp -- dotnet /home/me/.local/share/gaiamesen-mcp/MesenMcpHost.dll
claude mcp add --scope project gaiamesen-mcp -- dotnet ./tools/gaiamesen-mcp/MesenMcpHost.dll
```

The second form stores the entry in the project's `.mcp.json` so the whole team shares it. Check it with `claude mcp list`.

**VS Code** (GitHub Copilot agent mode): `.vscode/mcp.json` in the workspace, or the command palette entry "MCP: Add Server". VS Code uses `servers`, not `mcpServers`:

```json
{
  "servers": {
    "gaiamesen-mcp": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["C:/Tools/gaiamesen-mcp/MesenMcpHost.dll"]
    }
  }
}
```

**Codex CLI**: add to `~/.codex/config.toml`:

```toml
[mcp_servers.gaiamesen-mcp]
command = "dotnet"
args = ["/home/me/.local/share/gaiamesen-mcp/MesenMcpHost.dll"]
```

**Any other stdio MCP client**: run `dotnet /path/to/MesenMcpHost.dll [flags]` as the server command, with no extra environment.

Optional settings for any of them: `"env": {"MESEN_MCP_DEBUG": "1"}` writes the host's debug log to stderr (clients show it in their MCP log), and flags such as `--mcp-rom=` and `--mcp-results-dir=` go after the DLL path in `args`. A second entry with its own `--mcp-rom=` gives you two ROMs in two servers (the `slot` argument does the same inside one server):

```json
{
  "mcpServers": {
    "gaiamesen-mcp": {
      "command": "dotnet",
      "args": ["C:/Tools/gaiamesen-mcp/MesenMcpHost.dll"],
      "env": { "MESEN_MCP_DEBUG": "1" }
    },
    "gaiamesen-mcp-rebuilt": {
      "command": "dotnet",
      "args": [
        "C:/Tools/gaiamesen-mcp/MesenMcpHost.dll",
        "--mcp-rom=C:/Roms/my-game-rebuilt.smc"
      ]
    }
  }
}
```

If the client cannot find `dotnet` (common for macOS and Linux desktop apps, which do not inherit your shell `PATH`), put the full path in `command`: the output of `which dotnet`, for example `/usr/local/share/dotnet/dotnet`, `/opt/homebrew/bin/dotnet` or `/usr/bin/dotnet`.

### 6. First session

Ask the client to call `load_rom` with the absolute path of a ROM, then `get_rom_info`, `advance_frame` and `take_screenshot`. When those work, the rest of the tools (see [Tool Reference](#tool-reference)) are available. The built-in `self_test` tool checks the scripting and emulation features on your machine.

## Updating and uninstalling

Stop the server in your client (or quit the client) so the DLLs are not locked, extract the new zip over the folder (delete the old folder first to drop removed files), and restart the client. To uninstall, delete the folder, remove the entry from the client configuration, and optionally delete the Mesen home folder named above.

## Troubleshooting

| Symptom | Cause and fix |
|---|---|
| Client shows the server as failed or "spawn dotnet ENOENT" | `dotnet` is not on the client's `PATH`. Use the full path to `dotnet` in `command`. |
| "You must install or update .NET" | The .NET 10 runtime is missing. A newer runtime alone is not enough unless roll-forward is enabled: install the 10.x runtime or set `DOTNET_ROLL_FORWARD=Major` in `env`. |
| `DllNotFoundException` for `MesenCore` | The native core is missing or from another platform. Re-extract the zip for your OS and CPU; do not mix files from different releases. On Linux and macOS this also happens when SDL2 is not installed (`ldd MesenCore.so` or `otool -L MesenCore.dylib` shows `libSDL2` as not found). |
| Server starts but tools time out | The ROM is large or the machine slow: pass `timeoutMs` to the stepping tool, or use `turbo`. |
| Build or update fails with "file is being used by another process" | The client still runs the old host. Stop the server first. |
| Garbage or JSON errors on the client | Something wrote to stdout. Do not wrap the host in a script that prints; run `dotnet MesenMcpHost.dll` directly. |
| `load_rom` fails with `missing_firmware` | The game has a DSP or ST01x chip and its firmware dump is not installed. Put the file named in the error into your Mesen `Firmware` folder or call `install_firmware` (see [Firmware](#3-firmware-for-expansion-chip-games)). |
| Need more detail | Set `MESEN_MCP_DEBUG=1` and read the client's MCP log, or call `get_capabilities` and `self_test`. |

## Building from source

Only .NET builds are supported: there are no NativeAOT or single-file builds. The server needs the C++ emulation core (`MesenCore`) compiled first, then the managed host is built on top of it. This is exactly what `.github/workflows/mcp.yml` does for every release.

**Prerequisites:** the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), Python 3 (for the tests), and a C++ toolchain:

- Windows: Visual Studio 2022 with the "Desktop development with C++" workload (MSBuild).
- Linux: `clang`, `make`, `zip` and the SDL2 development package (`sudo apt install clang make zip libsdl2-dev`).
- macOS: Xcode command line tools, `brew install sdl2`.

Pick the runtime identifier for your machine: `win-x64`, `linux-x64`, `linux-arm64`, `osx-x64` or `osx-arm64` (`<rid>` below).

```
git clone https://github.com/GaiaLabsDev/GaiaMesen.git
cd GaiaMesen

# 1. Native core. Windows (Developer PowerShell or Command Prompt):
msbuild Mesen.sln -m -p:Configuration=Release -p:Platform=x64 -t:InteropDLL
#    Linux / macOS (copies the core where the .NET build expects it):
make core -j4
mkdir -p bin/<rid>/Release && cp InteropDLL/obj.<rid>/MesenCore.* bin/<rid>/Release/

# 2. Managed host. Run the build once, then publish (the first pass only collects the
#    Skia/HarfBuzz native libraries that go into the embedded Dependencies.zip):
dotnet build   McpHost/McpHost.csproj -c Release -r <rid> --self-contained false -p:OptimizeUi=true -p:SolutionDir=$PWD
dotnet publish McpHost/McpHost.csproj -c Release -r <rid> --self-contained false -p:OptimizeUi=true -p:SolutionDir=$PWD -o dist/gaiamesen-mcp

# 3. Add the native core to the output and check it
cp bin/<rid>/Release/MesenCore.* dist/gaiamesen-mcp/
python tools/verify_release.py dist/gaiamesen-mcp <rid> --deps-zip bin/<rid>/Release/Dependencies.zip
python tools/mcp_smoke_test.py dotnet dist/gaiamesen-mcp/MesenMcpHost.dll
```

On Windows run steps 2 and 3 in PowerShell (the commands work as written; Git Bash would pass `$PWD` as a non-Windows path, so use `$(pwd -W)` there). `dist/gaiamesen-mcp` is the folder the release zip contains. Stop a running server before rebuilding: its DLLs are locked while a client has it open.

## Releasing (maintainers)

GaiaMesen ships one release per version tag: the desktop emulator and the headless MCP server of the same commit, in one GitHub release.

**Version.** `mcp-version.txt` at the repo root is the release version. It is compiled into `Mesen.dll` and `MesenMcpHost` and reported by both as the MCP `serverInfo.version` / `serverVersion`. The tag must be `v<mcp-version.txt>`, optionally with a suffix (`v0.7.0-rc1`). The emulator's own version (About window, settings, `get_capabilities.mesenVersion`) stays MesenCE's 2.x number, so upstream version checks and settings migration are unchanged.

**Cut a release.**

```text
(raise mcp-version.txt, add the version to CHANGELOG.md, commit, merge into master)
```

A tag with a suffix (`v0.7.0-rc1`) makes a prerelease. **Actions > Release > Run workflow** with a tag builds the same thing into a draft release (on the commit it runs on; publishing the draft creates the tag). Releases are made from master only: a tag or manual run on a commit that is not on master fails in the first job.

**What CI runs.** Pushes to master run only the two format checks: nothing is built until a release. Pushes to any other branch (such as `dev`) and pull requests run only `validate.yml`: the clang-format and dotnet format checks, and `mcp.yml` in quick mode, which builds the C++ core, the UI and the MCP server on linux-x64 and runs the smoke test and the ROM-free pytest suite, without uploading anything; it reuses compiled C++ objects from earlier runs and skips LTO. A pull request from a branch of this repository is checked by that branch's push run, not a second time. Every workflow can also be started by hand from the Actions tab.

**What runs.** `.github/workflows/release.yml`, when a push to master changes `mcp-version.txt` (the tag is then created with the release, and a version that has its tag already is skipped), on a `v*` tag push, or on a manual run:

1. `version`: checks that the commit is on master and that the tag matches `mcp-version.txt` (fails early otherwise).
2. `desktop`, `mcp` and `tests`: call `build.yml`, `mcp.yml` and `tests.yml` (`workflow_call`). Every platform is built, macOS included, the MCP job runs the smoke test and the ROM-free pytest suite, and `tests` runs the MesenTests suite on Windows. A failed test stops the release.
3. `release`: names the Windows and Linux assets with `tools/release_assets.py`, writes `SHA256SUMS.txt` and `version.json` (from which the GaiaLabs site lists the version and posts it to Discord, with the text of `CHANGELOG.md` on `master`) and runs `gh release create` with generated notes.
4. `desktop-macos`, `mcp-macos` and `release-macos`: macOS builds run alongside and do not hold the release back. When they are done, `release-macos` adds their assets and `SHA256SUMS-macos.txt` to the release. If one fails, the files of the others are still added; use **Re-run failed jobs** for the rest. Only `release` and `release-macos` have `contents: write`.

**Assets.**

| Asset | From |
|---|---|
| `GaiaMesen-<version>-win-x64-aot.zip` | Windows Native AOT build (no .NET needed) |
| `GaiaMesen-<version>-win-x64.zip` | Windows single-file build (needs the .NET 10 Desktop Runtime) |
| `GaiaMesen-<version>-linux-{x64,arm64}.AppImage` | AppImages |
| `GaiaMesen-<version>-linux-{x64,arm64}-aot.zip` | Linux Native AOT single binary |
| `GaiaMesen-<version>-macos-{arm64,x64}.zip` | macOS Native AOT `Mesen.app` (**unsigned**: the fork has no signing certificate; right-click > Open the first time, or `xattr -dr com.apple.quarantine Mesen.app`) |
| `GaiaMesen-MCP-<version>-<rid>.zip` | Headless MCP server for `win-x64`, `linux-x64`, `linux-arm64`, `osx-arm64`, `osx-x64` (framework-dependent, .NET 10) |
| `SHA256SUMS.txt` | Checksums of all of the above |

The JIT Linux (gcc/clang) and macOS (clang) builds stay CI artifacts only. A missing Windows or Linux asset fails the `release` job before anything is published; a missing macOS asset is left out with a warning (`release-macos` fails only when there is none).

## Startup flags

| Flag | Meaning |
|---|---|
| `--mcp-rom=<file>` | Load this ROM at startup. |
| `--mcp-savestatepath=<file>` | After the ROM, load this state file. It must exist; a sidecar (`<file>.json`) naming another ROM is refused and reported as `startupWarning` in `get_rom_info`. |
| `--mcp-savestateslot=<1-10>` | Load the ROM's numbered save-state slot instead (exclusive with `--mcp-savestatepath`). |
| `--mcp-results-dir=<dir>` | Sandbox for result files, screenshots, traces and every relative output path. Default `<instance folder>/results` (private to the host), never the Documents folder, which OneDrive may redirect. `get_capabilities` shows the effective folder (`resultsDir`, with `resultsDirCloudSynced`). |
| `--mcp-instance-dir=<dir>` | This host's instance folder (its private Mesen home: settings snapshot, saves, save states, CDL, Lua data, named-slot states, temp files, default results). Default: a new unique folder under `<temp>/GaiaMesen-mcp/`. A folder in use by another host is refused (exit code 3). `get_capabilities` shows it as `instance`. |
| `--mcp-lib-dir=<dir>[;<dir>...]` | Extra folders with Lua kit modules (`<dir>/*.lua`) and recipes (`<dir>/recipes/*.lua`). Repeatable, or `;`-separated. They are searched **after** the server's own `lua/lib` (next to the host, else `tools/lua/lib`), so a project kit and the shipped `mesen_kit`/`iog_kit` work together. `get_capabilities` and `list_recipes` list the effective `libDirs`. |
| `--mcp-video`, `--mcp-audio`, `--mcp-input` | Enable video output, audio output, live input devices. All are off by default (headless, fastest). Screenshots do not need `--mcp-video`. |

## Running several hosts (per-agent isolation)

Several agents can each start their own server on the same machine, at the same time, next to a running desktop GaiaMesen:

- **Instance folder.** Every host gets its own folder, which becomes Mesen's home folder for that process: settings, battery saves (`Saves`), save states, debugger files (CDL), `LuaScriptData`, recent games, the state files of named slots (`slots/`), temp files and, by default, the results folder. Default: `<temp>/GaiaMesen-mcp/<date>-<time>-<pid>-<random>/`; set it with `--mcp-instance-dir=<dir>` to keep or reuse one.
- **Locking.** The instance folder is locked while its host runs (`.instance.lock`); a second host asking for the same folder exits with code 3 and a message on stderr, so two hosts can never share one by accident.
- **The user's Mesen home folder is read only.** At start the host copies `settings.json` (a snapshot, never saved back), `Firmware/` and `Saves/` from it into the instance folder, so BIOS-dependent games and existing battery saves behave as in the desktop UI; folder overrides in those settings are ignored. Before every `load_rom` it copies firmware files that appeared there since (files the instance already has are kept). `install_firmware` writes only to the instance's own `Firmware/`. `--mcp-savestateslot` / `load_rom saveStateSlot` read the slot from the instance first, then from the user's `SaveStates`.
- **Explicit flags still win.** `--mcp-results-dir` and `--mcp-lib-dir` work as before. Hosts that share one `--mcp-results-dir` keep their slot states apart (they live in the instance folder); files they write with the same relative name in a shared results folder do of course overwrite each other, so give each agent its own results folder when that matters.
- **Native libraries** are loaded from next to the host (the build copies `MesenCore` there) or from a shared, content-addressed, read-only cache under `<temp>/GaiaMesen-mcp/.native/`; nothing is copied per instance and the core is never loaded from the desktop home folder (which may hold another version).
- **Cleanup.** An automatic instance folder is deleted when its host exits, unless results were written to its default results folder; leftover automatic folders are pruned after 3 days. An explicit `--mcp-instance-dir` is never deleted.
- TAS sessions keep their working files (greenzone and branch states, imported start states, the state-hash sync file) in `<instance>/tas`, so TAS sessions of different hosts never share files; movies you export go wherever you point them (relative paths: the results folder).
- There are no named pipes, mutexes or single-instance checks in server mode (the desktop's single-instance logic is bypassed).

`tools/mcp_isolation_test.py` starts hosts side by side and checks all of this.

## Conventions

- **Transport.** stdout carries only JSON-RPC; native logging goes to stderr. Tool calls run one at a time. An argument that is not in a tool's schema is rejected with an error, not ignored.
- **Watchdog.** Every call runs under a watchdog: `timeoutMs` plus 15 s (120 s when the tool has no `timeoutMs`; `MESEN_MCP_WATCHDOG_GRACE_MS` changes the 15 s). A call that exceeds it returns `{"error": {"code": "timeout", "recentCalls": [...]}}`, the emulator is paused, and the last calls are written to stderr. While that call is still running inside the emulator, other calls return `{"error": {"code": "busy"}}`; `get_server_status` (never blocked) shows the state and the last five calls.
- **Results.** A tool returns one JSON text block (`take_screenshot` also returns a PNG image block). A few tools return plain text (`read_memory` with `format: "hex"`, `get_prg_rom_offset`). `read_memory` formats: `bytes` returns `{memoryType, address, length, truncated, bytes: [...]}`, `words_le` the same with `words`, `base64` with `data`. `read_word`, `write_word` and `write_memory` return `{memoryType, address, value, hex, ...}` and `get_label_address` returns `{label, address, hex, memoryType, cpuAddress}`.
- **Errors.** Expected failures return `isError: true` with `{"error": {"code": "...", "message": "...", "details": {...}}}` (for example `rom_mismatch`, `invalid_condition`, `no_trace`). Unexpected failures return `Error: <message>` text.
- **Stepping tools** (`advance_frame`, `step_*`, `run_script`, `run_until`, `play_input`, `trace_between`, ...) block until done, a breakpoint hits or the timeout expires and return `{stopReason, framesAdvanced, instructionsExecuted, frame, elapsedMs, framesPerSecond, cpu, break?}`. `stopReason` is `done`, `breakpoint`, `break` (BRK/STP exception), `script_done`, `condition` or `timeout`. `cpu` on SNES is `{k, pc, pc24, a, x, y, sp, d, dbr, ps, psFlags, emulationMode}`.
- **Turbo.** `turbo: true` removes the frame limiter for the call. It defaults to on when the server runs without video and audio (about 200-370 frames per second on a desktop).
- **Addresses.** Tools that take a CPU address accept an integer or a `"BB:AAAA"` string. Memory-type names (`snesMemory`, `snesPrgRom`, `snesWorkRam`, `snesCgRam`, `snesVideoRam`, `snesSpriteRam`, `spcRam`, ...) are listed by `list_memory_types`; the short names `cgram`, `vram`, `spcram`, `dsp`, `palette` also work. `dsp` (also `spcdsp`) is the SPC's sound DSP; an expansion chip's memories are `dspProgramRom`, `dspDataRom`, `dspDataRam`, `sa1InternalRam`, `gsuWorkRam`, `cx4DataRam` and so on.
- **Files.** Relative output paths (`dump_memory`, `take_screenshot`, `start_trace`, `save_cdl`, `record_input`, ...) go to the results folder. Scripts write there with `emu.mcp.writeFile(name, bytes, append?)`; names with `..`, absolute paths or drive letters are refused.
- **States.** `save_state_file` writes a sidecar `<path>.json` with the ROM SHA-1; `load_state_file` and `load_rom` refuse a state saved for another ROM (`rom_mismatch`) unless `requireRomMatch=false`.
- **Slots (two ROMs).** Every tool accepts an optional `slot` string. `load_rom {path, slot}` registers the ROM under that name; any other tool called with `slot` first switches to that ROM (the server saves the state and labels of the slot it leaves, and restores the other). `load_rom` with a `slot` makes that slot the active one (the slot it leaves is saved to `<results>/slots/<name>.mss`), so call `switch_slot` before reading anything that belongs to the other ROM. `list_slots`, `switch_slot` and `compare_runs` build on this.
- **Rewind.** `rewind {seconds | frames}` uses the emulator's rewind history (granularity 30 frames), lands exactly that far back and leaves the emulator in normal mode with Lua callbacks intact. It replies `{framesRewound, frameBefore, frameAfter, jumps, forwardFrames}`; with no or too little history it refuses (`rewind_unavailable`, `rewind_insufficient_history`, both with `rewindAvailableFrames`) and restores the state unless `allowPartial` is set. For repeatable time travel prefer `save_state_file`/`load_state_file`.
- **Events.** The server sends `notifications/mesen/event` notifications. By default: `breakpoint_hit` (halting breakpoints and exception breaks only; step completions are not events), `game_loaded`, `game_paused`, `game_resumed`, `emulation_stopped`. `subscribe_events` selects the set and adds `state_loaded`, `frame_end`, `script_log` and `error`.

## Expansion chips

The core emulates every SNES expansion chip. The ones with a processor of their own are separate CPU types in the tools: `NecDsp` (DSP-1/1B/2/3/4, ST010, ST011), `Sa1`, `Gsu` (Super FX), `Cx4` and `St018`. `get_rom_info.cpuTypes` lists the CPUs of the loaded game, `get_rom_info.coprocessor` (also `get_coprocessor_info`) names its chip, its CPU type, its memory types and, for DSP chips, the firmware in use. Games with a DSP or ST01x chip need a firmware dump: see [Firmware](#3-firmware-for-expansion-chip-games).

- **State.** `get_emulator_state` returns the main CPU plus `coprocessors` (the SPC and the chip). `get_emulator_state {cpuType}` and `set_cpu_state {cpuType, state: {cpu: {...}}}` read and patch one chip's registers. `cpuType` accepts the enum names and the aliases `dsp`, `dsp1`, `superfx`, `sa-1` and `chip` (the loaded game's chip). A CPU the game does not have is refused with `cpu_not_present`.
- **Stepping.** `step_instruction {cpuType, count}` steps that CPU; the rest of the console runs along with it. `get_disassembly`, `get_callstack` and `get_profiler_data` also take `cpuType`.
- **Breakpoints.** A breakpoint watches the CPU of its `memType` (`necDspMemory` / `dspProgramRom`: the DSP; `sa1InternalRam`: the SA-1; `spcRam`: the SPC) or the CPU given with `cpuType`. The SA-1 and the Super FX run code from the cartridge ROM, so to break on them use `cpuType` with `cpuDebug` or `snesPrgRom` addresses. Count/log hits of another CPU carry `cpuType`, `pc` and `regs` (every numeric register of that CPU), and conditions use that CPU's registers.
- **DSP addresses.** DSP program addresses are byte offsets: instruction word `n` is at `n * 3` in `necDspMemory` / `dspProgramRom` (the `PC` register counts words).
- **Tests.** `tools/tests/test_chips.py` runs all of this in CI on generated DSP-1 and SA-1 test ROMs with a fake firmware; its `smk` tests use Super Mario Kart and the real DSP-1B dump when `GAIAMESEN_SMK_ROM` and `GAIAMESEN_FIRMWARE_DIR` are set.

## Disassembly, assembly and the GaiaLabs map

`get_disassembly` shows the debugger's view, which decodes only what has run. The tools below read any code on demand, so an agent needs no disassembler script of its own.

- **`disassemble`** lists a range for any CPU (65816, SA-1, SPC700, DSP, Super FX, Cx4, ...). Start at `address`, `prgOffset` (decimal ROM offset as in gaia `blocks.json`, or `"0x..."`) or `label`; stop at `end`/`length`, `count` or, with `stopAtEnd`, the first return or jump. 65816: `m` and `x` give the starting sizes (`true` = 8-bit), `REP`/`SEP` change them along the way, and an instruction the code/data log has seen run is decoded with the M/X it ran with (`stateFromRun`; `useRunState: false` turns that off). `format`: `json` rows, a `text` listing, or `gaialabs`.
- **`trace_code`** (65816 / SA-1) follows branches and jumps from one or more entries, carries M/X through `REP`, `SEP`, `PHP` and `PLP`, and returns the instructions, branch-target labels, calls (followed with `followCalls`), indirect jumps it cannot follow, M/X `conflicts` (one place reached with two states) and the ROM `ranges` reached as `{start, end}` decimal offsets, the form of a gaia part. `stopAtCop` ends a path at `COP` (Quintet games put script operands after it). It never writes the code/data log: a traced byte is a reading, not evidence that it ran.
- **`assemble`** uses Mesen's assembler (65816, SA-1, NES, PCE, Game Boy, SMS). It returns the bytes and errors per line; `write: true` writes them into memory (ROM edits stay in memory), `replaceBytes` pads with NOPs and refuses longer code, and the reply carries the original bytes as a ready `write_memory` undo. GaiaLabs spacing (`$0010, X`) is accepted.
- **`format: gaialabs`** prints asm in the GaiaLabs style: `Name {` blocks, `  sublabel:` lines for branch targets, `; {offset}` tags with the decimal ROM offset, `$&name` / `$@name` for 2- and 3-byte ROM references, `code_XXXXXX` (ROM offset in hex) for unnamed code, and a `!name HHHH` define for each RAM or register name. It is a static reading for code the map does not cover yet: the data bank is not followed (absolute operands below `$2000` are taken as WRAM, `$2000-$7FFF` as registers, the rest as the program bank) and direct page operands stay numbers.

**The GaiaLabs map.** gaia-kit stays the one source of the documented asm; the server reads it rather than rendering it again.

- **`load_gaia_db`** imports a game of a gaia-games checkout as labels: `names/*.json` (ROM offset to name), `mnemonics.json` (RAM and register names), `notes/<region>/comments` and, with `notes: true`, the part notes. The game and region are found by the loaded ROM's SHA-1; the folder is `root`, `GAIA_GAMES_DIR`, or the working directory (the gaia docs start the server in gaia-games). After it, breakpoints, call stacks, traces and the tools above use the map's names. The reply has `romIsOriginal` and, when the loaded ROM is not the region's original (a rebuilt or patched ROM, given with `game` and `region`), a `warning`: the names sit by ROM offset and fit such a ROM only where it keeps the original's layout.
- **`open`** sets up a mapping session in one call (see "The game kit: open and call" below).
- **`get_gaia_asm`** returns the routine around an address from the extract (`local/<game>/extracted/<region>`, or `GAIA_LOCAL` from `.env.local`), exactly as gaia-kit wrote it, with the file's defines. It says when the place is not in the extract (still `Binary`, or not extracted), and when the extract is older than the map (`npm run extract <game> <region>`).
- **`get_run_facts`** compares a ROM range of the code/data log (this run, plus any `load_cdl`) with the map: the M/X each executed instruction ran with against `overrides.json` (agree, differ, not run), the places where the logged M/X differs from what the instruction before leaves (after a call or a fall-through: override candidates), and the entry points and jump targets the log saw with their names. The log ORs every run together, so an instruction that ran both 8-bit and 16-bit reads as 8-bit. These are candidates: the map is never written.
- **`get_addressing_stats`** (65816) shows how the code that ran addresses memory, as material for structs and tables. It walks the instructions of the code/data log in a ROM range (default the whole ROM), with the M/X they ran with, and groups every memory operand by mode: `variables` (direct, absolute and long operands, with the places that read, write or read-modify-write them, the width in bytes, the routines and the RAM name), `indexed` (`,X` / `,Y` operands), `recordFields` (the indexed operands below `$100` per index register: the usual sign of a record whose address is in X or Y, so the offsets are its fields) and `pointers` (`(dp)`, `(dp),Y`, `[dp]`, `[dp],Y`, `(dp,X)`, `(sr,S),Y`), each with the fields read through it by the Y offset that an `LDY #imm`, `INY` or `DEY` just before gives. Counts are places in the code, not run-time hits. Direct page names assume D = 0; a routine that points D at a record makes its direct operands fields of that record.
- **Tests.** `tools/tests/test_asm.py` covers all seven tools, `open` and `call` on the generated test ROM and a small fake gaia-games folder.

**What DMA moves (recipe `dma_census`).** `run_recipe {name: "dma_census", frames: 600}` logs every DMA while the game runs and says what it carries: BG tiles (with the bpp of that layer in the current BG mode), a BG tilemap (with `linearTilemapShare`, the share of entries that count up one by one: near 1 means a bitmap-like layout), sprite tiles, mode 7 map or tiles (by port, or both when interleaved), palette, OAM, WRAM or another register. Each transfer gives the channel, VRAM word address and size, the source as a CPU address plus a `prgOffset` or `wram` offset, and the first source bytes (`sample`). A transfer is classified with the PPU registers when it starts and again at the end of that frame (games often fill VRAM in forced blank before they point a layer at it); when several uses match the same VRAM (sprite tiles at the same place as BG tiles, say) the rest are in `alsoMatches`. Repeats are counted, not listed again, and HDMA channel setups are listed under `hdma`. Arguments: `maxEvents` (400), `sample` (16 bytes), `vramOnly`.

## Playthrough mapping

Players help map a game by playing it. While a SNES game runs, GaiaMesen records what the play reached and writes it to a **mapping bundle** (`.gmap`) when the game closes. The bundle holds offsets, flags and counts only: no ROM bytes, no screenshots, no save states. The same recorder runs in the desktop app (on by default) and in the server (`mapping_session`), so agents and players produce one kind of evidence.

- **Packs.** A pack is `games/<game>/regions/<region>/mapping.json` in gaia-games (schema `schema/v1/mapping.schema.json`). It names the work RAM values that mark the moment of play (`segments`, such as the scene and the menu), changes worth a note (`events`, such as HP down or an item gained) and RAM ranges to keep at the end of each segment (`watches`). The desktop app takes the pack from a local gaia-games checkout (the **gaia-games folder** preference or `GAIA_GAMES_DIR`), else downloads the published one (`mapping/index.json` on gaia-games `main`, refreshed at most every 12 hours). A game without a pack (not mapped yet, or a patched ROM) is recorded too: its segments are cut every 5 minutes, at state loads and resets, and the manifest lists `variableCandidates`, the work RAM bytes that changed rarely and mostly around loads (64+ new code bytes or 8 KB+ of DMA within two frames), which are the likely scene and mode variables of the game's first pack. The ingest service files such bundles under `unknown/<rom sha1>`, so the games played most show up before anyone maps them.
- **Segments.** The session is cut where a segment variable keeps a new value for `settleFrames`, at a state load and at a reset. Each segment has the bytes first run (`newCode`) and first read (`newData`) in it (first-seen order, from the core), the routines it called with call counts, the work RAM it read and wrote with counts, the pack's watches at its end, BRK/COP/STP/WDM-like suspects and code run over data, and its `taint`: `cheats`, `debugger` (desktop debugger windows were open), `memoryWrite` (`write_memory`, `write_word`, `assemble` with `write`), `script` (a Lua script was loaded or run through the server: `load_script`, `run_script`, `run_recipe`, a `lua` condition of `run_until`, `self_test`; a script that stays loaded marks every segment it runs in, also in a session started after it was loaded), `cpuState` (`set_cpu_state`), `suspect`, `logRestarted`. The server's own read-only scripts (screenshots, Lua-backed breakpoints, the function list) do not mark segments. Merges leave tainted segments out, so unload scripts (`list_scripts`, `unload_script`) before a clean recording. A state load starts a segment with the work RAM hash and whether cheats were on, so state-heavy play still counts.
- **Bundle files.** `manifest.json` (session, ROM SHA-1/CRC32/size, game, region, pack version, counts), `session.cdl` (CDLv2 of this session only), `segments.json`, `events.jsonl`, `dma.jsonl` (each DMA source/target/size class, as the `dma_census` recipe classifies it), `indirect.jsonl` (`JMP`/`JSR`/`JML` through a pointer: site, table, target, M/X, count) and `suspects.jsonl`. A reader refuses any other file.
- **Where bundles go.** With a gaia-games checkout: `local/<game>/sessions/` (git-ignored). Otherwise the app's `Mapping/Sessions/<game>/` folder (`Sessions/unknown/` for a game without a pack). Sessions shorter than 30 seconds are dropped. When **send bundles** is on, a copy waits in `Mapping/Outbox` until the ingest service takes it (`services/gmap-ingest`, a Cloudflare Worker that keeps bundles in a private R2 bucket and one row per session in D1; `GAIAMESEN_INGEST_URL` overrides the endpoint).
- **Opt out.** Settings > Preferences > Advanced > Playthrough mapping: record, send and download packs are separate switches. The first recorded game shows a one-time notice with a link to the GaiaLabs page; answering No turns recording off. Netplay and movie playback are never recorded.
- **Tools.** `mapping_session {action: start|stop|status}` records in the server (with or without a pack; `intervalFrames`, `loadNewCode` and `loadDmaBytes` tune the pack-less mode); `load_mapping_bundle` merges a bundle's log into the current one; `get_segment_facts` lists a bundle's segments with names from the loaded labels; `merge_mapping_bundles` sums bundles (coverage per bank, bytes run by 2+ sessions) and can write one CDLv2; `get_naming_candidates` proposes names: routines and RAM used almost only under one value of a segment variable (share ≥ 0.95), and the routines that ran just before each event. In gaia-kit, `trace` and `census` take a `.gmap` (less what tainted segments reached first), `bundles` sums the scene variable candidates with their mnemonics names, and `bundles --help-wanted` lists the Code parts nothing ran yet.
- **Tests.** `tools/tests/test_mapping.py` records the generated mapping test ROM (a scene variable, a pointer-table call and a DMA every frame) and checks the bundle, its segments, indirect calls, DMA classes, state loads, the memory-write, script and cpuState taints and the bundle tools.

## Breakpoints and conditions

`set_breakpoints` takes a list of `{callbackType (read|write|exec, comma list), startAddress, endAddress, memType, condition, action, maxLogged, name}`.

- `action: "break"` (default) is a native breakpoint that halts emulation. Its `condition` is checked with the native expression evaluator (a bad one fails with `invalid_condition`).
- `action: "count"` and `"log"` never halt. They run as a hidden Lua script, so their conditions use this subset of the Mesen syntax: `value`, `oldvalue`, `address`, `pc`, `a`, `x`, `y`, `sp`, `d`, `k`, `dbr`, `ps`, `frame`, `[addr]`, `{addr}` and `&& || ! != ^ /`. `action: "halt"` is accepted as an alias of `break`. Read the counts and logged rows with `get_breakpoint_hits`. The counts include every hit up to the moment the stepping tool stopped (they are also published on the debugger break that ends `advance_frame` and the other stepping tools, not only at the end of each frame).
- **Addresses in hits.** A breakpoint on the CPU type (`memType: "snesMemory"`, the default) reports the address the code used, bank alias included: `$00:82F8` and `$80:82F8` are different breakpoints, and a WRAM write by code running with DBR `$81` is reported as `0x8109EC`. Each hit row therefore also carries `memType`, `absType`/`absOffset` and `wramOffset`, `prgOffset`, `sramOffset` (and `pcPrgOffset`, `pcWramOffset` for the pc). To avoid aliases altogether, break on `snesPrgRom` (offsets in the ROM file) or `snesWorkRam` (offsets in WRAM). In Lua callbacks use `kit.wramOffset(addr)`.

## Lua scripting

`run_script {code, frames, includes?}` pauses, loads the script, advances, collects the log and the result, and unloads it. `load_script` keeps a script running across calls. To watch the boot code use `run_script {fromReset: "power"}` (or `"soft"`), or `load_rom {paused: true}` followed by a script call: the console is stopped before its first boot instruction, the script is loaded there, and `frames` counts from the boot (see "Boot from a reset" below). The server prepends a one-line prelude (user line numbers do not shift) that adds:

- `emu.mcp.result(table)`: store a JSON result (about 90 KB limit; read it with `get_script_result`).
- `emu.mcp.done()`: stop the run early (`stopReason: "script_done"`). It may be called inside a callback or at script load (the run then ends at once, `framesAdvanced: 0`); `kit.finish(result)` does the same after storing the result.
- `emu.mcp.writeFile(name, bytes, append?)`: write into the results folder; returns `nil, err` if refused.

`io` and `os` are not available to scripts.

**Output limits (T-31).**
- The native log keeps the last 500 rows; the server reads it (4 MB buffer, so row length does not matter) between frame chunks into a 5000-row ring (`get_script_log`). A script that logs 500 or more rows between two harvests loses the oldest rows. Prefer a few compact lines, `emu.mcp.result` (about 90 KB), or `emu.mcp.writeFile` for bulk data.
- `emu.mcp.writeFile` has no size limit besides disk space. The script queues the data and flushes about 48 KB per frame; `run_script` keeps advancing frames after the requested count (within `timeoutMs`) until the queue is empty, so a 600 KB file written in one call arrives complete. A call that returns `true` has queued the data. If the script is unloaded, or the run stops (`timeout`, breakpoint) before the queue is empty, the rest is lost, and the reply says so.
- The `run_script` reply reports this: `writes` = `{writeCalls, bytesQueued, bytesWritten, bytesPending, complete, warnings[]}` and `logTruncated` (true when output was lost or data is still pending). `filesWritten` lists the bytes that were actually kept. `filesWritten` entries get `truncated: true` (with the bytes kept) when a file's data was cut off or is still queued. `list_scripts` shows `pendingWriteBytes` and `unload_script` returns `lostWriteBytes` when queued data is dropped.

**Boot from a reset (T-42).** `load_rom` resumes emulation at once, so by the time a later call arrives the game has run on. Three ways to start at the boot code:
- `load_rom {path, paused: true}` loads the ROM, power-cycles it and stops before the first instruction (`boot.frameAfter` is 0, `boot.cpu.pc24` is the reset vector). With a save state it just stays paused at that state.
- `run_script {fromReset: "power"}` (also `true`) cold boots: RAM is re-initialized and the frame counter restarts at 0. `fromReset: "soft"` is the reset button: WRAM is kept and the frame counter continues. The reply has `reset` with the CPU state at the reset vector. `run_recipe` accepts it too.
- `reset {mode: "soft"|"power"}` does the same on its own and leaves the console paused at the reset vector; load a script afterwards. (Before 0.6.0 `reset` did nothing.)
A power cycle builds a new debugger, so scripts loaded earlier (and Lua-backed `log`/`count` breakpoints) are dropped (`scriptsDropped`); native breakpoints and labels are re-applied. A script sees the first instruction. The CPU address of `$4200` writes is `$80:4200` in this game (callbacks are per address, so register both `$004200` and `$804200`, or use a wide range).

**Memory callbacks (T-36).** These behaviors are measured on the SNES core; the server does not change them:
- The address a callback receives is the full effective CPU address (24-bit for banked accesses, for example `0x7E0036` or `0x80C000`), not an offset. A work-RAM callback registered on `$1000-$1FBF` can therefore receive addresses above `$FFFF` (long-addressed accesses in other banks that alias WRAM). Mask with `& 0xFFFF`, or use `kit.wramOffset(addr)` to get the WRAM offset (it returns `nil` for non-WRAM addresses).
- A direct-page access is reported at its effective address (`0x36`, `0x000036`), not as `0x7E0036`.
- A write callback runs before the write: `emu.read` inside it returns the old value, the `value` argument is the new one. To see the value after the write, read it in an `endFrame` callback or the next exec callback.
- The CPU `pc` you read inside a memory callback (`emu.getState()`) is already past the accessing instruction: an NMI `INC $36` reports `80:8381`, the address following the opcode and operand bytes, not the instruction's start. For the instruction address, add an exec breakpoint on the same code, use `get_disassembly` just before that PC, or log the access with `set_breakpoints` (`action: "log"`), whose hits carry `pc`, `pcHex` and `pcPrgOffset`.
- A callback on a bus type (`snesMemory`) for `$7F0000-$7F00FF` got no hits in 78 idle frames; this is not understood yet. Use the `snesWorkRam` callback type (WRAM offsets `$10000-$100FF`) for `$7F` work RAM.

`emu.createSavestate` works only inside an exec memory callback.

`includes: ["mesen_kit", "iog_kit", "tas_kit"]` loads modules from the lib folder:

- `mesen_kit`: `kit.r8/r16/w8/w16`, `kit.setBit/getBit`, `kit.frame`, `kit.onFrame`, `kit.machine`, `kit.pulse/stopPulse`, `kit.topCounts`, `kit.wramOffset(addr)`, `kit.finish(result)`.
- `tas_kit`: TAS helpers (`tas.play`, `tas.lag`, `tas.series`, `tas.rng`, `tas.mask`, `tas.buttons`, `tas.movieInput`, `tas.frame`); see "TAS tooling".
- `iog_kit` (Illusion of Gaia): `iog.warp{scene, x, y, facing, scroll, flags, quick, ...}` (`quick = true` writes only `sceneNext`, keeps the scene's default spawn and ignores x/y; a scene other than the default without x/y uses it automatically; it also works from the title screen after about 450 frames; the result has `inputLocked` (`$065A != 0`) and `bannerShown`, waits up to `unlockWait` extra frames (default 60) for the joypad, and returns `ok: false, reason: "input_locked"` if it is still locked), `iog.setEventFlag/getEventFlag`, `iog.state()`.

`list_recipes` and `run_recipe {name, args?, frames?}` run ready-made scripts from every lib folder: `warp`, `census_pc`, `exec_coverage`, `dma_census`, `tas_title_skip`, `tas_rng_scan` plus your own. In a recipe the Lua table `args` holds the arguments. `run_until` takes `includes` as a top-level argument too.

**What a recipe writes.** A recipe begins with header lines: `-- description:`, `-- includes:`, `-- frames:`, `-- writes:` and `-- args:`. `writes` is `none` (it only reads), `input` (it presses buttons), `memory` (it pokes RAM, as `warp` does) or `cpu` (it changes CPU registers). `list_recipes` returns it as `writes`, with `readOnly` true for `none`; a recipe without the line counts as `memory (not stated)`. What a writing recipe reaches is a test, never evidence of what the game does by itself, and none runs during a playthrough recording: reach the place by a save state first. Of the shipped recipes, `census_pc`, `exec_coverage` and `dma_census` are read-only, `tas_title_skip` and `tas_rng_scan` write input, `warp` writes memory.

**The game kit: open and call.** Every game kit has four recipes with the same names and arguments: `open`, `facts`, `goto` and `call`. `facts` and `goto` know the game and live in the game's kit (`--mcp-lib-dir`); `open` and `call` are the same for every game, so they are tools of the server:

- **`open {game?, region?, romPath?, rebuilt?, reload?, paused?, notes?, root?}`** checks or sets up a mapping session. The ROM is `romPath` when given, else the one already loaded when it is the region's original, else the original whose path gaia-games keeps in `<GAME>_<REGION>_ROM` (the environment, else `.env.local` of the gaia-games folder; for example `IOG_US_ROM`). Without `game` and `region` they are found by the SHA-1 of that ROM. A ROM whose SHA-1 is not the region's `sha1` in `games/<game>/game.json` is refused with `not_original` before anything is loaded, unless `rebuilt: true`; without `rebuilt` a loaded rebuilt ROM is replaced by the original. Then the map is loaded as `load_gaia_db` does. The reply: `ok` (the original or, with `rebuilt`, the ROM given; the map loaded; no scripts), `game`, `region`, `rom {path, sha1, originalSha1, isOriginal, action: kept|loaded, source, replaced?}`, `sha1Matches`, `map`, `scriptsLoaded` (a mapping session must run none), `mappingSession`, `serverVersion`, `frame` and `warnings`. It works before any ROM is loaded: `open {game: "iog", region: "us"}` is the first call of a session. Bringing the game to its main loop is the game kit's part (`goto`).
- **`call {label | address | prgOffset, a?, x?, y?, m?, xflag?, carry?, dbr?, d?, mem?, read?, maxInstructions?, timeoutMs?}`** (65816) runs one routine to its return and puts the state back. It takes a save state, sets the registers given (`m` and `xflag` are 8 or 16; `a` is the full 16-bit accumulator), writes `mem` (`{"0x7E0400": 5, "$0410": [1, 2], "player_x": {"value": 300, "size": 2}}`: keys are hex CPU addresses or labels, a number is one byte; ROM is refused, since a save state does not undo ROM writes), pushes a JSL frame below the current stack with the current PC as the return address, and runs until the stack is back above that frame. So routines that end in `RTL` and in `RTS` both return (`returnKind`), and one that drops its return address is caught too. The reply has the registers at the return, the `read` items (addresses, labels or `{address|label, length}`, each with `before` and `after`), the exact `instructions` count, `cycles`, `framesCrossed` (NMI and IRQ handlers run as on the console), `given` and `leftAsItWas`: every register the caller did not set, by name and value, so a result that depends on one of them shows it. Then the save state is loaded again (`stateRestored`). After a frame step the emulator is paused inside an instruction; a save state holds the end of that instruction, so that is the state `call` starts from and puts back (`pausedMidInstruction`). In a playthrough recording a call marks the segment (`cpuState`).

## TAS tooling

Tools, a Lua API and a BizHawk `.bk2` bridge for making and replaying tool-assisted speedruns (SNES). The workflow follows the [TASVideos TASing guide](https://tasvideos.org/TASingGuide): a movie of per-frame input, a greenzone of save states so any frame can be reached and re-recorded quickly, lag-frame detection, branches, searches for better input, and a determinism check before the movie is exported.

**Frame model.** *Position* F is the number of frames stepped from the movie start. Row F of the movie is applied at the vblank controller poll of the step F to F+1, and the game reads it in that same step. The state at position G therefore shows the effect of rows 0..G-1 (the same convention as BizHawk's frame count). A row is a *lag frame* when the game did not read the pad before the next poll; that is known one frame later, so the flag of row r is final at position r+2 (`tas_get_input` shows `unknown` until then, and `tas_lag_log` reports the newest row as `provisional`, using the core's `InputReadSoFar`).

**Session.**

- `tas_new {start: "power"|"reset"|"state"}` starts a session. It applies the *sync settings* (the emulation settings that affect reproducibility), puts the console at the movie start, hooks the movie into the controller ports and saves the frame 0 anchor of the greenzone. While a session is active the movie drives the pads (`set_input`/`play_input` overrides are cleared). `tas_set_mode` switches read-only (playback, input protected) and read-write (recording/editing), or ends the session (`off`).
- Sync settings: `ramPowerOnState` (default `allZeros`, because the usual random power-on RAM makes every power cycle different), `enableRandomPowerOnState=false`, `region`, `spcClockSpeedAdjustment`, `ppuExtraScanlinesBeforeNmi/AfterNmi`, `gsuClockSpeed`, `allowInvalidInput`, `enableStrictBoardMappings`, `port1`/`port2` (`snesController` by default; a port without a pad gives no input and no lag detection). They are stored with the movie. Mesen loads the ROM's battery file on power-on; remove it for a clean start (the session reports a warning).
- Only plain SNES pads are driven (no multitap). Each row holds 8 port masks; BK2 export writes `portsUsed` ports (default 2).

**Navigating.** `tas_step {frames, buttons?}` moves by frames (negative goes back, `skipLag` skips lag frames), `tas_seek {frame}` goes to an exact frame, `tas_play` plays on. Forward moves run the emulator, backward moves load the nearest greenzone state at or before the target and run forward. Savestates are kept at `<results>/tas/greenzone/<session>/` (every `greenzoneInterval` frames, default 60, at most `maxGreenzoneStates`, default 300; the state with the smallest gap to its neighbours is evicted first; frame 0 is never evicted). `tas_greenzone` shows, captures (optionally pinned), clears or prunes it; `tas_set_mode` changes the interval and the limit.

**Editing.** `tas_edit {op}`: `set` (rows or run-length `sequence`), `press`, `release`, `toggle`, `clear`, `insert`, `delete`, `truncate`, `copy`, `paste`, `marker`, `subtitle`. An edit at frame e invalidates greenzone states after e and the lag flags from e. With `restore=true` (default) an edit before the current position moves the emulator back to the edit point. In read-write mode the movie grows as you step past its end (the stepped input is recorded). `tas_get_input` and `tas_lag_log` read the movie and the lag flags back (`.` input read, `L` lag, `?` unknown).

**Rerecords.** The rerecord count goes up when a seek in read-write mode loads a state while the position is later than the loaded frame, on `tas_branch_load` and by one per `tas_try` candidate. It is stored in the BK2 header.

**Branches.** `tas_branch_save|load|list|diff` keep named copies of the input with a save state; `tas_branch_diff` reports the first differing frame and the ranges. `tas_try` and `tas_scan_delay` run candidate input from the current position (each from the same state), read watched values and the lag count after `runFrames` (or stop early at `until`), report the first frame `target` holds, and pick the best by `score {watch, goal: max|min}` or by `target`; `commit` (`best` or a candidate index) writes the chosen candidate into the movie. The movie and the position are restored after the search.

**Search and watches.** `ram_search_start|filter|list` is a RAM search over the emulator (equal, notEqual, greater, less, greaterEqual, lessEqual, between, changed, unchanged, increased, decreased, delta; compared with a value, the previous or the initial snapshot). `watch_set` defines named watches and `watch_sample` steps frames recording them (through the TAS position when a session is active).

**Determinism.** `tas_verify {runs, checkpointEvery, compare, record}` replays the movie from its start (`runs` times, default 2), hashes the machine state (WRAM, VRAM, CGRAM, OAM, SPC RAM, save RAM, CPU registers) every `checkpointEvery` frames (default 600), and reports the first divergent checkpoint. `record=true` stores the hashes in the movie (and in `Mesen.json` of an export); `compare=true` checks the replay against stored hashes, for example after an import. Run it before submitting: a movie that does not replay identically twice will not sync anywhere else.

**Files.** `tas_export_bk2` / `tas_import_bk2` read and write BizHawk `.bk2` (the format TASVideos accepts for SNES). The ROM SHA-1 is checked on import (`rom_mismatch`). A Mesen export contains `Header.txt` (core `GaiaMesen-MCP`), `Input Log.txt` (BK2 SNES log key, `UDLRsSYBXAlr`), `Comments.txt`, `Subtitles.txt`, `SyncSettings.json` and a `Mesen.json` (sync settings, markers, checkpoints, lag flags, start type); a movie that starts from a savestate embeds `Mesen.StartState.mss`. Foreign BK2 files import best effort (`frameOffset` shifts the input to compensate for a different frame alignment) with warnings for another core, `Reset`/`Power` events (not replayed) and savestate starts. `tas_import_input` reads the older `record_input` files (`mesen-mcp-input/1`). `tas_export_msm`, `tas_import_msm` and `tas_play_msm` bridge Mesen's own `.msm` movie format (play through the core's movie player).

**TAS Player (UI).** *Tools > Movies > Play BizHawk TAS (.bk2)...* opens a small window for watching a BizHawk movie in the Mesen2 window (enabled with a SNES game running). Pick a `.bk2` with *Browse...*: the window shows the game, author, length, rerecords, whether the loaded ROM matches the movie's SHA-1 and the import warnings (another core, savestate start, Reset/Power events). *Frame offset* (with *Apply*) shifts the input to fine tune the sync, and the *Play anyway* check box (shown on a ROM mismatch) lets you start with a ROM that does not match. *Play from power-on* applies the sync settings, power cycles the console and feeds the movie to controller 1 and 2 from frame 0 (the core re-arms itself on every power cycle or reset through `TasSetAutoStart`, so the movie restarts at frame 0 whenever the game is reloaded). The window shows the frame, the lag frames and a progress bar; *Stop* (or reaching the end of the movie, or closing the window) gives the controllers back and restores your SNES controller and RAM power-on settings. It plays; editing, branches and searches stay in the MCP tools. The same movie loads in a session with `tas_import_bk2`.

**Lua.** `emu.getLagCount()`, `emu.getPollCount()`, `emu.isLagFrame()`, `emu.getTasFrame()` (-1 without a session) and `emu.getTasInput(frame[, port])` (-1 without a session). The `tas_kit` module (`includes: ["tas_kit"]`) adds `tas.play{...}` (poll-relative run-length input), `tas.lag()`, `tas.series`, `tas.rng{...}` (history, changes, `matches`, `cycle`), `tas.mask`, `tas.buttons`, `tas.movieInput` and `tas.frame`. Recipes: `tas_title_skip` (how early a title screen accepts input; first input-read frame, lag frames, first frame a watch is reached) and `tas_rng_scan` (RNG variable per frame: changes, advances before it repeats, frames matching a target).

**Limits.** There is no stop-at-poll provider API (frame stepping is already exact), multitaps are unsupported, `Reset`/`Power` events in a movie are not replayed, and the lag flag of the newest row is provisional. A cross-emulator BK2 only syncs if the other emulator matches Mesen's timing; treat a Mesen `.bk2` as best effort outside Mesen. Savestates now include the controller's "input was read" flag (older states still load).

```
load_rom {path, paused: true}
tas_new {start: "power", name: "run", author: "me"}
tas_edit {op: "set", frame: 0, sequence: [{frames: 2, buttons: ["start"]}, {frames: 1}]}
tas_seek {frame: 600}
tas_lag_log {start: 0, count: 600}                     -> "LLL..L" (. read, L lag)
tas_branch_save {name: "before_boss"}
tas_try {candidates: [...], runFrames: 120, watch: [...], score: {watch: "hp", goal: "max"}}
tas_verify {runs: 2, record: true}
tas_export_bk2 {path: "run.bk2"}
```

## Typical workflows

```
open {game: "iog", region: "us"}         -> ok, rom.isOriginal, map, scriptsLoaded
call {label: "Multiply8x8Unsigned", a: 0x0C07, m: 8}   -> registers.a 0x0054, instructions, leftAsItWas
load_rom {path}                          -> fileSha1, header
run_recipe {name: "warp", args: {scene: 10, flags: [63]}}
take_screenshot {label: "edward_castle", crop: {x: 0, y: 0, w: 256, h: 224}}
set_breakpoints {breakpoints: [{callbackType: "write", startAddress: 0x7E0642, endAddress: 0x7E0643, action: "log", name: "sceneNext"}]}
advance_frame {frames: 600, turbo: true}
get_breakpoint_hits {}                   -> counts and rows (frame, value, pc, registers)
snapshot_memory {name: "before"} ... diff_snapshots {a: "before", b: "current"}
record_input {action: "start", path: "run1.json"} ... record_input {action: "stop"}
load_rom {path: rebuilt, slot: "rebuilt"} ; compare_runs {inputFile: "run1.json", watch: [{name: "scene", address: 0x7E0642}]}
```

## Tests and tooling

The script tests below run against a real ROM (except where noted) and take `--host <MesenMcpHost.dll>` (use the Debug build while a client holds the Release DLLs):

| Command | Covers |
|---|---|
| `python tools/mcp_p0_test.py` | Original tool set, ROM identity, bound states, stepping, CDL, script I/O |
| `python tools/mcp_week2_test.py` | Labels, turbo and `run_until`, result files, Lua kit and recipes |
| `python tools/mcp_week3_test.py` | Breakpoints, memory, trace, screenshots, PPU state, input, events, slots, `self_test` |
| `python tools/mcp_week4_test.py` | Server 0.5.0: several lib folders, capabilities without a ROM, JSON memory tools, hit offsets, rewind, watchdog, quick warp |
| `python tools/tas_compare_bizhawk.py --trace CSV [--frame-offset N] [--frames N]` | Compares Mesen's replay of a BK2 with a per-frame BizHawk trace (made by `tools/bizhawk/tas_trace.lua` under EmuHawk, which plays the movie with its bsnes v087 core): boot alignment, lag-flag mismatches, first scene/position divergence. For the lehulk IOG movie `--frame-offset -4` removes the lag-flag mismatches over the first 5,400 frames (no offset: first mismatch at frame 1,073) |
| `python tools/mcp_iog_playthrough_test.py [--bk2 PATH] [--frames N \| --full]` | Plays a real BizHawk TAS of Illusion of Gaia (default `gaia-iog-baserom/rebuilt/lehulk-illusionofgaia.bk2`, 383,225 frames) through the TAS tools: import, boot lag, determinism of two replays, sampled scene/position/HP, screenshots |
| `python tools/mcp_tas_test.py` | Server 0.7.0 TAS tooling: sync settings, greenzone, editing, lag log, branches, `tas_try`, RAM search, `tas_verify`, BK2/msm/legacy files, Lua API and recipes (Illusion of Gaia) |
| `python tools/mcp_iog_e2e_test.py` | End to end: Illusion of Gaia warped into Edward's Castle |
| `python tools/mcp_smoke_test.py dotnet <MesenMcpHost.dll>` | No ROM needed: starts the server, checks `initialize`, the version and the tool list, then `stop` (used by CI) |
| `python tools/verify_release.py <dist> <rid>` | No ROM needed: checks a published folder for every file the server needs (used by CI) |
| `python tools/gen_api_docs.py` | Regenerates the tool reference below from the live `tools/list` |
| `python -m pytest` (in `tools/`) | The pytest suite: ROM-free tests on a generated test ROM, and Illusion of Gaia tests (see below) |
| `python tools/harness_parity.py ...` | Runs scripts of an existing harness against two hosts in private copies of its tree and compares their output (see below) |

### Testing with pytest

`tools/gaiatest` is a small pytest library for writing tests that combine the MCP tools, TAS movies and assertions; `tools/tests` holds the suite.

```text
python -m venv .venv
.venv\Scripts\python -m pip install pytest          (Linux/macOS: .venv/bin/python)
cd tools
..\.venv\Scripts\python -m pytest                  all tests (Illusion of Gaia tests skip without the ROM)
..\.venv\Scripts\python -m pytest -m "not iog"     ROM-free tests only (what CI runs)
..\.venv\Scripts\python -m pytest -m "not slow" -x  quick run, stop at the first failure
```

Options (each also an environment variable):

| Option | Variable | Default |
|---|---|---|
| `--mcp-host` | `GAIAMESEN_MCP_HOST` | `McpHost/bin/Release/net10.0/MesenMcpHost.dll` of this repo; `Mesen.exe` works too (started with `--mcp-server`) |
| `--iog-rom` | `GAIAMESEN_IOG_ROM` | `C:\Work\gaia-iog-baserom\rebuilt\Illusion of Gaia.smc` (the baserom root is `GAIAMESEN_IOG_BASEROM`) |
| `--iog-labels`, `--iog-states`, `--iog-bk2` | `GAIAMESEN_IOG_LABELS`, `..._STATES`, `..._BK2` | `artifacts/labels/iog-original.mlb`, `rebuilt/states`, `rebuilt/lehulk-illusionofgaia.bk2` of the baserom (read only) |
| `--keep-instances` | | keep the hosts' instance folders (screenshots, TAS sessions) after the run |
| | `GAIAMESEN_SMK_ROM`, `GAIAMESEN_FIRMWARE_DIR` | Super Mario Kart ROM and a folder holding `dsp1b.rom`, for the `smk` tests in `test_chips.py` (skipped when either is missing) |

Give option values in the `--option=value` form (`--mcp-host=C:\path\MesenMcpHost.dll`): with a separate value pytest takes an existing path for a test path and looks for its configuration next to it.

Library layout:

| Module | Contents |
|---|---|
| `gaiatest/client.py` | `Mesen`, the stdio client. Same API as the baserom harness's `mcp_client.py` (`call`, `raw`, `try_call`, `tools`, `run_script_checked`, `mem`/`u8`/`u16`/`poke`/`shot`, `close`), so harness code runs unchanged; adds `instance_dir`, `results_dir`, `lib_dirs` and `.exe` hosts |
| `gaiatest/asserts.py` | Assertions whose failure message says what, where and at which frame: `assert_u8`/`assert_u16`/`assert_bytes`, `memory_change(...)` + `assert_changed(by=, to=)`/`assert_unchanged()`, `advance_to_frame`, `assert_reaches(addr, value, within=N)` (run_until), `assert_lua_condition`, `counting_breakpoint` + `assert_breakpoint_hit(count=/at_least=/at_most=)`, `script_result`/`assert_script_result`, `screenshot_hash`/`assert_screenshot_hash` (hash of the decoded pixels, not the PNG bytes), `assert_tas_deterministic` (tas_verify, two or more replays hash the same), `assert_tas_matches_checkpoints`, `assert_tas_input(frame, buttons)` |
| `gaiatest/testrom.py` | A 32 KB SNES test ROM built in code (nothing binary is committed): frame counter at `$0010`, joypad 1 mirror at `$0012`, lag switch at `$0014`, A-press counter at `$0015`. `build("dsp1")` and `build("sa1")` make DSP-1 and SA-1 cartridges of it (the SA-1 increments I-RAM `$3000` in a loop), and `fake_dsp_firmware()` an 8 KB DSP dump that loops over 9 instructions |
| `gaiatest/iog.py` | Illusion of Gaia addresses (sceneNext `$0642`, sceneCurrent `$0644`, banner `$00B4`, player position), state names, `quick_warp`, `wait_banner` |
| `gaiatest/plugin.py` | Options, markers (`iog`, `slow`) and fixtures: `mesen` (a fresh host with its own instance folder), `start_mesen` (factory for several hosts), `test_rom`/`test_game`, `iog_paths`/`iog_game` (ROM loaded and checked, labels loaded), `load_state(m, name)`, `iog_bk2`, `movie` (TAS helper: `new`, `import_bk2`, `step`, `timeline([(frames, buttons), ...])`, `play`, `seek`, `status`, `export_bk2`) |

Every `mesen` fixture is its own host process with its own instance folder under pytest's temporary directory, so tests never share emulator state and the suite can run while agents use MCP on the same machine. Tests that need the ROM are marked `iog` and skip cleanly when it is missing.

A test, for example:

```python
from gaiatest import asserts as A, iog

def test_edwards_castle(iog_game, load_state):
    load_state(iog_game, iog.STATE_S01R)
    A.counting_breakpoint(iog_game, "scene", iog.SCENE_CURRENT, kind="write", mem_type="snesWorkRam", log=True)
    iog_game.poke(iog.SCENE_NEXT, iog.SCENE_EDWARDS_CASTLE)
    A.assert_reaches(iog_game, iog.SCENE_CURRENT, iog.SCENE_EDWARDS_CASTLE, within=300, size=2)
    A.assert_breakpoint_hit(iog_game, "scene", at_least=1)

def test_authored_movie(test_game, movie):
    movie.new(start="power")
    movie.timeline([(10, []), (5, ["a"]), (3, [])])
    A.assert_tas_input(test_game, 10, ["a"])
    A.assert_tas_deterministic(test_game, checkpoint_every=10)
```

The suite (`tools/tests`):

| File | Tests |
|---|---|
| `test_testrom.py` (ROM-free, CI) | test ROM header; BK2 row helpers; tool list; errors without a ROM; one instance folder per host; frame counter; `set_input` reaching WRAM; `assert_reaches` and its failure message; `write_memory`/`assert_bytes`; exec breakpoint count = NMIs; logging write breakpoint (count = logged rows); script result; Lua error reported; screenshot pixel hash reproducible across hosts; a TAS timeline authored with `tas_step` drives the game and replays from frame 0; `tas_verify` with 3 replays; lag frames in `tas_lag_log`; BK2 export imported in a second host (same input hash, checkpoints match) |
| `test_iog.py` (needs the ROM) | Edward's Castle quick warp (`$0642`/`$0644`, logging write breakpoint, same WRAM and picture in two hosts); one `NmiHandler` hit per frame (label, PRG ROM breakpoint); a Lua script reads the same RAM as `read_memory`; walking from S01r (wall east, open west and north); a movie authored on the fly from the title state reaches the school (scene `$08`), replays deterministically, and its BK2 export replays to the same scene in another host; the lehulk BizHawk run (383,225 frames) boots with plausible lag, reaches the intro and two replays to frame 1500 hash the same (`slow`) |

### Harness parity

`tools/harness_parity.py` runs scripts of an existing harness (by default the layout of `gaia-iog-baserom`) against two hosts and compares what they produce. It never runs the harness in place: it copies the tree (ROMs, states, labels, kit, harness; not `raw/`) once per host, points the copy's `mcp_client.py` at that host, runs every command twice per host, and compares exit codes, stdout and every file the run created (JSON value by value after removing timings, paths and versions; PNGs by decoded pixels). A difference that also shows between two runs on one host is reported as scenario noise; the rest is listed as host-only.

```text
python tools/harness_parity.py --src C:\Work\gaia-iog-baserom --commands tools/parity_commands.txt ^
    --host gaia=McpHost\bin\Release\net10.0\MesenMcpHost.dll ^
    --host mcp2=C:\Work\mesen2-mcp\McpHost\bin\Release\net8.0\MesenMcpHost.dll --out %TEMP%\parity
```

`tools/parity_commands.txt` is the sample used for GaiaMesen (13 scripts: state validity, phase 0 matrix, B2 tiles, flag census, B1 screenshots, C3 boot/reset, E4 sampling, FR10 bot leg, W1-a census, TS-D2/TS-C2/TS-U3/TS-T5 drivers). Results go to `report.md` / `report.json` in `--out`; `--from-report` rebuilds the report without running anything.

The `self_test` tool checks the Lua and emulator features scripts rely on (memory callbacks, `emu.setInput`, Lua save states, log harvest, stepping, state files, breakpoints, CDL, sandbox, screen buffer) and restores the emulator state afterwards.

More detail: [MCP_TOOLS_CONTRACT.md](MCP_TOOLS_CONTRACT.md) (behaviour of each extension, by feature id), [MCP_MIGRATION.md](MCP_MIGRATION.md) (legacy `mesen-mcp` compatibility).

## Tool Reference

<!-- MCP-API:BEGIN -->
_126 tools, generated from the server's `tools/list` by `tools/gen_api_docs.py`. Every tool also accepts the optional `slot` argument (see Conventions)._

| Category | Tools |
|---|---|
| [Session, ROM and slots](#session-rom-and-slots) | [`load_rom`](#load_rom), [`open`](#open), [`get_rom_info`](#get_rom_info), [`stop`](#stop), [`reset`](#reset), [`pause`](#pause), [`resume`](#resume), [`get_timing_info`](#get_timing_info), [`revert_rom_changes`](#revert_rom_changes), [`list_slots`](#list_slots), [`switch_slot`](#switch_slot), [`compare_runs`](#compare_runs) |
| [Expansion chips and firmware](#expansion-chips-and-firmware) | [`get_coprocessor_info`](#get_coprocessor_info), [`list_firmware`](#list_firmware), [`install_firmware`](#install_firmware) |
| [Execution and stepping](#execution-and-stepping) | [`advance_frame`](#advance_frame), [`step_instruction`](#step_instruction), [`step_scanline`](#step_scanline), [`step_cpu_cycles`](#step_cpu_cycles), [`rewind`](#rewind), [`run_until`](#run_until), [`call`](#call) |
| [Memory](#memory) | [`read_memory`](#read_memory), [`write_memory`](#write_memory), [`read_word`](#read_word), [`write_word`](#write_word), [`list_memory_types`](#list_memory_types), [`dump_memory`](#dump_memory), [`snapshot_memory`](#snapshot_memory), [`diff_snapshots`](#diff_snapshots), [`list_snapshots`](#list_snapshots), [`delete_snapshot`](#delete_snapshot), [`get_prg_rom_offset`](#get_prg_rom_offset), [`get_chr_rom_offset`](#get_chr_rom_offset), [`get_access_summary`](#get_access_summary), [`reset_access_counters`](#reset_access_counters) |
| [Labels and addresses](#labels-and-addresses) | [`load_labels`](#load_labels), [`list_labels`](#list_labels), [`resolve_address`](#resolve_address), [`resolve_addresses`](#resolve_addresses), [`get_label_address`](#get_label_address) |
| [Debugger](#debugger) | [`get_emulator_state`](#get_emulator_state), [`set_cpu_state`](#set_cpu_state), [`set_breakpoints`](#set_breakpoints), [`clear_breakpoints`](#clear_breakpoints), [`get_breakpoint_hits`](#get_breakpoint_hits), [`get_callstack`](#get_callstack), [`get_disassembly`](#get_disassembly), [`get_execution_trace`](#get_execution_trace), [`start_trace`](#start_trace), [`stop_trace`](#stop_trace), [`trace_between`](#trace_between), [`get_profiler_data`](#get_profiler_data) |
| [Disassembly, assembly and the GaiaLabs map](#disassembly-assembly-and-the-gaialabs-map) | [`disassemble`](#disassemble), [`trace_code`](#trace_code), [`assemble`](#assemble), [`load_gaia_db`](#load_gaia_db), [`get_gaia_asm`](#get_gaia_asm), [`get_run_facts`](#get_run_facts), [`get_addressing_stats`](#get_addressing_stats) |
| [Playthrough mapping](#playthrough-mapping) | [`mapping_session`](#mapping_session), [`load_mapping_bundle`](#load_mapping_bundle), [`get_segment_facts`](#get_segment_facts), [`merge_mapping_bundles`](#merge_mapping_bundles), [`get_naming_candidates`](#get_naming_candidates) |
| [Code/data log (CDL)](#codedata-log-cdl) | [`get_cdl_data`](#get_cdl_data), [`get_cdl_statistics`](#get_cdl_statistics), [`reset_cdl`](#reset_cdl), [`save_cdl`](#save_cdl), [`load_cdl`](#load_cdl) |
| [Video and PPU](#video-and-ppu) | [`take_screenshot`](#take_screenshot), [`get_ppu_state`](#get_ppu_state), [`get_dma_state`](#get_dma_state), [`get_oam`](#get_oam), [`get_tilemap_info`](#get_tilemap_info), [`get_tilemap_size`](#get_tilemap_size), [`get_palette_info`](#get_palette_info) |
| [Input](#input) | [`get_input`](#get_input), [`set_input`](#set_input), [`clear_input`](#clear_input), [`play_input`](#play_input), [`record_input`](#record_input), [`play_input_file`](#play_input_file) |
| [TAS session and movie](#tas-session-and-movie) | [`tas_new`](#tas_new), [`tas_status`](#tas_status), [`tas_set_mode`](#tas_set_mode), [`tas_get_input`](#tas_get_input), [`tas_edit`](#tas_edit), [`tas_seek`](#tas_seek), [`tas_play`](#tas_play), [`tas_step`](#tas_step), [`tas_lag_log`](#tas_lag_log), [`tas_greenzone`](#tas_greenzone), [`tas_verify`](#tas_verify) |
| [TAS branches, search and watches](#tas-branches-search-and-watches) | [`tas_branch_save`](#tas_branch_save), [`tas_branch_load`](#tas_branch_load), [`tas_branch_list`](#tas_branch_list), [`tas_branch_diff`](#tas_branch_diff), [`tas_try`](#tas_try), [`tas_scan_delay`](#tas_scan_delay), [`ram_search_start`](#ram_search_start), [`ram_search_filter`](#ram_search_filter), [`ram_search_list`](#ram_search_list), [`watch_set`](#watch_set), [`watch_sample`](#watch_sample) |
| [TAS movie files](#tas-movie-files) | [`tas_import_bk2`](#tas_import_bk2), [`tas_export_bk2`](#tas_export_bk2), [`tas_import_input`](#tas_import_input), [`tas_import_msm`](#tas_import_msm), [`tas_export_msm`](#tas_export_msm), [`tas_play_msm`](#tas_play_msm) |
| [Save states](#save-states) | [`save_state_file`](#save_state_file), [`load_state_file`](#load_state_file), [`list_states`](#list_states) |
| [Lua scripting and recipes](#lua-scripting-and-recipes) | [`load_script`](#load_script), [`run_script`](#run_script), [`get_script_log`](#get_script_log), [`get_script_result`](#get_script_result), [`list_scripts`](#list_scripts), [`unload_script`](#unload_script), [`list_recipes`](#list_recipes), [`run_recipe`](#run_recipe) |
| [Server and events](#server-and-events) | [`get_capabilities`](#get_capabilities), [`get_server_status`](#get_server_status), [`self_test`](#self_test), [`subscribe_events`](#subscribe_events) |

### Session, ROM and slots

#### `load_rom`

Load a ROM file and optionally restore a save state path or slot. Returns the ROM identity (size, SHA-1, CRC32, header). A state that has a sidecar from another ROM is rejected (code rom_mismatch) unless requireRomMatch is false.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Absolute ROM path |
| `saveStatePath` | string |  | Optional save-state file path |
| `saveStateSlot` | integer |  | Optional save-state slot 1-10 |
| `requireRomMatch` | boolean |  | Reject a save state whose sidecar names a different ROM (default true). A state without a sidecar is always loaded here. |
| `paused` | boolean |  | Do not leave the emulator running. Without a save state the console is power-cycled and stopped before its first boot instruction (frame 0, nothing has run), so the next run_script sees the whole boot code; with a save state it stays paused at that state. Default false: emulation resumes at once. |

#### `open`

Set up or check a mapping session in one call: the region's original ROM, the map, no scripts. game and region default to the map whose sha1 matches the loaded ROM (or romPath). Without romPath the ROM is the one already loaded when it is the region's original, else the original from <GAME>_<REGION>_ROM (the environment, else .env.local of the gaia-games folder, as gaia-games keeps it). A ROM whose sha1 is not the region's original in games/<game>/game.json is refused (code not_original, nothing is loaded) unless rebuilt is true. Then the map is loaded as load_gaia_db does. Returns ok, game, region, rom {path, sha1, originalSha1, isOriginal, action: kept|loaded, source}, map (the load_gaia_db reply), scriptsLoaded (a mapping session must run none), mappingSession, serverVersion, frame and warnings. Works before any ROM is loaded.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `game` | string |  | Game id (folder under games/), default: matched by the ROM's sha1 |
| `region` | string |  | Region (us, jp, ...), default: matched by the ROM's sha1 |
| `romPath` | string |  | Load this ROM file instead of the original named in .env.local |
| `rebuilt` | boolean |  | Accept a ROM that is not the region's original (a rebuilt or patched ROM; default false: refused) |
| `reload` | boolean |  | Load the ROM again even when it is already loaded (a fresh power-on; default false) |
| `paused` | boolean |  | After loading, stop before the first boot instruction, as load_rom paused (default false: the game runs) |
| `notes` | boolean |  | Also put the part notes into the label comments, as load_gaia_db notes |
| `root` | string |  | gaia-games folder (default: GAIA_GAMES_DIR, else the working directory or a parent of it) |

#### `get_rom_info`

Get info about the loaded ROM: path, file size, SHA-1, CRC32, SNES header (map mode, speed, title, checksum), PRG size, console timing, cpuTypes and coprocessor (the expansion chip with its own CPU, as get_coprocessor_info returns it; null when there is none).

_No parameters._

#### `stop`

Stop emulation and exit MCP server.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `exitCode` | integer |  | Exit code |

#### `reset`

Reset the console and stop before the first boot instruction. mode soft (default) is the console's reset button (WRAM is kept); mode power is a power cycle (ROM reloaded, RAM re-initialized, frame counter back to 0, like a cold boot). Returns the CPU state at the reset vector. A power cycle builds a new debugger, so loaded scripts (and Lua-backed log/count breakpoints) are dropped (scriptsDropped); native breakpoints and labels are re-applied. Load a script afterwards (or use run_script with fromReset) to watch the boot code.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `mode` | string |  | soft (default) or power |

#### `pause`

Pause emulation.

_No parameters._

#### `resume`

Resume emulation.

_No parameters._

#### `get_timing_info`

Get frame, scanline and cycle timing info.

_No parameters._

#### `revert_rom_changes`

Undo memory edits when undo history is available.

_No parameters._

#### `list_slots`

List the ROM slots of this session (see load_rom slot, switch_slot).

_No parameters._

#### `switch_slot`

Make a slot active: the active slot's state and labels are saved, the slot's ROM is loaded and its saved state restored (paused). Every tool also accepts a slot argument that does this first. Lua scripts and Lua-based breakpoints do not survive a switch.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | string | yes | Slot name |

#### `compare_runs`

Play the same recorded input on two slots and report the first divergence of the watched values. watch: [{type?: memory type (default workRam), address, size?: 1|2|4, name?}]. startStates optionally maps slot name to a state file to load first. Values are sampled after every frame.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `inputFile` | string | yes | Recording from record_input |
| `watch` | array | yes | Values to compare |
| `slots` | array<string> |  | Two slot names (default: the first two slots) |
| `startStates` | object |  | Slot name to state file |
| `frames` | integer |  | Limit the compared frames (default: whole recording) |
| `maxDivergences` | integer |  | Maximum divergences listed (default 20) |

### Expansion chips and firmware

#### `get_coprocessor_info`

Describe the loaded game's expansion chip: chip name, its CPU type (use it as cpuType in get_emulator_state, set_cpu_state, step_instruction, get_disassembly, set_breakpoints), its memory types, and for NEC DSP chips which firmware dump is in use. coprocessor is null when the game has no chip with its own CPU.

_No parameters._

#### `list_firmware`

List the firmware dumps that SNES expansion chips need (DSP-1/1B/2/3/4, ST010, ST011, ST018) and other BIOS files: file name, size, the games that use it, and whether this host has it installed (with its SHA-256 and whether that matches a known good dump). firmwareDir is this host's own folder, the one load_rom reads and install_firmware writes; files in your Mesen Firmware folder are copied into it before each load.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `all` | boolean |  | Include non-SNES firmware (BIOS files of other consoles). Default false. |

#### `install_firmware`

Copy a firmware dump into this host's own Firmware folder (the MCP instance folder, never your Mesen folder), under the file name the core looks for. type is a firmware type from list_firmware (for example DSP1B for Super Mario Kart). The file size must match; a SHA-256 that differs from the known good dump is installed with a warning. Takes effect on the next load_rom. Fails with code already_installed when a different file is there, unless overwrite is true.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `type` | string | yes | Firmware type, e.g. DSP1B, DSP1, DSP2, DSP3, DSP4, ST010, ST011, ST018 |
| `sourcePath` | string | yes | Path of the dump to copy (absolute, or relative to the host's working folder) |
| `overwrite` | boolean |  | Replace a different file that is already installed (default false) |

### Execution and stepping

#### `advance_frame`

Advance by one or more frames (default 1, max 200000). Blocks until done, a breakpoint hits, or timeoutMs elapses. Returns stopReason (done|breakpoint|break|script_done|timeout), framesAdvanced, frame, elapsedMs, framesPerSecond and the CPU registers. turbo removes the frame limiter (default: on when the server runs without video and audio).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `frames` | integer |  | Number of frames to advance (1-200000, default 1) |
| `timeoutMs` | integer |  | Give up after this many milliseconds (default: 30000 + frames*20 with turbo, max(10000, frames*500) without) |
| `turbo` | boolean |  | Run without the frame limiter |

#### `step_instruction`

Step CPU instructions synchronously. Returns stopReason, instructionsExecuted, frame and the CPU registers. For count <= 32 each executed instruction's address is listed in pcs. cpuType steps another CPU of the game, for example an expansion chip (NecDsp, Sa1, Gsu, Cx4, St018, or the alias chip) or the Spc; the rest of the console runs along with it.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `count` | integer |  | Instruction count (default 1) |
| `over` | boolean |  | Step over calls (default false) |
| `cpuType` | string |  | Optional CPU to step (default: the main CPU) |
| `timeoutMs` | integer |  | Give up after this many milliseconds (default 10000) |

#### `step_scanline`

Step PPU scanlines synchronously. Returns stopReason, frame, the CPU registers, scanlinesRequested, scanlinesAdvanced and the current scanline (framesAdvanced stays 0 for steps shorter than a frame).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `count` | integer |  | Scanline count (default 1) |
| `timeoutMs` | integer |  | Give up after this many milliseconds (default 10000) |

#### `step_cpu_cycles`

Step CPU cycles synchronously. Returns stopReason, frame and the CPU registers.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `count` | integer |  | CPU cycle count (default 1) |
| `timeoutMs` | integer |  | Give up after this many milliseconds (default 10000) |

#### `rewind`

Rewind emulation by an exact amount of time using the emulator's rewind history (needs the rewind buffer enabled in the preferences and at least ~2 s of history). The rewind history has a granularity of 30 frames, so the server jumps back in whole steps and then plays forward the surplus: the result lands exactly seconds*fps frames earlier. Returns {framesRewound, frameBefore, frameAfter, requestedFrames, jumps, forwardFrames}. Refuses with rewind_unavailable (rewindAvailableFrames) when there is no history, and with rewind_insufficient_history (state restored) when more was requested than the history holds, unless allowPartial is true. The emulator is left in normal (not rewinding) mode with callbacks intact.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `seconds` | integer |  | Seconds to rewind (use frames for sub-second precision) |
| `frames` | integer |  | Frames to rewind (alternative to seconds) |
| `allowPartial` | boolean |  | Rewind as far as the history reaches when it is shorter than requested (default false) |

#### `run_until`

Run until a condition holds, a breakpoint hits, maxFrames pass or timeoutMs elapses. condition is one of: {type:"memoryEquals", memType?, address, size?(1-4, little endian), value, mask?} checked at the end of every frame (memType default workRam); {type:"pcEquals", pc} (number or "BB:AAAA") using a temporary exec breakpoint; {type:"lua", expr, includes?} (includes may also be given as a top-level argument) a Lua expression evaluated at the end of every frame (kit helpers available when included); {type:"breakpoint"} runs until a configured breakpoint hits. Returns stopReason (condition|breakpoint|done=maxFrames reached|timeout|error), met, framesAdvanced, frame, framesPerSecond and the CPU registers.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `condition` | object | yes | Stop condition, see description |
| `maxFrames` | integer |  | Give up after this many frames (default 600) |
| `timeoutMs` | integer |  | Give up after this many milliseconds |
| `turbo` | boolean |  | Run without the frame limiter |
| `includes` | array<string> |  | Kit modules for a lua condition (same as condition.includes) |

#### `call`

65816: run one routine to its return with chosen registers and memory, then put the whole emulator state back (a save state taken before). Give the routine as label (names of load_gaia_db or open), address or prgOffset. A JSL frame is pushed below the current stack with the current PC as return address and the stack level is watched, so routines that end in RTS and in RTL both return. Registers not given are left as they were: the reply names each of them with its value (leftAsItWas). mem is written before the run: {"0x7E0400": 5, "$0410": [1, 2], "player_x": {"value": 300, "size": 2}} (keys: CPU address or label; a number is one byte). read lists what to read after the return: addresses, labels or {address|label, length}. Returns returned, returnKind (rts|rtl), the registers at return, the bytes read (before and after), instructions (exact count), cycles, framesCrossed (NMI/IRQ handlers run as on the console), and stateRestored. If the routine does not return within maxInstructions, returned is false and the registers are those where it stopped.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `label` | string |  | Routine label |
| `address` | any |  | Routine CPU address: number or "BB:AAAA" string |
| `prgOffset` | any |  | Routine ROM file offset (number, or "0x...") |
| `a` | any |  | A (16 bits, B included; number or "0x...") |
| `x` | any |  | X (number or "0x..."; 8 bits when xflag is 8) |
| `y` | any |  | Y (number or "0x..."; 8 bits when xflag is 8) |
| `m` | any |  | Accumulator width: 8 or 16 (or true = 8-bit, false = 16-bit) |
| `xflag` | any |  | Index width: 8 or 16 (or true = 8-bit, false = 16-bit) |
| `carry` | boolean |  | Carry flag |
| `dbr` | any |  | Data bank register (number or "0x...") |
| `d` | any |  | Direct page register (number or "0x...") |
| `mem` | object |  | Memory to write before the run: {address or label: byte \| [bytes] \| {value, size}} |
| `read` | array |  | What to read after the return: address, label or {address\|label, length} |
| `maxInstructions` | integer |  | Give up after this many instructions (default 1000000) |
| `timeoutMs` | integer |  | Give up after this many milliseconds (default 10000) |

### Memory

#### `read_memory`

Read bytes from memory (at most 65536 per call). format: hex (default hex dump), bytes ({memoryType, address, length, truncated, bytes:[...]}), words_le ({..., words:[...]} 16-bit little-endian) or base64 ({..., data}).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | integer | yes | Start address |
| `length` | integer | yes | Byte length |
| `type` | string |  | Memory type name (see list_memory_types), for example snesCgRam, spcRam, snesVideoRam |
| `format` | string |  | hex \| bytes \| words_le \| base64 |

#### `write_memory`

Write bytes to memory. Returns {memoryType, address, written, bytes, verified, value, hex} (value/hex only for up to 4 bytes, little-endian).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | integer | yes | Start address |
| `data` | array<integer> | yes | Byte array |
| `type` | string |  | Memory type |

#### `read_word`

Read a 16-bit little-endian word. Returns {memoryType, address, value, hex}.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | integer | yes | Address |
| `type` | string |  | Memory type |

#### `write_word`

Write a 16-bit little-endian word. Returns {memoryType, address, value, hex, readBack, verified}.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | integer | yes | Address |
| `value` | integer | yes | Value 0-65535 |
| `type` | string |  | Memory type |

#### `list_memory_types`

List every memory type of the loaded console with its size in bytes and the CPU it belongs to. The names can be used as the type of read_memory, write_memory, dump_memory, snapshot_memory and others. Expansion chip memories appear when the game has one, for example dspProgramRom/dspDataRom/dspDataRam (DSP-1..4), sa1InternalRam, gsuWorkRam, cx4DataRam. Note: the alias dsp means the SPC sound DSP registers (spcDspRegisters).

_No parameters._

#### `dump_memory`

Write any amount of memory to a file in the results folder (or an absolute path) and return its size and SHA-1.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `type` | string | yes | Memory type name |
| `start` | integer |  | Start address (default 0) |
| `length` | integer |  | Byte length (default: to the end of the memory type) |
| `path` | string | yes | Output file name (relative to the results folder) or absolute path |

#### `snapshot_memory`

Keep a copy of a memory range under a name (at most 16 snapshots, 256 MB total).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | string | yes | Snapshot name |
| `type` | string |  | Memory type (default workRam) |
| `start` | integer |  | Start address (default 0) |
| `length` | integer |  | Length (default: whole memory type) |

#### `diff_snapshots`

Compare two snapshots (b may be "current" to compare against live memory). Returns changed runs [start, end, oldHex, newHex] with absolute addresses.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `a` | string | yes | First snapshot name |
| `b` | string |  | Second snapshot name, or "current" |
| `ranges` | array |  | Only compare these [start,end] address windows (end inclusive) |
| `mergeGap` | integer |  | Merge changed runs closer than this many bytes (default 0) |
| `maxRows` | integer |  | Maximum rows (default 500) |

#### `list_snapshots`

List the stored memory snapshots.

_No parameters._

#### `delete_snapshot`

Delete a memory snapshot (or all with name "*").

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | string | yes | Snapshot name |

#### `get_prg_rom_offset`

Convert CPU address to PRG ROM offset if mapped.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | integer | yes | CPU address |

#### `get_chr_rom_offset`

Convert PPU address to CHR ROM offset if mapped.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | integer | yes | PPU address |

#### `get_access_summary`

Access counters and CDL flags summarised per named range. ranges: [{name, start, end}] (absolute offsets in type, end inclusive), [{name, cpuStart, cpuEnd}] (CPU addresses, converted) or [{name, label, length?}]; or give rangesPath (JSON file with such a list). Returns per range exec/read/write counts, first/last access stamps, the CDL flag union and a verdict (accessed | never_accessed). exec is the SUM of the per-byte execution counters, but the emulator marks only the opcode byte of each executed instruction: for a range starting at an entry point it equals the number of times the entry ran only when no other instruction of the range executed. Use execFirstByte (counter of the first byte), execBytes (bytes with exec > 0) and hottest ({offset, exec} of the most executed byte) to interpret it; for an exact count inside a routine use a count breakpoint.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `type` | string |  | Memory type of the ranges (default prgRom) |
| `ranges` | array |  | Range list |
| `rangesPath` | string |  | Path of a JSON file holding the range list (array or {ranges:[..]}) |
| `cdl` | boolean |  | Include the CDL flag union (default true for ROM types) |
| `nonzeroOnly` | boolean |  | Only return ranges with at least one access |

#### `reset_access_counters`

Reset the native memory access counters (exec/read/write).

_No parameters._

### Labels and addresses

#### `load_labels`

Import labels from an .mlb (Mesen label file), .sym (BB:AAAA name per line) or .json file ([{name, cpu|prgOffset|offset|wram, length?, comment?}] or {labels:[...]}). A .json file with "format": 1 and "names" is the labels file of gaia-analysis (npm run labels in gaia-games: names and part names by ROM offset, RAM and register names, comments and, with --notes, part notes); it needs no gaia-games folder, and the reply has a warning when its sha1 is not that of the loaded ROM. Imported labels appear in disassembly, call stacks, resolve_address and get_label_address. Names that are not valid label identifiers are sanitized.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Label file path |
| `format` | string |  | mlb \| sym \| json (default: from the file extension) |
| `replace` | boolean |  | Remove all existing labels first (default false) |

#### `list_labels`

List loaded labels (optionally filtered by a case-insensitive substring of the name).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `filter` | string |  | Name substring |
| `max` | integer |  | Maximum rows (default 200, max 5000) |

#### `resolve_address`

Convert between CPU addresses, PRG ROM offsets, WRAM offsets and labels. Give one of cpu (number or "BB:AAAA"), prgOffset (alias offset), wram, or label. Returns {cpu, prgOffset, wram, label, labelOffset, exact, bankAlias}: label is the label covering the address, or else the nearest preceding label (labelOffset = distance in bytes).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `cpu` | any |  | CPU address: number or "BB:AAAA" string |
| `prgOffset` | integer |  | PRG ROM file offset (without copier header) |
| `offset` | integer |  | Alias of prgOffset |
| `wram` | integer |  | Work RAM offset |
| `label` | string |  | Label name |

#### `resolve_addresses`

Bulk resolve_address. addresses is a list of CPU addresses (numbers or "BB:AAAA" strings) or objects {cpu|prgOffset|wram|label}.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `addresses` | array | yes | Addresses to resolve |

#### `get_label_address`

Resolve a debugger label. Returns {label, address, hex, memoryType, cpuAddress, length}: address is the label's own (usually absolute ROM/RAM) address in memoryType, cpuAddress the CPU-visible address when mapped.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `label` | string | yes | Label name |

### Debugger

#### `get_emulator_state`

Get CPU/PPU/timing state snapshot. Without cpuType: the main CPU, plus coprocessors {cpuType: registers} for the SPC and any expansion chip (NecDsp for DSP-1..4/ST010/ST011, Sa1, Gsu, Cx4, St018). With cpuType: that CPU's registers (alias chip = the game's expansion chip).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `cpuType` | string |  | Optional CPU type (default: the main CPU) |

#### `set_cpu_state`

Patch CPU and/or PPU registers: state = {cpu: {...}, ppu: {...}} with field names as get_emulator_state returns them. cpuType selects the CPU to patch (for example NecDsp or Sa1; ppu only applies to the main CPU).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `state` | object | yes | Partial cpu/ppu state object |
| `cpuType` | string |  | Optional CPU type (default: the main CPU) |

#### `set_breakpoints`

Replace the active breakpoints. Each item: {callbackType: read|write|exec (or kinds:[..]), startAddress, endAddress?, memType?, cpuType?, condition?, action?, maxLogged?, name?}. The breakpoint watches cpuType when given (for example NecDsp, Sa1, Gsu, Cx4, St018, Spc, or the alias chip), else the CPU memType belongs to (dspProgramRom / necDspMemory = the DSP chip, spcRam = the SPC), else the main CPU; to catch the SA-1 or Super FX running code from the cartridge ROM use cpuType with memType snesPrgRom or cpuDebug. Hits of other CPUs carry cpuType and, for log rows, pc plus regs (every numeric register of that CPU). action=break (default) halts emulation; the condition is a native Mesen debugger expression (for example "value == 0x55" or "(value & 0x0200) != 0"). action=count and action=log never halt: hits are counted (and for log recorded with the registers, up to maxLogged, default 1000) by a hidden Lua callback; for these the condition is translated to Lua and supports value, oldvalue, address, pc (24-bit on SNES), a, x, y, sp, d, k, dbr, ps, frame, [addr] byte and {addr} word reads, && || ! != == < > <= >= & | ^ << >> + - * / %. Use get_breakpoint_hits to read counts and logged hits.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `breakpoints` | array | yes | Breakpoint list |

#### `clear_breakpoints`

Clear all breakpoints.

_No parameters._

#### `get_breakpoint_hits`

Counts and logged hits of count/log breakpoints (set_breakpoints). Returns counts per breakpoint id and hit rows {seq, id, frame, kind, address, value, pc, a, x, y, sp, k} plus memory-type offsets: memType (the breakpoint's type), absType/absOffset, wramOffset / prgOffset / sramOffset of the address and pcPrgOffset / pcWramOffset of the pc. A breakpoint on the CPU type (snesMemory) reports the address the code used (a bank alias such as $7E0000 or $807FFF can differ from the canonical one); use memType snesPrgRom / snesWorkRam to get offsets directly.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `id` | integer |  | Only this breakpoint id |
| `sinceSeq` | integer |  | Only rows with seq greater than this |
| `max` | integer |  | Maximum rows (default 500) |
| `reset` | boolean |  | Reset the counters and the hit rows after reading |

#### `get_callstack`

Get the current call stack, with label names when labels are loaded.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `cpuType` | string |  | Optional CPU type |

#### `get_disassembly`

Get disassembly rows from an address.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | integer |  | Start address (defaults to current PC) |
| `rowCount` | integer |  | Number of rows |
| `cpuType` | string |  | Optional CPU type |

#### `get_execution_trace`

Get execution trace rows, with the label of each program counter when labels are loaded.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `startOffset` | integer |  | Trace start offset |
| `maxRowCount` | integer |  | Max rows |

#### `start_trace`

Start writing an execution trace to a file (results folder or absolute path). Optional pcRanges [[start,end]..] (CPU addresses) and condition (native expression) limit what is logged; maxLines caps the file when the trace is stopped. The default format has the frame count, the 24-bit PC, the disassembly and the registers.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Output file |
| `pcRanges` | array |  | [[start,end],..] CPU address windows (numbers or "BB:AAAA") |
| `condition` | string |  | Native condition expression |
| `format` | string |  | Native trace format string (default: frame, PC, disassembly, registers) |
| `maxLines` | integer |  | Truncate the file to this many lines when the trace stops |
| `useLabels` | boolean |  | Use labels in the disassembly |

#### `stop_trace`

Stop the trace file started by start_trace and return its size, line count and SHA-1.

_No parameters._

#### `trace_between`

Triggered trace: run until startPc executes, trace until stopPc executes (or maxFrames), then stop. Uses temporary exec breakpoints; the trace file contains the instructions from startPc up to, not including, the instruction at stopPc.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `startPc` | any | yes | CPU address (number or "BB:AAAA") that starts the trace |
| `stopPc` | any | yes | CPU address (number or "BB:AAAA") that ends the trace |
| `path` | string | yes | Output file |
| `maxFrames` | integer |  | Frame budget for each of the two phases (default 600) |
| `condition` | string |  | Native condition expression |
| `maxLines` | integer |  | Truncate the file to this many lines |
| `turbo` | boolean |  | Run without the frame limiter |

#### `get_profiler_data`

Get profiler function data.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `cpuType` | string |  | Optional CPU type |

### Disassembly, assembly and the GaiaLabs map

#### `disassemble`

Decode a range as code, whether or not it has run (get_disassembly only decodes what ran). Any CPU type (65816, SPC700, NecDsp, Gsu, Cx4, ...). Start with one of address (CPU address), prgOffset (ROM file offset, decimal as in gaia blocks.json; or "0x...") or label. Stop at end/length (bytes) or count (instructions, default 64, max 4000), or at the first return or unconditional jump with stopAtEnd. 65816 / SA-1: m and x give the starting sizes (true or 1 = 8-bit, false or 0 = 16-bit; default: the CPU's current P); REP and SEP change them as the listing goes on. With useRunState (default true) an instruction that has run is decoded with the M/X it ran with, and the row says so. format: json (rows), text (a plain listing) or gaialabs (asm in the GaiaLabs style: {offset} tags, $& / $@ references, code_XXXXXX names, defines for RAM names). For the documented asm of code a gaia map already covers, use get_gaia_asm.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | any |  | Start CPU address: number or "BB:AAAA" string |
| `prgOffset` | any |  | ROM file offset (number, or "0x..." hex string) |
| `label` | string |  | Start at this label |
| `end` | any |  | End (exclusive), in the same kind as the start (CPU address or prgOffset) |
| `length` | integer |  | Bytes to decode |
| `count` | integer |  | Instructions to decode (default 64, max 4000) |
| `stopAtEnd` | boolean |  | Stop after the first return (RTS/RTL/RTI) or unconditional jump/branch |
| `m` | boolean |  | 65816: accumulator 8-bit (true) or 16-bit (false) |
| `x` | boolean |  | 65816: index registers 8-bit (true) or 16-bit (false) |
| `cpuFlags` | integer |  | Raw CPU flags byte for other CPUs (GBA/ST018: 0x20 = Thumb) |
| `useRunState` | boolean |  | Decode instructions that have run with the state they ran with (default true) |
| `format` | string |  | json (default) \| text \| gaialabs |
| `cpuType` | string |  | Optional CPU type (default: the main CPU; chip = the game's expansion chip) |

#### `trace_code`

65816 / SA-1: follow the code from one or more entry points without running it: branches (both ways), BRA/BRL/JMP/JML, and with followCalls the JSR/JSL targets. M and X are carried along REP, SEP, PHP and PLP; a place reached with two different states is reported under conflicts. JSR/JSL are assumed to return with the state they got. Reports the instructions (sorted), labels for the branch targets (the loaded label, else code_<ROM offset hex>), calls, indirect jumps it cannot follow (JMP (abs,X) tables), and the ROM ranges reached as {start, end} decimal file offsets (end exclusive), the form of a gaia blocks.json part. Never writes the code/data log. Games that use COP as a script call (the Quintet games) put operands after COP; stopAtCop ends a path there.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | any |  | Start CPU address: number or "BB:AAAA" string |
| `prgOffset` | any |  | Entry ROM file offset (number, or "0x...") |
| `label` | string |  | Entry label |
| `entries` | array |  | More entries: CPU addresses, "BB:AAAA" strings or {address\|prgOffset\|label, m?, x?} |
| `m` | boolean |  | Accumulator 8-bit at the entry (default: the state it ran with, else the CPU's current P) |
| `x` | boolean |  | Index registers 8-bit at the entry |
| `followCalls` | boolean |  | Also trace the routines that JSR/JSL reach (default false: listed under calls) |
| `stopAtCop` | boolean |  | End a path at COP (default false) |
| `useRunState` | boolean |  | Where an instruction has run, use the M/X it ran with (default true) |
| `maxInstructions` | integer |  | Limit (default 5000, max 50000) |
| `format` | string |  | json (default) \| text \| gaialabs |
| `cpuType` | string |  | Snes (default) or Sa1 |

#### `assemble`

Assemble code with Mesen's assembler (65816, SA-1, SPC is not supported; also NES, PCE, Game Boy, SMS). One instruction per line, Mesen syntax: immediate width from the operand (#$12 = 8-bit, #$1234 = 16-bit), labels from the label manager, local labels as name:. Start with address, prgOffset or label. Returns the bytes per line and the errors. With write true the bytes are written into the CPU's memory (ROM edits stay in memory: revert_rom_changes or a reload undoes them); replaceBytes N pads the code with NOPs to N bytes and refuses code longer than N. The original bytes are returned so the change can be undone with write_memory.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `code` | string | yes | Assembly source, one instruction per line |
| `address` | any |  | Start CPU address: number or "BB:AAAA" string |
| `prgOffset` | any |  | ROM file offset (number, or "0x...") |
| `label` | string |  | Start at this label |
| `write` | boolean |  | Write the bytes into memory (default false: only assemble) |
| `replaceBytes` | integer |  | Bytes being replaced: pad with NOPs up to this size; longer code is refused |
| `cpuType` | string |  | Optional CPU type (default: the main CPU) |

#### `load_gaia_db`

Import a GaiaLabs game map (the gaia-games checkout) as labels: names (regions/<region>/names/*.json, ROM offset -> name), RAM and register names (mnemonics.json) and inline comments (notes/<region>/comments/*.json); with notes also the part notes. game and region default to the map whose sha1 matches the loaded ROM. root is the gaia-games folder (default: GAIA_GAMES_DIR, else the working directory or a parent of it). Labels then appear in disassemble, trace_code, call stacks, breakpoints and resolve_address, and get_gaia_asm / get_run_facts use this game. Read-only: the map is never written. The reply says whether the loaded ROM is the region's original (romIsOriginal, by the sha1 of game.json) and has a warning when it is not (a rebuilt or patched ROM): to map, use open, which loads the original.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `root` | string |  | gaia-games folder |
| `game` | string |  | Game id (folder under games/), default: matched by the ROM's sha1 |
| `region` | string |  | Region (us, jp, ...), default: matched by the ROM's sha1 |
| `notes` | boolean |  | Also put the part notes into the label comments (default false: they are long) |
| `replace` | boolean |  | Remove all existing labels first (default true) |

#### `get_gaia_asm`

The documented asm of the gaia extract (local/<game>/extracted/<region>) at an address: the routine (or part) around it, with its notes, names and comments, exactly as gaia-kit wrote it, plus the file's defines. Give address, prgOffset or label (default: the current PC). When the place is not in the extract (still Binary, or not extracted yet) it says so; then use disassemble or trace_code (format gaialabs). It also says when the extract is older than the map (run npm run extract <game> <region> in gaia-games). Uses the game from load_gaia_db unless root/game/region are given.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `address` | any |  | CPU address: number or "BB:AAAA" string |
| `prgOffset` | any |  | ROM file offset (number, or "0x...") |
| `label` | string |  | Label |
| `lines` | integer |  | Return this many lines around the place instead of the whole routine |
| `maxLines` | integer |  | Cap for a routine (default 400) |
| `root` | string |  | gaia-games folder |
| `game` | string |  | Game id |
| `region` | string |  | Region |
| `extractDir` | string |  | Extract folder, when it is not <root>/local/<game>/extracted/<region> (GAIA_LOCAL) |

#### `get_run_facts`

65816: what the run, or a loaded code/data log (load_cdl), shows about a ROM range, next to the gaia map: each executed instruction's M/X (from the log) checked against overrides.json (agrees, differs, not run); places where the logged M/X differs from what the instruction before would leave (after a call, or after a fall-through: an override candidate); and the entry points and jump targets the log saw, with their names and M/X. A log merges every run: an instruction that ran 8-bit and 16-bit shows as 8-bit. Candidates only: nothing is written to the map. Range: start/end as decimal ROM offsets (end exclusive), as in blocks.json, or a bank ("bank": "0A").

| Parameter | Type | Required | Description |
|---|---|---|---|
| `start` | any |  | Start ROM offset (number or "0x...") |
| `end` | any |  | End ROM offset, exclusive |
| `bank` | string |  | A 64 KB ROM bank in hex (00-3F), instead of start/end |
| `max` | integer |  | Rows per list (default 200, max 2000) |
| `root` | string |  | gaia-games folder |
| `game` | string |  | Game id |
| `region` | string |  | Region |

#### `get_addressing_stats`

65816: how the code that ran addresses memory, for building structs and tables. Walks the instructions the code/data log saw run (this session, plus any load_cdl), with the M/X they ran with, and groups every memory operand by mode: variables (direct, absolute, long: the places that read, write or read-modify-write it, width in bytes, routines, RAM name); indexed (,X / ,Y: per operand; recordFields gathers the operands below $100 per index register, the usual sign of a record whose address is in X or Y); pointers ((dp), (dp),Y, [dp], [dp],Y, (dp,X)) with the fields read through them, by the Y offset an LDY #imm / INY / DEY before it gives (y null = not known). Direct page operands assume D = 0 for names; absolute ones below $8000 the WRAM mirror, above it the program bank (ROM tables get a prgOffset). Range: start/end ROM offsets (end exclusive), a bank, or the whole ROM (default).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `start` | any |  | Start ROM offset (number or "0x...") |
| `end` | any |  | End ROM offset, exclusive |
| `bank` | string |  | A 64 KB ROM bank in hex (00-3F), instead of start/end |
| `modes` | array<string> |  | Only these lists: variables, indexed, recordFields, pointers (default all) |
| `minCount` | integer |  | Leave out entries used at fewer places (default 1) |
| `max` | integer |  | Rows per list (default 200, max 5000) |

### Playthrough mapping

#### `mapping_session`

Playthrough mapping, as the desktop app records it for players: start a session (the code/data log starts empty; the log from before is merged back at the end), play or drive the game, then stop to get a .gmap bundle. The run is cut into segments when a segment variable of the game's mapping pack changes (gaia-games games/<game>/regions/<region>/mapping.json), on save state loads and on resets; each segment keeps the code and data first seen in it, the routines that ran with call counts, the WRAM it read and wrote, and the pack's watched RAM. The bundle also has pack events, DMA/HDMA classes, indirect jumps with their pointer tables, and BRK/STP/WDM hits. Offsets and counts only: never ROM bytes. action: start | stop | status. stop writes the bundle to path, else <gaia-games>/local/<game>/sessions/, else the results folder. Without a pack the session is cut every intervalFrames, and the manifest lists variableCandidates: work RAM bytes that changed rarely and mostly around loads (new code or large DMA), the likely scene or mode variables for a new pack. Outside changes mark the segment, and merges leave marked segments out: memory written through MCP tools (taint memoryWrite), a Lua script loaded or run (load_script, run_script, run_recipe, a lua condition of run_until, self_test; taint script, and every later segment while it stays loaded) and set_cpu_state (taint cpuState). Unload scripts (list_scripts, unload_script) before a clean recording.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `action` | string | yes | start, stop or status |
| `root` | string |  | gaia-games folder, to find the game's pack (default: as load_gaia_db) |
| `pack` | string |  | A mapping.json to use instead of the game's own (for writing a pack) |
| `path` | string |  | stop: where to write the .gmap |
| `intervalFrames` | integer |  | start: without segment variables, cut a segment every this many frames (default 18000, 5 minutes) |
| `loadNewCode` | integer |  | start: new code bytes within 2 frames that count as a load, for variableCandidates (default 64) |
| `loadDmaBytes` | integer |  | start: DMA bytes within 2 frames that count as a load (default 8192) |

#### `load_mapping_bundle`

Read a .gmap bundle (a playthrough recording, from a player or mapping_session): checks it is for the loaded ROM (sha1) and holds only bundle files, loads its code/data log (merge: true ORs it into the current log, false replaces it) and returns the manifest, the counts and one line per segment (label, cause, frames, taint, new code bytes, routines). Then use get_segment_facts, get_run_facts or get_addressing_stats.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | .gmap file |
| `merge` | boolean |  | OR the bundle's log into the current one (default true) |
| `loadCdl` | boolean |  | Load the log at all (default true) |

#### `get_segment_facts`

What one segment of a bundle shows: the code and data first seen in it (ranges), the routines that ran with their call counts and names (load_gaia_db first for names), the WRAM it wrote and read (with RAM names), the pack events, the DMA transfers that started in it, and why it may be tainted. Give segment (index) or label (all segments whose label contains it).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string |  | .gmap file (default: the last one loaded or recorded) |
| `segment` | integer |  | Segment index |
| `label` | string |  | Segments whose label contains this text |
| `max` | integer |  | Rows per list (default 100, max 2000) |

#### `merge_mapping_bundles`

Merge bundles of the same ROM (a folder of .gmap files, or paths): the code/data logs of their clean segments are ORed (tainted segments' first-seen bytes are left out unless includeTainted), and coverage is counted per 64 KB bank with how many independent sessions ran each byte (1 = a hint, 2+ = support). Writes the merged CDLv2 log to out (gaia-kit trace and census read it) and with load: true loads it. Bundles of another ROM are listed and skipped.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `folder` | string |  | Folder of .gmap files |
| `paths` | array<string> |  | Bundle files |
| `includeTainted` | boolean |  | Keep bytes first seen in tainted segments (default false) |
| `out` | string |  | Write the merged .cdl here |
| `load` | boolean |  | Load the merged log into the core (default false) |

#### `get_naming_candidates`

Naming candidates from bundles: routines and WRAM addresses that only ever ran (or were written) under one value of a segment variable, or around one pack event, across all clean segments of the given bundles. Each comes with the evidence (segments, sessions, calls). Routines and RAM that already have a name (load_gaia_db) are left out unless named: true. Candidates only: an agent proposes, review decides.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `folder` | string |  | Folder of .gmap files |
| `paths` | array<string> |  | Bundle files |
| `variable` | string |  | Segment variable id to group by (default: the first in the bundles' labels) |
| `named` | boolean |  | Also list what already has a name (default false) |
| `max` | integer |  | Rows per list (default 100, max 2000) |

### Code/data log (CDL)

#### `get_cdl_data`

Read code/data logger flags. format=summary returns counts; ranges returns merged [start,end,flags] runs (flags are masked by flagMask, default 0x03 = code|data; unreached bytes are skipped unless includeUnreached); bytes_base64 returns raw flag bytes (max 65536).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `type` | string |  | Memory type (default prgRom) |
| `memoryType` | string |  | Alias of type |
| `start` | integer |  | Start offset (default 0) |
| `offset` | integer |  | Alias of start |
| `length` | integer |  | Byte count (default: rest of memory; bytes_base64 is capped at 65536) |
| `format` | string |  | summary \| ranges \| bytes_base64 (default summary) |
| `flagMask` | integer |  | Mask applied to flags for ranges (default 3) |
| `includeUnreached` | boolean |  | Include runs whose masked flags are 0 (default false) |
| `maxRows` | integer |  | Maximum ranges returned (default 20000); use nextStart to continue |

#### `get_cdl_statistics`

Get code/data logger statistics.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `memoryType` | string |  | Optional memory type |

#### `reset_cdl`

Clear the code/data log.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `memoryType` | string |  | Memory type (default prgRom) |

#### `save_cdl`

Save the code/data log to a file (Mesen CDL format, includes the ROM CRC).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Output file path |
| `memoryType` | string |  | Memory type (default prgRom) |

#### `load_cdl`

Load a code/data log file. merge=true unions the code/data bits of the file with the current log instead of replacing it.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | CDL file path |
| `memoryType` | string |  | Memory type (default prgRom) |
| `merge` | boolean |  | Union with the current log (default false = replace) |

### Video and PPU

#### `take_screenshot`

Capture the current frame in-process (no screenshot folder involved). Returns JSON {frame, width, height, path?, sha1} and the PNG image. crop {x,y,w,h} selects a region of the rendered frame, scale resizes (nearest neighbour), path/label write the PNG (label gives <results>/screenshots/<label>_<frame>.png). layers (SNES: bg1 bg2 bg3 bg4 obj) shows only those layers: the server saves the state, renders the next frame with the other layers hidden, and restores the state (the image is then one frame later; renderedFrame says which).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `crop` | object |  | Region {x, y, w, h} in rendered-frame pixels |
| `scale` | number |  | Scale factor 0.25-8 (default 1) |
| `path` | string |  | Write the PNG here (relative paths go to the results folder) |
| `label` | string |  | Caller label used for a deterministic file name |
| `layers` | array<string> |  | Layers to show, for example ["obj"] |
| `returnImage` | boolean |  | Return the image in the response (default true) |

#### `get_ppu_state`

Structured PPU state. On SNES: every register field plus derived values (enabled layers on main/sub screen, colour math, windows, Mode 7 matrix, OAM settings). Other consoles: the raw PPU state.

_No parameters._

#### `get_dma_state`

SNES DMA/HDMA channels 0-7: control flags, B-bus register, A-bus address, size or indirect address, HDMA table address, line counter and enable flags, plus hdmaEnableMask.

_No parameters._

#### `get_oam`

Decoded sprite memory (SNES): 128 sprites with x, y, tile, name table, palette, priority, flips, size and on-screen flag. onlyOnScreen filters; first/count page the list.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `decoded` | boolean |  | Return decoded sprites (default true); false returns the raw 544 bytes as hex |
| `onlyOnScreen` | boolean |  | Only sprites that overlap the screen |
| `first` | integer |  | First sprite index |
| `count` | integer |  | Number of sprites (default 128) |

#### `get_tilemap_info`

Per-background tilemap info (SNES): tilemap and character base addresses, scroll, tilemap size, large tiles, plus the current BG mode.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `cpuType` | string |  | Optional CPU type |

#### `get_tilemap_size`

Get tilemap display size for a layer.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `layer` | integer |  | Layer index |
| `cpuType` | string |  | Optional CPU type |

#### `get_palette_info`

Get palette metadata and colours. With first/count/format the colours are returned as rows {index, rgb888, rgb555?}: rgb555 is the raw CGRAM word on SNES.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `cpuType` | string |  | Optional CPU type |
| `first` | integer |  | First palette index |
| `count` | integer |  | Number of colours (default: all) |
| `format` | string |  | rgb888 \| rgb555 (selects the row format) |

### Input

#### `get_input`

Get current override state for a controller port.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `port` | integer |  | Port index 0-7 |

#### `set_input`

Set the input override of a controller port. input is a button map ({"right": true}) merged into the current override; buttons (list of names) or mask (bits: a=1 b=2 x=4 y=8 l=16 r=32 up=64 down=128 left=256 right=512 select=1024 start=2048) replace it. With frames the buttons are held for exactly that many frames (the call advances them) and then released.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `port` | integer |  | Port index 0-7 |
| `input` | object |  | Button map to bool/number |
| `buttons` | array<string> |  | Button names to hold (replaces the override) |
| `mask` | integer |  | Button bit mask (replaces the override) |
| `frames` | integer |  | Hold for this many frames, then release |
| `turbo` | boolean |  | Run without the frame limiter |

#### `clear_input`

Clear input override for one or all ports.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `port` | integer |  | Optional port |

#### `play_input`

Play a frame-exact input sequence: sequence is [{frames, buttons:[..], port?, ports?:{"0":[..],"1":[..]}}]. Each segment sets the buttons (an empty list releases) and advances exactly `frames` frames. Stops early at a breakpoint. Buttons are released afterwards (release=false keeps the last segment).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `sequence` | array | yes | Segments [{frames, buttons}] |
| `port` | integer |  | Default port for segments (default 0) |
| `turbo` | boolean |  | Run without the frame limiter |
| `release` | boolean |  | Release the buttons afterwards (default true) |
| `thenPause` | boolean |  | Leave the emulator paused afterwards (default true) |

#### `record_input`

Record the input applied by set_input/play_input while frames advance. action=start begins (startState optionally names the state the recording starts from; its SHA-1 goes into the header); action=stop writes the file with the ROM SHA-1.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `action` | string | yes | start \| stop |
| `path` | string |  | Output file (results folder or absolute); required for start |
| `startState` | string |  | Optional state file the recording starts from |

#### `play_input_file`

Replay a recording made by record_input. The ROM SHA-1 in the header must match the loaded ROM (requireRomMatch). loadStartState loads the recorded start state first (its SHA-1 is verified).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Recording file |
| `requireRomMatch` | boolean |  | Verify the ROM SHA-1 (default true) |
| `loadStartState` | boolean |  | Load the start state named in the header first (default false) |
| `turbo` | boolean |  | Run without the frame limiter |
| `release` | boolean |  | Release the buttons afterwards (default true) |

### TAS session and movie

#### `tas_new`

Start a TAS session: applies the deterministic sync settings, puts the console at the movie start (power cycle / reset / a state), hooks the movie input into the controllers, and takes the frame 0 anchor state of the greenzone. Settings default to RamPowerOnState=allZeros and no random power-on state (override in sync). While a session is active the movie drives the controller ports (input overrides are cleared). Position F = frames stepped from the start; the state at F shows the effect of rows 0..F-1. Note: Mesen loads the ROM's battery file on power-on; remove it for a clean start.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `start` | string |  | power (default) \| reset \| state |
| `statePath` | string |  | State file the movie starts from (start=state) |
| `name` | string |  | Movie name |
| `author` | string |  | Author |
| `comments` | string |  | Comments |
| `sync` | object |  | Sync settings overrides: ramPowerOnState (allZeros\|allOnes\|random), enableRandomPowerOnState, region, spcClockSpeedAdjustment, ppuExtraScanlinesBeforeNmi, ppuExtraScanlinesAfterNmi, gsuClockSpeed, allowInvalidInput, enableStrictBoardMappings, port1 and port2 (snesController\|none; default snesController, required for input and lag detection) |
| `portsUsed` | integer |  | Number of controller ports recorded in exports (1-4, default 2) |
| `greenzoneInterval` | integer |  | Frames between greenzone states (default 60) |
| `maxGreenzoneStates` | integer |  | Greenzone size limit (default 300); the state with the smallest gap is evicted first |
| `readOnly` | boolean |  | Start in read-only mode (default false) |

#### `tas_status`

Report the TAS session: position, movie length, mode, rerecord count, lag summary, greenzone, branches, sync settings and warnings.

_No parameters._

#### `tas_set_mode`

Switch the session mode (read-only: playback, input is protected; read-write: recording/editing; off: end the session and release the controllers) and adjust session metadata or greenzone limits.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `mode` | string |  | read-only \| read-write \| off |
| `greenzoneInterval` | integer |  | Frames between greenzone states (5-3600) |
| `maxGreenzoneStates` | integer |  | Greenzone size limit (8-2000) |
| `name` | string |  | Movie name |
| `author` | string |  | Author |
| `comments` | string |  | Comments |
| `portsUsed` | integer |  | Number of controller ports recorded in exports (1-4) |

#### `tas_get_input`

Read movie rows. Each row lists the buttons per port as BK2 strings (UDLRsSYBXAlr, '.' = off) with the lag flag (read | lag | unknown) and the marker text.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `start` | integer |  | First frame (default: current position) |
| `count` | integer |  | Rows (default 50, max 5000) |
| `format` | string |  | bk2 (default) \| names \| mask |

#### `tas_edit`

Edit the movie (read-write mode). op: set (rows or sequence), press | release | toggle (buttons over frame..frame+count-1), clear, insert (empty rows), delete, truncate, copy, paste (insert | overwrite), marker, subtitle. An edit at frame e invalidates the greenzone after e and the lag flags from e. With restore=true (default) an edit before the current position moves the emulator back to the edit point (counts as a rerecord).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `op` | string | yes | set \| press \| release \| toggle \| clear \| insert \| delete \| truncate \| copy \| paste \| marker \| subtitle |
| `frame` | integer |  | First frame |
| `count` | integer |  | Number of frames (default 1) |
| `port` | integer |  | Port (default 0) |
| `buttons` | string |  | Buttons as a list of names, a 12 character BK2 string (UDLRsSYBXAlr, '.' = off) or an integer mask |
| `mask` | integer |  | Button mask |
| `bk2` | string |  | BK2 button string |
| `rows` | array<object> |  | set: [{frame, port?, ports?, buttons\|mask\|bk2}] |
| `sequence` | array<object> |  | set: run-length segments written from frame: [{frames, buttons, port?, ports?}] |
| `mode` | string |  | paste: insert \| overwrite (default overwrite) |
| `text` | string |  | marker / subtitle text (empty removes a marker) |
| `duration` | integer |  | subtitle duration in frames (default 120) |
| `restore` | boolean |  | Move back to the edit point when it is before the current position (default true) |
| `timeoutMs` | integer |  | Timeout for the restore |

#### `tas_seek`

Go to an exact frame: loads the nearest greenzone state at or before it (or just runs forward when that is closer) and runs to the frame. Backward seeks in read-write mode count as rerecords.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `frame` | integer | yes | Target frame |
| `turbo` | boolean |  | Run without the frame limiter |
| `timeoutMs` | integer |  | Timeout |

#### `tas_play`

Play the movie forward from the current position. frames or to select the length; by default it stops at the end of the movie (stopAtEnd). until stops at the first frame a memory condition holds ({memType?, address, size?, op, value, mask?}) or when the finished frame lagged ({"type":"lag"}).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `frames` | integer |  | Frames to play |
| `to` | integer |  | Play until this frame |
| `stopAtEnd` | boolean |  | Stop at the end of the movie (default true) |
| `until` | object |  | Stop condition (memory compare or lag) |
| `turbo` | boolean |  | Run without the frame limiter |
| `timeoutMs` | integer |  | Timeout |

#### `tas_step`

Frame advance. Read-write mode: input (or buttons/mask/bk2/port/ports) is written to the row about to be applied; without input the existing row is kept. Negative frames step backwards. skipLag repeats the input until the game read it (the frame was not a lag frame). Response includes lastFrameLag (provisional) for the row just applied.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `frames` | integer |  | Frames (default 1, negative = back) |
| `input` | object |  | Input of one or more frames: {frames?, buttons\|mask\|bk2\|input, port?, ports?:{"0":..,"1":..}} |
| `buttons` | string |  | Buttons as a list of names, a 12 character BK2 string (UDLRsSYBXAlr, '.' = off) or an integer mask |
| `mask` | integer |  | Button mask |
| `bk2` | string |  | BK2 button string |
| `port` | integer |  | Port for buttons/mask/bk2 (default 0) |
| `ports` | object |  | Per-port input {"0": buttons, "1": buttons} |
| `skipLag` | boolean |  | Repeat the input until a frame reads it (max 600 frames) |
| `turbo` | boolean |  | Run without the frame limiter |
| `timeoutMs` | integer |  | Timeout |

#### `tas_lag_log`

Lag flags of movie rows: log string ('.' read, 'L' lag, '?' unknown), lag frame ranges and counts. Row r is final at position r+2; the latest row is reported as provisional (inputReadSoFar).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `start` | integer |  | First frame (default 0) |
| `count` | integer |  | Rows (default 600, max 5000) |

#### `tas_greenzone`

Greenzone (save states along the movie): status, capture a state at the current position, clear, or set the interval and limit.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `action` | string |  | status (default) \| capture \| clear \| prune |
| `pin` | boolean |  | capture: keep the state when the limit forces evictions |

#### `tas_verify`

Verify a movie: replays it from the start (by default re-doing the power cycle / reset / start state) and hashes the machine state (work RAM, VRAM, CGRAM, OAM, SPC RAM, save RAM, CPU registers) every checkpointEvery frames. runs=2 proves determinism (both runs must produce identical hashes); compare=true checks against the checkpoints stored in the movie; record=true stores them (they are written to BK2 exports).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `to` | integer |  | Last frame (default: end of the movie) |
| `checkpointEvery` | integer |  | Frames between hashes (default 600) |
| `runs` | integer |  | Replays (1-5, default 2) |
| `fromStart` | boolean |  | Re-do the movie start before each run (default true); false starts from the frame 0 anchor state |
| `compare` | boolean |  | Compare run 1 with the checkpoints stored in the movie |
| `record` | boolean |  | Store the hashes of run 1 in the movie |
| `turbo` | boolean |  | Run without the frame limiter |
| `timeoutMs` | integer |  | Timeout per run |

### TAS branches, search and watches

#### `tas_branch_save`

Save a branch: a state at the current position plus a copy of the whole movie input (with lag flags and markers). Branches are not evicted from the greenzone.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | string |  | Branch name (default: branch <id>) |
| `note` | string |  | Free note |

#### `tas_branch_load`

Load a branch (read-write mode): replaces the movie input with the branch's, restores its state and position. Counts as a rerecord.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `branch` | string | yes | Branch id or name |

#### `tas_branch_list`

List the branches of the session.

_No parameters._

#### `tas_branch_diff`

Compare the input of two branches (or a branch and the current movie): first differing frame, number of differing frames and their ranges.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `a` | string |  | Branch id or name (default: the current movie) |
| `b` | string | yes | Branch id or name |

#### `tas_try`

Try several input candidates from one position and compare the outcome. Every candidate is {label?, sequence:[{frames, buttons, port?, ports?}]} or {label?, buttons, frames?}. Each runs runFrames frames from the start state (rows after the candidate come from the movie unless continueMovie=false); the movie is not changed unless commit selects a candidate. Reports the watched values, lag frames and whether target (a condition like {address, op, value}) was reached. score {watch, goal: max|min} or target pick the best candidate. Each candidate counts as a rerecord.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `frame` | integer |  | Start frame (default: current position) |
| `candidates` | array<object> | yes | Candidates |
| `runFrames` | integer |  | Frames to run per candidate (default: longest candidate + 20) |
| `continueMovie` | boolean |  | Rows after a candidate come from the movie (default true) |
| `watch` | array<object> |  | Values read at the end: [{name?, memType?, address, size?, signed?, bigEndian?}] |
| `until` | object |  | Stop a candidate early at the first frame this condition holds |
| `target` | object |  | Condition that makes a candidate a hit; the frame it first holds is reported |
| `score` | object |  | {watch: name, goal: max\|min} |
| `trace` | boolean |  | Report the watched values after every frame |
| `commit` | string |  | none (default) \| best \| <candidate index> |
| `timeoutMs` | integer |  | Timeout per candidate |

#### `tas_scan_delay`

Scan input delays: for every delay d in minDelay..maxDelay the idle input is held for d frames, then the action input for hold frames, then runFrames frames run. Reports the watched values, lag frames and the first delay that reaches target. Same options as tas_try. Use it to find the earliest frame an input works (menu, text box, jump buffer).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `frame` | integer |  | Start frame (default: current position) |
| `buttons` | string |  | Action buttons (names, BK2 string) |
| `mask` | integer |  | Action button mask |
| `bk2` | string |  | Action BK2 string |
| `ports` | object |  | Action input per port |
| `port` | integer |  | Port (default 0) |
| `idle` | string |  | Buttons held during the delay frames (default none) |
| `hold` | integer |  | Frames the action is held (default 1) |
| `minDelay` | integer |  | First delay (default 0) |
| `maxDelay` | integer |  | Last delay (default 30, max 600) |
| `step` | integer |  | Delay step (default 1) |
| `runFrames` | integer |  | Frames to run per delay (default maxDelay + hold + 30) |
| `continueMovie` | boolean |  | Rows after the action come from the movie (default false: empty input) |
| `watch` | array<object> |  | Values read at the end |
| `until` | object |  | Stop a run early at the first frame this condition holds |
| `target` | object |  | Condition that makes a delay a hit |
| `score` | object |  | {watch: name, goal: max\|min} |
| `trace` | boolean |  | Report the watched values after every frame |
| `commit` | string |  | none (default) \| best \| <candidate index> |
| `timeoutMs` | integer |  | Timeout per delay |

#### `ram_search_start`

Start a RAM search (like BizHawk's RAM Search): snapshots the values of a memory range as the candidate set. Filter it with ram_search_filter while the game runs, list the survivors with ram_search_list.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `id` | string |  | Search id (default "default"); an existing search with this id is replaced |
| `memType` | string |  | Memory type (default workRam) |
| `start` | integer |  | First address (default 0) |
| `end` | integer |  | Last address, inclusive (default: end of the memory) |
| `size` | integer |  | Value size in bytes: 1, 2 or 4 (default 1) |
| `alignment` | integer |  | Address step (default: size) |
| `signed` | boolean |  | Signed values |
| `bigEndian` | boolean |  | Big endian values |

#### `ram_search_filter`

Keep the candidates whose current value satisfies compare. compare: equal | notEqual | greater | less | greaterEqual | lessEqual | between (value..value2) | changed | unchanged | increased | decreased | delta (current - previous == value). to: value (compare against value; default when value is given) | previous (value at the last start/filter; default otherwise) | initial. The previous values are refreshed afterwards.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `id` | string |  | Search id (default "default") |
| `compare` | string | yes | Comparison |
| `to` | string |  | value \| previous \| initial |
| `value` | integer |  | Value to compare against |
| `value2` | integer |  | Upper bound for between |

#### `ram_search_list`

List the surviving candidates of a RAM search with their current, previous and initial values.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `id` | string |  | Search id (default "default") |
| `limit` | integer |  | Rows (default 100, max 5000) |
| `offset` | integer |  | Skip rows |

#### `watch_set`

Define the watch list: watches [{name?, memType?, address, size?, signed?, bigEndian?}] replaces it, add appends, remove deletes by name, clear empties it.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `watches` | array<object> |  | Replaces the list |
| `add` | array<object> |  | Entries to append |
| `remove` | array<string> |  | Names to remove |
| `clear` | boolean |  | Empty the list first |

#### `watch_sample`

Read the watch list now, or advance frames and sample it every frame (during a TAS session the movie input is applied and the TAS frame number is reported). Returns at most maxRows rows.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `frames` | integer |  | Frames to advance (default 0 = sample once) |
| `every` | integer |  | Sample every N frames (default 1) |
| `maxRows` | integer |  | Row limit (default 1000, max 20000) |
| `onlyChanges` | boolean |  | Only report frames where a value changed |
| `timeoutMs` | integer |  | Timeout |

### TAS movie files

#### `tas_import_bk2`

Import a BizHawk .bk2 (or a Mesen .bk2) as a new TAS session: checks the ROM SHA-1, applies the stored sync settings, restarts the console and hooks the input in (read-only by default). Reset/Power console events inside the movie and foreign start states are not replayed (reported as warnings). frameOffset shifts the input (positive inserts empty frames at the start, negative drops frames) to fine tune the sync with another emulator.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | BK2 file |
| `requireRomMatch` | boolean |  | Reject a movie made for another ROM (default true) |
| `frameOffset` | integer |  | Shift the input by this many frames |
| `sync` | object |  | Sync settings overrides applied over the movie's own (same keys as tas_new sync). A foreign BK2 has none, so this is how to try ramPowerOnState=allOnes\|random. |
| `readOnly` | boolean |  | Start in read-only mode (default true) |
| `greenzoneInterval` | integer |  | Frames between greenzone states (default 60) |
| `maxGreenzoneStates` | integer |  | Greenzone size limit (default 300) |

#### `tas_export_bk2`

Write the movie as a BizHawk .bk2 (zip with Header.txt, Input Log.txt, Comments.txt, Subtitles.txt, SyncSettings.json plus a Mesen.json entry with the sync settings, markers, checkpoints and lag flags). The input log uses the standard BK2 SNES layout; TASVideos accepts BizHawk/lsnes for SNES, so a Mesen2 movie is best-effort for other emulators and must be re-synced there.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Output file (results folder or absolute) |
| `includeLag` | boolean |  | Store the lag flags (default true) |
| `includeStartState` | boolean |  | For state-start movies, embed the start state (default true) |

#### `tas_import_input`

Import a recording made by record_input (mesen-mcp-input/1) as a new TAS session. A recording that started from a state needs that state file.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Recording file |
| `requireRomMatch` | boolean |  | Reject a recording made on another ROM (default true) |
| `readOnly` | boolean |  | Start in read-only mode (default true) |
| `greenzoneInterval` | integer |  | Frames between greenzone states (default 60) |
| `maxGreenzoneStates` | integer |  | Greenzone size limit (default 300) |

#### `tas_import_msm`

Import a native Mesen movie (.msm) as a new TAS session (input, ROM identity, power-on RAM state and an embedded start state when present).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Movie file |
| `requireRomMatch` | boolean |  | Reject a movie made for another ROM (default true) |
| `readOnly` | boolean |  | Start in read-only mode (default true) |
| `greenzoneInterval` | integer |  | Frames between greenzone states (default 60) |
| `maxGreenzoneStates` | integer |  | Greenzone size limit (default 300) |

#### `tas_export_msm`

Write the movie as a native Mesen movie (.msm): restarts the console at the movie start, records with the core's movie recorder while the movie plays, and stops at the end. Leaves the session at the end of the movie (the recorded movie contains a start state).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Output file (results folder or absolute) |

#### `tas_play_msm`

Play a native Mesen movie (.msm) with the core's own movie player for the given number of frames (no TAS session may be active: it would also feed the controllers).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Movie file |
| `frames` | integer |  | Frames to run (default 60) |
| `stop` | boolean |  | Stop the movie afterwards (default true) |
| `timeoutMs` | integer |  | Timeout |

### Save states

#### `save_state_file`

Save emulator state to a file and write a sidecar <path>.json with the ROM SHA-1, ROM path, frame count, server version, note and caller metadata.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Save-state file path |
| `note` | string |  | Optional free-form note stored in the sidecar |
| `meta` | object |  | Optional free-form object stored in the sidecar (for example the scene id) |

#### `load_state_file`

Load an emulator state file. By default the sidecar written by save_state_file must name the loaded ROM's SHA-1; otherwise the call fails with code rom_mismatch (or no_sidecar) and nothing is loaded.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `path` | string | yes | Save-state file path |
| `requireRomMatch` | boolean |  | Verify the sidecar ROM SHA-1 before loading (default true). false loads any state, as before. |

#### `list_states`

List save states in a folder with their sidecar fields and a valid flag (true when the sidecar ROM SHA-1 equals the loaded ROM).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `dir` | string | yes | Folder to scan for *.mss files |
| `recursive` | boolean |  | Scan sub-folders (default false) |

### Lua scripting and recipes

#### `load_script`

Load and execute a Lua script. Returns a stable scriptId and any log rows produced while loading. The server prepends a one-line prelude that provides emu.mcp.result(table) (JSON result, read it with get_script_result). Reusing a name replaces the script.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `code` | string | yes | Lua source code |
| `name` | string |  | Optional script name |
| `prelude` | boolean |  | Provide emu.mcp.result (default true) |
| `includes` | array<string> |  | Kit modules from the server's Lua lib folder to load before the script, for example ["mesen_kit", "iog_kit"] (see list_recipes for the folder) |

#### `run_script`

Atomic experiment: pause, load a script (with optional kit includes), advance frames, collect log and result, unload the script. Stops early when the script calls emu.mcp.done(). Returns stopReason (done|script_done|breakpoint|timeout), framesAdvanced, the log rows, the emu.mcp.result value, any files written with emu.mcp.writeFile (filesWritten) and a writes report (bytesQueued/bytesWritten/complete/warnings) plus logTruncated when output was lost. Large writeFile data is flushed a few KB per frame and the run continues until it has all arrived (within timeoutMs).

| Parameter | Type | Required | Description |
|---|---|---|---|
| `code` | string | yes | Lua source code |
| `name` | string |  | Script name (default run_script) |
| `frames` | integer |  | Frames to advance after loading (0-200000, default 60) |
| `timeoutMs` | integer |  | Give up after this many milliseconds |
| `turbo` | boolean |  | Run without the frame limiter |
| `unloadAfter` | boolean |  | Unload the script afterwards (default true) |
| `maxLog` | integer |  | Maximum log rows returned (default 500) |
| `fromReset` | string |  | Start from a reset: power (cold boot, RAM re-initialized, frame counter 0; true also means power) or soft (reset button, WRAM kept). The script is loaded before the first boot instruction, so it sees all of the boot code. A power cycle unloads other scripts. |
| `includes` | array<string> |  | Kit modules to load first, for example ["mesen_kit"] |

#### `get_script_log`

Get script log rows from the server-side ring (5000 rows). Returns {entries:[{seq,frame,script,text}], nextSeq, dropped}. Pass nextSeq back as sinceSeq to read only new rows. frame is the emulator frame when the row was collected (end of the step chunk), not the frame the script logged it.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | string |  | Only rows of this script |
| `sinceSeq` | integer |  | Return rows with seq >= sinceSeq (default 0 = everything still in the ring) |
| `max` | integer |  | Maximum rows (default 500, max 5000) |
| `clear` | boolean |  | Empty the ring after reading |

#### `get_script_result`

Get the last emu.mcp.result(table) value of a script (as JSON). Results are limited to about 90 KB.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | string | yes | Script name |

#### `list_scripts`

List the scripts loaded through this server.

_No parameters._

#### `unload_script`

Unload a script by name (removes its callbacks). Its log and result remain readable.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | string | yes | Script name |

#### `list_recipes`

List the Lua kit modules and ready-made recipes shipped with the server (the lib folder), with their arguments and what each recipe writes (writes: none, input, memory or cpu; readOnly). A recipe that writes never runs during a mapping session.

_No parameters._

#### `run_recipe`

Run a shipped recipe (see list_recipes) like run_script: pause, load kit and recipe, advance frames (stops early when the recipe calls emu.mcp.done()), return log and result, unload.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `name` | string | yes | Recipe name |
| `args` | object |  | Recipe arguments (available to the recipe as the Lua table 'args') |
| `frames` | integer |  | Frames to advance at most (default: the recipe's own default) |
| `timeoutMs` | integer |  | Give up after this many milliseconds |
| `turbo` | boolean |  | Run without the frame limiter |
| `unloadAfter` | boolean |  | Unload the script afterwards (default true) |
| `fromReset` | string |  | Start from a reset: power (cold boot, RAM re-initialized, frame counter 0; true also means power) or soft (reset button, WRAM kept). The script is loaded before the first boot instruction, so it sees all of the boot code. A power cycle unloads other scripts. |
| `maxLog` | integer |  | Maximum log rows returned (default 500) |

### Server and events

#### `get_capabilities`

Report the runtime: server and Mesen version, CPU/debug features, tools, the Lua emu.* functions, flags (video/audio/input/scriptIo), limits, the effective results folder (resultsDir) and lib folders (libDirs), the host path and the last self_test result. Works before any ROM is loaded (romLoaded:false, CPU fields omitted).

_No parameters._

#### `get_server_status`

Watchdog view of the server: whether a previous call is still stuck (busy), the last 5 tool calls with their duration and outcome, uptime, romLoaded and paused. Never blocked by a stuck call. Every tool call has a watchdog (timeoutMs + 15 s, or 120 s by default): a call that exceeds it returns {error:{code:"timeout"}} and pauses the emulator; calls made while it is still running return {error:{code:"busy"}}.

_No parameters._

#### `self_test`

Run the capability matrix on the loaded ROM and return pass/fail per feature: memory write/read/exec callbacks, emu.write/read, setInput in inputPolled, Lua savestate round trip, state file round trip, CDL, execution breakpoint, stepping, script log harvest, writeFile sandbox, screen buffer. The emulation state is restored afterwards.

_No parameters._

#### `subscribe_events`

Choose which server events are sent as notifications/mesen/event. Types and payloads: breakpointHit {event:breakpoint_hit, breakpointId, source, cpuType, address, value, memoryType, operationType, callbackType} for halting breakpoints and exception breaks only (step completions are not events); count/log breakpoints send {event:breakpoint_hit, breakpointId, action, name, count, newHits, frame} when read after a harvest; romLoaded {event:game_loaded}; stateLoaded {event:state_loaded, path}; frameEnd {event:frame_end, frame} (at most every frameEvery frames, sent when a stepping call returns); scriptLog {event:script_log, nextSeq} (new script log rows); error {event:error, tool, message}; gamePaused, gameResumed, emulationStopped. Default (never subscribed): breakpointHit, romLoaded, gamePaused, gameResumed, emulationStopped. An empty list disables all events.

| Parameter | Type | Required | Description |
|---|---|---|---|
| `types` | array<string> | yes | Event types to send |
| `frameEvery` | integer |  | Minimum frames between frameEnd events (default 60) |

<!-- MCP-API:END -->

## Credits and license

GaiaMesen is a fork of [MesenCE](https://github.com/nesdev-org/MesenCE), the community-maintained continuation of [Mesen2](https://github.com/SourMesen/Mesen2) by Sour (SourMesen). The emulation core, debugger and desktop UI are MesenCE's; the MCP server (`UI/Mcp`, `McpHost`, `tools`) is added on top. Thanks to everyone who contributed to Mesen2 and MesenCE.

Mesen is available under the GPL V3 license. Full text here: <http://www.gnu.org/licenses/gpl-3.0.en.html>

Copyright (C) 2014-2026 Sour, 2026 contributors

This program is free software: you can redistribute it and/or modify
it under the terms of the GNU General Public License as published by
the Free Software Foundation, either version 3 of the License, or
(at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.

You should have received a copy of the GNU General Public License
along with this program.  If not, see <http://www.gnu.org/licenses/>.
