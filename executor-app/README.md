# Dr Rosploitnik

A native dark-themed Lua editor / executor built with Avalonia. The editor is
AvaloniaEdit dressed in the Atom One Dark TextMate theme on a GitHub-dark
surface. When **Inject** succeeds on
Windows, scripts are sent to live **Roblox** clients through the bundled
**Xeno API v1.4.0** (`xeno\Xeno.dll`); otherwise they run locally on a real
**Lua 5.4** VM (NLua) inside the app — no browser, no WebView, no daemon.

```
┌────────────────────────────── Dr Rosploitnik (Avalonia 12 · net11.0) ──────────────────────────────┐
│ λ Dr Rosploitnik [LUA 5.4 · NATIVE]   Open  Save │ Inject  ▶ Execute            Clear output      │
│ ┌──┬──────────────┬──┬─────────────────────────────────────┬──┬───────────────┐                   │
│ │📁│ SCRIPTS   ↻  │  │ untitled.lua ×  aimbot.lua ×     ＋ │  │ ● CLIENTS  2  │                   │
│ │  │ hello.lua    │  ├─────────────────────────────────────┤  │ ☑ 8824 · place│                   │
│ │  │ aimbot.lua   │  │ AvaloniaEdit + TextMate (One Dark)  │  │ ☑ 4412 · place│                   │
│ │  │              │  │ Lua grammar · draggable splitters   │  │ All   None    │                   │
│  │ [name.lua][Save]│ └─────────────────────────────────────┘  │ Execute→tick  │                   │
│  │ rail (toggles)│   OUTPUT  stdout · values · errors · capture│ Not injected  │                   │
│ ├──┴──────────────┤   ▶ run #3 — 2 clients · 128 ms           ├───────────────┤                   │
│ ● Ready   Lua 5.4 · NLua runtime · Ctrl+T tab        Ln 12, Col 4   UTF-8 · spaces 2            │
└─────────────────────────────────────────────────────────────────────────────────────────────────────┘
```

## Download / run on Windows

A ready-to-share Windows x64 build is in
[`dist/DrRosploitnik-win-x64.zip`](dist/DrRosploitnik-win-x64.zip).

1. Unzip it and double-click **`DrRosploitnik.exe`**.
2. Nothing to install — it is a single self-contained exe (bundles .NET 11,
   Lua 5.4 and the UI/editor natives). Windows 10 / 11 x64.
3. The exe is unsigned, so SmartScreen may say "Windows protected your PC":
   click **More info → Run anyway**. (Sign it with a code-signing certificate
   to remove that prompt.)

