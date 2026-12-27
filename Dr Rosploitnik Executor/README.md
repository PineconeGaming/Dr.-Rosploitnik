# Dr Rosploitnik Executor

Windows x64 desktop build of the Dr Rosploitnik Lua executor.

## Contents

- `DrRosploitnik.exe` — self-contained Windows x64 application (.NET 11 runtime bundled). Double-click to run; no install needed.
- `xeno/` — **Xeno API v1.4.0** (`Xeno.dll`) and its dependency DLLs. Keep this folder next to the exe.
- `scripts/` — script library folder loaded by the app (`hello.lua` is the starter example).

## Usage

1. Download this folder (or clone the repository).
2. Keep `DrRosploitnik.exe`, `xeno/`, and `scripts/` together.
3. Run `DrRosploitnik.exe`. Windows SmartScreen may warn because the exe is unsigned — choose **More info → Run anyway** if you trust the build.
4. Click **Inject** to attach via Xeno, or **Execute** to run scripts in the local Lua 5.4 VM.

The exe SHA-256: `8245e62ba7340ca8719a5a6e6c2355cc22ca10426ad3bf8089b24f63e4114564`  
`xeno/Xeno.dll` SHA-256: `6a6975880bb6d3d3272efc1bb42c60e2b9f784b4869305454c845701b325ba4a`

## Disclaimer

This software is provided for educational and research purposes only. Use it at your own risk and in accordance with the terms of service of any platform you use it with. The authors are not responsible for any consequences arising from its use.

**The API used by this executor is forked from Xeno Executor.** All credit for the underlying Xeno API and `Xeno.dll` belongs to the Xeno Executor project; this repository does not claim ownership of it.
