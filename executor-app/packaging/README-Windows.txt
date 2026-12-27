Dr Rosploitnik — Lua 5.4 editor & executor
==========================================

Double-click DrRosploitnik.exe to start. This build is self-contained
(.NET 11 runtime, Lua 5.4 and syntax-highlighting natives are bundled),
so there is nothing to install. Windows 10 / 11, x64.

Controls
--------
  Inject / Detach         Attach to Roblox clients via Xeno (or fall back to a
                          persistent local Lua VM); Detach stops routing there
  Execute  / Ctrl+Enter   Send the buffer to the ticked attached Roblox clients,
                          or run it locally on Lua 5.4 when Inject is off
  Stop                    Abort a running local script; the VM stays usable
  Open     / Ctrl+O       Open a .lua file into a tab
  New tab  / Ctrl+T       Fresh buffer tab (each tab keeps its own text + file)
  Close tab/ Ctrl+W       Close the active tab
  Save     / Ctrl+S       Save the active tab (asks for a path the first time)
  Clear output            Empty the console
  SCRIPTS (left panel)    Click a saved script to load it; type a name and hit
                          Save to store the buffer; X deletes; rescans on Refresh
  CLIENTS (right panel)   Checkboxes for each Roblox client Xeno sees (PID,
                          place, state). Execute only goes to ticked clients.
                          All / None set the ticks in one click.

What you get
------------
  - Roblox execution via Xeno API v1.4.0 (xeno\Xeno.dll + dependency DLLs)
  - Local Lua 5.4 VM fallback with print/log streaming and return values
  - 400 ms client polling with a live client list + targeting checkboxes
  - Script library: a scripts\ folder next to the exe, browsable in the UI
  - Console capture: print/warn/errors from Roblox scripts stream back into
    the OUTPUT panel through Xeno's workspace log (if the build exposes
    writefile; otherwise the console says so and output stays in Roblox)
  - 5 second runaway-script guard for local scripts
  - Lua errors and timeouts shown in the console; UI recovers
  - Local sandbox: os, io, debug, package, require, dofile, loadfile, luanet
    removed (pure Lua + string/table/math/utf8/coroutine stay)

Notes
-----
  - Keep the xeno\ folder next to DrRosploitnik.exe.
  - Verified: Xeno API suite 32/32 against the real Xeno.dll, console-capture
    protocol 26/26 under Lua 5.1, zip integrity, and a clean Wine launch of
    this exe. Not verifiable on the build host: live Roblox attach/execution
    and whether this Xeno build exposes writefile (the console reports its
    own capture status at runtime). Test those first on your machine.
  - Roblox/Xeno mode is Windows x64 only and needs network access (Xeno
    contacts its remote endpoints) and a supported Roblox version. It may
    require administrator rights and may be flagged by antivirus.
  - Xeno.Execute is fire-and-forget: Stop cannot cancel a script already
    sent, and console capture depends on the executor's file API.
  - The exe is unsigned, so Windows SmartScreen may say "Windows protected
    your PC": click "More info" -> "Run anyway".
  - The local sandbox is for your own scripts, not a hardened security boundary
    against hostile Lua.
  - Open/Save use plain UTF-8 .lua files.