The zip contains `DrRosploitnik.exe`, `README.txt` and the `xeno\` folder
(Xeno API v1.4.0 + DLL dependencies); the same files also sit unpacked in
`dist/win-x64/`. Keep `xeno\` next to the exe.

Xeno is a Windows x64, Roblox-attaching library: Inject loads it and asks it to
attach to running `RobloxPlayerBeta.exe` clients. It needs to run on Windows
x64, may require administrator rights, may be flagged by antivirus, and its
attach path contacts remote endpoints (including `xeno-now.pages.dev`), so
Roblox injection needs network access and a currently supported Roblox
version.

### Rebuilding the download

```bash
./publish-windows.sh                 # Linux / macOS → dist/DrRosploitnik-win-x64.zip
./publish-windows.sh win-arm64       # any Windows RID (win-x64, win-arm64, win-x86)
```

```powershell
.\publish-windows.ps1                # Windows PowerShell
.\publish-windows.ps1 -Rid win-arm64
```

Both run `dotnet publish -c Release -r <rid> --self-contained true` with
single-file publishing, compressed bundle, and native libraries extracted at
startup; they then zip the exe with `README.txt` and the `xeno\` folder.

## Run from source

```bash
dotnet run                 # from this folder, or press Run in Rider
```

The window starts with a commented sample script already loaded. The shipped
target is **Windows x64** (Xeno/Roblox only exists there); the Avalonia source
itself builds elsewhere, but only the Windows build is supported.

## Controls

| Action | How |
|---|---|
| **Execute** | purple button or `Ctrl+Enter` — sends the buffer to the **ticked** attached Roblox clients via Xeno when injected (CLIENTS panel), otherwise runs it in local Lua 5.4 |
| **Stop** | appears while a local script is running; aborts it immediately, VM stays usable (does not stop scripts already sent to Roblox) |
| **Inject / Detach** | on Windows, loads `xeno\Xeno.dll`, calls `Initialize` + `Attach` and polls `GetClients` for attached Roblox clients; if Xeno is unavailable it falls back to a persistent local VM (globals survive between runs) |
| **Open** | `Ctrl+O` — load a `.lua` file into a tab |
| **New tab / close tab** | `Ctrl+T` opens a new buffer tab, `Ctrl+W` closes the active one (each tab keeps its own text, file path and ● dirty marker) |
| **Save** | `Ctrl+S` — saves the active tab back to its file, or asks for a path the first time |
| **Script library** | left sidebar — every `.lua`/`.txt` in the `scripts\` folder beside the exe; click to load, type a name + **Save** to store the buffer, ✕ to delete, ↻ to rescan |
| **Client picker** | right panel — attached Roblox clients with checkboxes, PID/place/state; **All**/**None** set the ticks; Execute only targets ticked + attached clients |
| **Clear output** | empties the console |

Without Inject, every Execute uses a fresh sandboxed VM, so globals never leak
between runs.

## How execution works

- **Roblox path (Xeno)** — `XenoApi.cs` binds the six native exports of
  `Xeno.dll` (`Initialize`, `Attach`, `Version`, `Execute`, `GetClients`,
  `SetSetting`). After Inject, a 400 ms timer polls `GetClients` (JSON array of
  `[pid, name, version, state, placeId]`); Execute calls
  `Xeno.Execute(source, pids, count)` on every **ticked** client whose state is
  `Attached`. The call is fire-and-forget, and Xeno has no detach/unload export
  (Detach only stops routing scripts here).
- **Console capture (Roblox path)** — because `Execute` never returns output,
  `ConsoleCapture.cs` prefixes each run with a small Lua prelude that mirrors
  `print`/`warn` (and `xpcall`-caught errors) into
  `%LOCALAPPDATA%\Xeno\workspace\dr_console.log` via the executor's
  `writefile`, using sequence-numbered lines; a 400 ms timer diffs the file and
  streams new lines into this console. The prelude probes the file API first
  (workspace-relative, then absolute path): if this Xeno build exposes no
  `writefile` the run is untouched and the console says capture is unavailable
  instead of failing silently. Verified end-to-end against real Lua 5.1.
- **Runtime** — `LuaRuntime.cs` owns the VM(s), serialized on a background
  thread with `SemaphoreSlim` + `Task.Run`, so the UI thread never blocks.
- **Output streaming** — the bootstrap replaces `print`/`log` with a Lua
  function whose upvalue is a registered .NET callback; each line is raised as
  an event and marshalled to the UI console.
- **Sandbox** — before any user code runs, the VM's `os`, `io`, `debug`,
  `package`, `require`, `dofile`, `loadfile`, `luanet` and the temporary
  `__emit` bridge are set to `nil`. Only pure Lua + the safe standard libraries
  (`string`, `table`, `math`, `utf8`, `coroutine`, …) remain.
- **Runaway guard** — a Lua count hook (`KeraLua.Lua.SetHook`, every 5 000
  instructions) checks the per-run deadline (5 s) and a cancel flag. When either
  trips it raises a Lua error through `lua.Error()`, which unwinds the chunk
  back to NLua's `pcall`. The VM survives, so in the injected state partial
  globals remain.
- **Stop** — the toolbar button calls `LuaRuntime.Cancel()`. The flag is
  carried in a per-run `RunContext` that exists from the moment Execute is
  clicked, so a Stop clicked before the worker thread even starts is not lost.
- **Hook choice** — NLua's own `SetDebugHook` only raises an event and cannot
  abort a chunk, so the hook is installed on the underlying KeraLua state.
- **Errors** — Lua errors (including syntax errors) are shown in red in the
  console; the editor/runtime recover and the next Execute works normally.

## Project layout

| File | Role |
|---|---|
| `LuaRuntime.cs` | the engine: VM lifecycle, sandbox, streaming output, timeout, cancel, inject/detach |
| `XenoApi.cs` | P/Invoke bridge to `xeno\Xeno.dll` (load, exports, client JSON parsing) |
| `ConsoleCapture.cs` | Roblox output capture: Lua prelude builder + sequence-diffed log reader |
| `ScriptLibrary.cs` | the sidebar's `scripts\` folder (list/read/write/delete, safe names) |
| `xeno/` | Xeno v1.4.0 native API core + its bundled dependency DLLs (Windows x64) |
| `MainWindow.axaml` | window layout — toolbar, script sidebar, editor, console, client picker, status bar |
| `MainWindow.axaml.cs` | editor setup (TextMate), console, file dialogs, shortcuts, state UI, capture/library/picker wiring |
| `App.axaml` | dark theme, palette resources, button styles, AvaloniaEdit style include |
| `Assets/app.ico`, `Assets/icon.png` | exe icon and window/taskbar icon (gradient λ badge) |
| `packaging/README-Windows.txt` | the README.txt bundled inside the download zip |
| `publish-windows.sh`, `publish-windows.ps1` | one-command self-contained single-file Windows builds |
| `dist/DrRosploitnik-win-x64.zip` | the built, downloadable Windows x64 package |
| `Program.cs`, `App.axaml.cs`, `app.manifest` | untouched Avalonia template entry points |

Packages added to `Dr  Rosploitnik.csproj`:

- `Avalonia.AvaloniaEdit` 12.0.0 — code editor control
- `AvaloniaEdit.TextMate` 12.0.0 + `TextMateSharp.Grammars` 3.0.2 — Lua syntax grammar + Atom One Dark theme
- `NLua` 1.7.9 — real Lua 5.4 runtime (pulls in KeraLua)

## Notes & limits

- The sandbox removes the obvious escape hatches, but it is a convenience
  sandbox for your own scripts, not a hardened security boundary against
  hostile Lua. A few C-level standard library calls (e.g. a huge `string.rep`)
  run inside a single library call and cannot be interrupted mid-call.
- The 5 s guard and Stop fire at instruction-count boundaries, so they abort
  normal Lua loops/metamethods/coroutines almost instantly.
- The TextMate theme (Atom One Dark — the closest shipped match to
  GitHub-dark) only colours tokens; the editor background `#0D1117` and
  gutter colours are set separately to match the app palette. Fonts fall back
  per OS:
  `Cascadia Mono` → `Consolas` on Windows, `DejaVu Sans Mono` / `Noto Sans
  Mono` / `Liberation Mono` on Linux; UI text uses the embedded Inter font.
