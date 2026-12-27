# HANDOVER — resume this project anywhere

Written: 2026-12-27 · Build host: Linux (Wine for Windows-binary testing)

If you're opening this project fresh (new machine, new session, maybe
Windows), read this first — it plus `SUMMARY.md` and `README.md` contain
everything the previous conversation established.

## 1. State of the project

**DONE — shipped build:**

```
dist/DrRosploitnik-win-x64.zip    67.2 MB · 24 files
SHA-256 041f2ed1c6a4fc48bdb9ab19f4c7ea0d9d26849bdd51b544341cf699b34c818f
```

Contents: `DrRosploitnik.exe` (self-contained .NET 11 / single file),
`README.txt` (from `packaging/README-Windows.txt`), `xeno\` folder
(official Xeno v1.4.0 + dependency DLLs).

**Verification already done (do not redo unless code changes):**
- Xeno API suite: 32/32 against the real `Xeno.dll` under Wine
  (harness: `/tmp/opencode/xeno_verify` — **tmp, may be gone on a new
  machine; it links the production `XenoApi.cs`, recreate if needed**)
- Console-capture protocol: 26/26 under real Lua 5.1
  (harness: `/tmp/opencode/cap_test` — same caveat)
- `unzip -t` clean; `Xeno.dll` SHA-256
  `6a6975880bb6d3d3272efc1bb42c60e2b9f784b4869305454c845701b325ba4a`
  matches official v1.4.0 byte-for-byte
- Shipped exe launched under Wine: alive, titled window, clean log
- Layout confirmed by runtime bounds dump + pixel scan

**Never testable on Linux — test first on real Windows + Roblox:**
1. **Inject** → live Xeno attach to `RobloxPlayerBeta.exe`
2. Whether OUTPUT shows the **"capture unavailable"** notice (i.e. whether
   this Xeno build exposes `writefile`; its Lua API is an encrypted payload,
   no PDB exists)

## 2. Key decisions (from the conversation — don't relitigate)

- **Windows x64 only.** Linux/Sober backend abandoned by explicit user
  choice. Don't add cross-platform work.
- **Xeno stays stock.** Never modify original Xeno binaries; SHA must stay
  `6a697588…`.
- **SmartScreen:** left as-is (no manifest/UAC changes) — user's choice.
- **Feature set is closed:** script library, client picker/targeting,
  console capture — all built. Design revamp (GitHub-dark + purple palette,
  icon rail, multi-tab editor, splitters, One Dark syntax) is complete.
- **Console capture design:** Lua prelude mirrors print/warn/xpcall errors
  into `%LOCALAPPDATA%\Xeno\workspace\dr_console.log` via executor
  `writefile`; seq protocol `<seq>\t<kind>\t<text>`; host polls/diffs;
  graceful degradation when `writefile` missing (runtime detection).
- **Execute targets only ticked + attached PIDs**; rows default-checked on
  attach, check state preserved per PID across 400 ms polls.
- **`Xeno.Execute` is fire-and-forget** — Stop cannot cancel a sent script
  (no detach/unload export exists in the API).

## 3. File map (project root)

| File | Role |
|---|---|
| `MainWindow.axaml` | full UI: toolbar, icon rail, SCRIPTS panel, tabbed editor, console, CLIENTS panel, status bar |
| `MainWindow.axaml.cs` | all wiring: tabs (`ScriptTab`), rail/splitters, library handlers, client rows (`ClientRow`), capture poll, Execute targeting |
| `App.axaml` | palette tokens + ControlThemes (ToolButton, RailButton, EditorTabItem) + button styles + pulse animation |
| `XenoApi.cs` | P/Invoke to the six Xeno exports; hardened Execute (5 s source buffer) |
| `ConsoleCapture.cs` | prelude builder (`BuildScript`) + log reader (BeginRun/Poll/LastSequence) |
| `ScriptLibrary.cs` | scripts\ folder enumerate/read/write/delete/seed |
| `LuaRuntime.cs` | local sandboxed Lua 5.4 VM, 5 s guard |
| `packaging/README-Windows.txt` | becomes `README.txt` in the zip |
| `publish-windows.sh` / `.ps1` | rebuild + zip (sh: Linux/macOS host, ps1: Windows) |
| `SUMMARY.md` | project overview for sharing |
| `README.md` | full docs incl. honest verification section |

Build: `dotnet build "Dr  Rosploitnik.csproj" -c Release -r win-x64`
(note: the `.slnx` rejects `-r`; build the csproj directly)

## 4. Moving to Windows

1. Copy the whole project folder (you can skip `bin\` and `obj\` — 850 MB
   of build cache; `dist\` has the ready zip).
2. Install .NET 11 SDK + OpenCode on the new machine.
3. To **resume this exact conversation**: copy
   `~/.local/share/opencode/opencode.db` (plus `-wal`/`-shm` while
   OpenCode is closed) into the equivalent OpenCode data directory on
   Windows, then `opencode -c` from the project folder. Session id:
   `ses_d4b007183ffekrW6Vqa5CAxS6x`.
   **Simpler fallback:** start a new session and paste this file +
   `SUMMARY.md` — they contain the full context.
4. Test harnesses lived in `/tmp/opencode/` and will NOT survive the move;
   recreate from the descriptions in `README.md` § Verification if needed.
5. First Windows run: check Inject (live attach) and the console-capture
   notice — the only two untested paths.

## 5. Known-good hashes (for integrity checks after moving)

```
zip   041f2ed1c6a4fc48bdb9ab19f4c7ea0d9d26849bdd51b544341cf699b34c818f  dist/DrRosploitnik-win-x64.zip
exe   8245e62ba7340ca8719a5a6e6c2355cc22ca10426ad3bf8089b24f63e4114564  dist/win-x64/DrRosploitnik.exe
dll   6a6975880bb6d3d3272efc1bb42c60e2b9f784b4869305454c845701b325ba4a  xeno/Xeno.dll (official, must never change)
```
