# Dr Rosploitnik — Project Summary

**Date:** 2026-12-27 · **Target:** Windows x64 only · **Stack:** Avalonia 12 · .NET 11 · Lua 5.4 (NLua) · Xeno v1.4.0

## What it is

A shareable Windows Lua executor UI: edit scripts in a tabbed AvaloniaEdit
buffer, run them locally in a sandboxed Lua 5.4 VM, or send them into Roblox
through the Xeno v1.4.0 native API with per-client targeting and console
output capture.

## Deliverable

```
dist/DrRosploitnik-win-x64.zip        67.2 MB · 24 files
SHA-256  041f2ed1c6a4fc48bdb9ab19f4c7ea0d9d26849bdd51b544341cf699b34c818f
```

Contents: `DrRosploitnik.exe` (self-contained single file) · `README.txt` ·
`xeno\` (official Xeno.dll + dependency DLLs). Keep `xeno\` next to the exe.
Unpackaged copy: `dist/win-x64/`.

## Features

1. **Script library sidebar** — `scripts\` folder beside the exe (fallback
   `%LOCALAPPDATA%\DrRosploitnik\scripts`); click to load, name + Save, ✕
   delete, ↻ rescan, seeded with `hello.lua`.
2. **Client picker & targeting** — 400 ms `GetClients()` polling renders
   checkbox rows (PID · place · state); All/None toggles; Execute only sends
   to ticked + attached clients; check state preserved per PID across polls.
3. **Console output capture** — every Xeno run is prefixed with a Lua prelude
   that mirrors `print`/`warn`/`xpcall` errors into Xeno's workspace log via
   `writefile`; the host polls and diffs a seq-numbered line protocol into the
   OUTPUT panel. Degrades to a visible "capture unavailable" notice if the
   build lacks `writefile` (runtime detection — the API is an encrypted
   payload).
4. **Multi-tab editor** — per-tab buffer/path/dirty ● marker; `Ctrl+T` new,
   `Ctrl+W` close; pristine first tab is reused on Open.
5. **Design revamp** — GitHub-dark base (`#0D1117`/`#161B22`/`#1E2329`) +
   purple accents (`#8B5CF6`/`#A78BFA`), icon rail toggling the side panels,
   draggable splitters (sides + console), Atom One Dark syntax on the
   `#0D1117` editor surface, run-header chips in the console, pulsing status
   dot while running, Inter + Cascadia Mono typography.

## Execution paths

- **Roblox (Xeno)** — `XenoApi.cs` binds the six exports (`Initialize`,
  `Attach`, `Version`, `Execute`, `GetClients`, `SetSetting`). Fire-and-forget
  Execute; no detach export exists (Detach only stops routing here). Stop
  cannot cancel a script already sent.
- **Local fallback** — sandboxed Lua 5.4 VM (os/io/debug/package/require/
  dofile/loadfile/luanet removed), 5 s runaway guard, globals persist only
  while Injected.

## Verification

**Runtime-tested on the build host (Linux + Wine):**
- Xeno API suite — production code vs. real `Xeno.dll`: **32/32**
- Console-capture protocol under real Lua 5.1: **26/26**
- `unzip -t` clean; `Xeno.dll` SHA-256
  `6a6975880bb6d3d3272efc1bb42c60e2b9f784b4869305454c845701b325ba4a`
  matches the official v1.4.0 original byte-for-byte
- Shipped exe launches under Wine: alive, correct title, clean log
- Panel layout confirmed by runtime bounds dump + pixel scan

**Statically verified only (state plainly):**
- Xeno attaching to a live `RobloxPlayerBeta.exe` and in-Roblox execution —
  no Windows/Roblox here
- `writefile` availability in this Xeno build — no PDB, encrypted payload;
  handled by runtime capability detection
- Visual polish verified structurally, not by eye

**First things to check on a real Windows machine:** Inject (Xeno attach)
and whether OUTPUT shows the "capture unavailable" notice — those are exactly
the two untested paths.

## Rebuild

```bash
./publish-windows.sh        # → dist/DrRosploitnik-win-x64.zip
dotnet build "Dr  Rosploitnik.csproj" -c Release -r win-x64   # build only
```

Test harnesses: `/tmp/opencode/cap_test` (26 checks),
`/tmp/opencode/xeno_verify` (32 checks).