- Windows compatibility: native assets for `win-x64` (KeraLua's `lua54.dll`,
  SkiaSharp/HarfBuzz, Avalonia Win32) come from the packages and are bundled
  into the single exe. The window/taskbar icon and `.ico` come from `Assets/`.
- **Verified vs. not — the honest split.** Runtime-tested on this host: the
  Xeno API suite (32/32) against the real `Xeno.dll`, the console-capture
  protocol (26/26) under Lua 5.1, `unzip -t`, a Wine launch of the shipped
  exe (alive, correct window title, clean log) and a bounds/pixel check that
  every panel lays out inside the window. **Not testable here:** Xeno
  attaching to a live `RobloxPlayerBeta.exe` and script execution inside
  Roblox (no Windows/Roblox on the build host), and whether this Xeno build
  exposes `writefile` (its Lua API is an encrypted payload with no PDB) —
  the console detects that at runtime and says "capture unavailable" rather
  than failing. UI spacing/font rendering was verified structurally, not by
  eye. So: the DLL binding and the capture script are proven; the live
  Roblox attach path and actual captured output can only be confirmed on a
  real Windows + Roblox machine.

## Verification (what was actually tested)

Run on this Linux host against the shipped binaries — real attach/execute in
Roblox cannot be tested here, so those limits are stated plainly:

- **Xeno API runtime suite — 32/32 pass.** A win-x64 harness links the
  production `XenoApi.cs` and runs under Wine against the real
  `xeno\Xeno.dll`: DLL loads, all six exports bind, `Initialize()` → true,
  `Version()` → `v1.4.0`, `GetClients()` → `[]` and a stable 400 ms poll loop,
  `SetSetting`/`Execute`/`Attach` don't throw, plus 16 JSON-parsing cases
  mirroring XenoUI's own `ClientService.Parse`.
- **Console-capture protocol suite — 26/26 pass.** Runs the generated prelude
  under real **Lua 5.1** (Roblox's Lua version) with a fake `writefile`:
  bracket-safe embedding (user code containing `]]`/`]==]`), `print`/`warn`
  mirrored while the originals still fire, `xpcall` error capture, sequence
  diffing with no duplicate lines across polls, graceful no-`writefile`
  degradation (script still runs), and relative→absolute path fallback.
- **UI smoke test.** The published `DrRosploitnik.exe` launches under Wine,
  stays alive with a clean log and a correctly titled window (`Dr Rosploitnik —
  untitled.lua`); the XAML compiles with zero Avalonia errors.
- **Package integrity.** `unzip -t` passes; `Xeno.dll` SHA-256
  `6a6975880bb6d3d3272efc1bb42c60e2b9f784b4869305454c845701b325ba4a`
  matches the official v1.4.0 original byte-for-byte; all bundled dependency
  DLLs match the official release.
- **Not testable here:** Xeno attaching to a live `RobloxPlayerBeta.exe`,
  script execution inside Roblox, and whether this Xeno build exposes
  `writefile` (the capture reports its own status at runtime instead of
  assuming).
