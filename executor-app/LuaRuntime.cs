using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using KeraLua;
using NLua;
using NLua.Exceptions;

namespace Dr__Rosploitnik;

public enum LuaOutputKind
{
    Stdout,
    Info,
    Success,
    Warning,
    Error,
}

public sealed record LuaRunResult(
    bool Ok,
    bool Cancelled,
    bool TimedOut,
    long ElapsedMs,
    string? Error,
    IReadOnlyList<string> ReturnValues);

/// <summary>
/// Owns the Lua 5.4 VM(s) behind the executor.
///
/// * Runs are serialized and executed on the thread pool, so the UI never blocks.
/// * A Lua count hook fires every few thousand instructions and aborts the
///   chunk when the per-run time limit expires or Cancel() was requested,
///   without throwing away the VM.
/// * "Injected" = one long-lived VM whose globals persist between runs.
///   Detached = a fresh, sandboxed VM per run.
/// </summary>
public sealed class LuaRuntime : IAsyncDisposable
{
    public const int DefaultTimeoutMs = 5000;

    // How often (in VM instructions) the guard hook checks the clock / cancel flag.
    private const int HookInstructionCount = 5000;

    private readonly SemaphoreSlim _gate = new(1, 1);

    // Stored in a field so the GC cannot collect the delegate while native Lua
    // still holds a pointer to it.
    private readonly LuaHookFunction _hook;

    private NLua.Lua? _persistentVm;
    private volatile bool _attached;
    private bool _disposed;

    // Per-run state lives in a RunContext, so a Cancel() that arrives while the
    // run is still queued (before the worker thread picks it up) is not lost.
    private RunContext? _latest;   // most recently submitted run (Cancel targets this)
    private RunContext? _active;   // run currently executing inside Lua (read by the hook)

    private sealed class RunContext
    {
        public readonly int TimeoutMs;
        public long DeadlineTicks;
        public int CancelRequested; // set by Cancel()
        public int AbortReason;     // 0 = none, 1 = cancelled, 2 = timed out (set by the hook)

        public RunContext(int timeoutMs) => TimeoutMs = timeoutMs;

        public void RequestCancel() => Interlocked.Exchange(ref CancelRequested, 1);
    }

    public LuaRuntime()
    {
        _hook = OnHook;
    }

    /// <summary>True while a persistent VM is attached ("Injected").</summary>
    public bool Attached => _attached;

    /// <summary>True while a chunk is executing.</summary>
    public bool IsRunning => Volatile.Read(ref _active) is not null;

    /// <summary>Raised from a worker thread for every line the script prints.</summary>
    public event Action<string, LuaOutputKind>? Output;

    /// <summary>
    /// Attach (keep one VM whose globals survive between runs) or detach
    /// (dispose it; the next run starts from a clean VM).
    /// </summary>
    public Task SetAttachedAsync(bool attach) => Task.Run(async () =>
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_attached == attach)
                return;

            _attached = attach;
            if (!attach)
            {
                var vm = _persistentVm;
                _persistentVm = null;
                DisposeVm(ref vm);
            }
        }
        finally
        {
            _gate.Release();
        }
    });

    /// <summary>
    /// Ask the script that is currently running to stop. The hook unwinds it
    /// with a Lua error; a persistent VM stays alive afterwards. No-op when idle.
    /// </summary>
    public void Cancel()
    {
        // Targeting the latest submitted run means Stop works even if it is
        // clicked before the worker thread has started executing it. Calling
        // Cancel while idle only touches a finished context, so it is harmless.
        Volatile.Read(ref _latest)?.RequestCancel();
    }

    /// <summary>Execute a Lua chunk and wait for it to finish.</summary>
    public Task<LuaRunResult> RunAsync(string code, int timeoutMs = DefaultTimeoutMs)
    {
        // Register the run before scheduling it so an immediate Cancel() (e.g.
        // Stop clicked right after Execute) still reaches this run.
        var context = new RunContext(timeoutMs);
        Volatile.Write(ref _latest, context);

        return Task.Run(async () =>
        {
            await _gate.WaitAsync().ConfigureAwait(false);
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var sw = Stopwatch.StartNew();

                NLua.Lua? vm = null;
                bool ephemeral = !_attached;
                try
                {
                    if (_attached)
                    {
                        _persistentVm ??= CreateVm();
                        vm = _persistentVm;
                    }
                    else
                    {
                        vm = CreateVm();
                    }

                    Volatile.Write(ref context.DeadlineTicks, Environment.TickCount64 + timeoutMs);
                    Volatile.Write(ref _active, context);

                    object[] results;
                    try
                    {
                        results = vm.DoString(code, "script");
                    }
                    catch (LuaScriptException ex)
                    {
                        sw.Stop();
                        int reason = Volatile.Read(ref context.AbortReason);
                        string message = reason switch
                        {
                            1 => "execution cancelled",
                            2 => $"execution limit of {timeoutMs} ms exceeded",
                            _ => string.IsNullOrWhiteSpace(ex.Message) ? "Lua error" : ex.Message,
                        };
                        return new LuaRunResult(
                            Ok: false,
                            Cancelled: reason == 1,
                            TimedOut: reason == 2,
                            ElapsedMs: sw.ElapsedMilliseconds,
                            Error: message,
                            ReturnValues: Array.Empty<string>());
                    }
                    catch (Exception ex)
                    {
                        sw.Stop();
                        return new LuaRunResult(false, false, false, sw.ElapsedMilliseconds, ex.Message, Array.Empty<string>());
                    }
                    finally
                    {
                        Volatile.Write(ref _active, null);
                    }

                    sw.Stop();
                    var values = new string[results.Length];
                    for (int i = 0; i < results.Length; i++)
                    {
                        values[i] = results[i] switch
                        {
                            null => "nil",
                            string s => s,
                            bool b => b ? "true" : "false",
                            _ => results[i].ToString() ?? string.Empty,
                        };
                    }

                    return new LuaRunResult(true, false, false, sw.ElapsedMilliseconds, null, values);
                }
                finally
                {
                    // A non-injected run gets its own throw-away VM.
                    if (ephemeral && vm is not null)
                        DisposeVm(ref vm);
                }
            }
            finally
            {
                _gate.Release();
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
                return;
            _disposed = true;
            var vm = _persistentVm;
            _persistentVm = null;
            DisposeVm(ref vm);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Called by the hook (on the Lua instruction-count boundary). The hook is
    // installed on the KeraLua state directly because NLua's SetDebugHook only
    // raises an event; raising a Lua error here unwinds the chunk.
    private void OnHook(IntPtr luaState, IntPtr ar)
    {
        var context = Volatile.Read(ref _active);
        if (context is null || Volatile.Read(ref context.AbortReason) != 0)
            return;

        int reason;
        if (Volatile.Read(ref context.CancelRequested) != 0)
            reason = 1;
        else if (Environment.TickCount64 > Volatile.Read(ref context.DeadlineTicks))
            reason = 2;
        else
            return;

        Volatile.Write(ref context.AbortReason, reason);

        var lua = KeraLua.Lua.FromIntPtr(luaState);
        lua.PushString(reason == 1
            ? "execution cancelled"
            : $"execution limit of {context.TimeoutMs} ms exceeded");
        lua.Error(); // longjmp back to the pcall inside NLua.DoString
    }

    private NLua.Lua CreateVm()
    {
        var vm = new NLua.Lua();
        try
        {
            var emit = typeof(LuaRuntime).GetMethod(nameof(Emit), BindingFlags.Public | BindingFlags.Instance)
                       ?? throw new MissingMethodException(nameof(LuaRuntime), nameof(Emit));

            // The bootstrap turns __emit into the upvalue behind print()/log() and
            // then deletes it, so scripts only see a pure Lua environment.
            vm.RegisterFunction("__emit", this, emit);
            vm.DoString(BootstrapLua, "bootstrap");
            vm.State.SetHook(_hook, LuaHookMask.Count, HookInstructionCount);
            return vm;
        }
        catch
        {
            DisposeVm(ref vm);
            throw;
        }
    }

    // Called from Lua through the registered __emit delegate.
    public void Emit(string line)
    {
        Output?.Invoke(line ?? string.Empty, LuaOutputKind.Stdout);
    }

    private static void DisposeVm(ref NLua.Lua? vm)
    {
        if (vm is null)
            return;
        try
        {
            vm.Dispose();
        }
        catch
        {
            // Best-effort native teardown.
        }
        vm = null;
    }

    private const string BootstrapLua = """
        -- Stream print()/log() straight back to the executor console.
        do
          local emit = __emit
          local tostr = tostring
          local concat = table.concat
          local select = select
          function print(...)
            local n = select('#', ...)
            local parts = {}
            for i = 1, n do
              parts[i] = tostr((select(i, ...)))
            end
            emit(concat(parts, '\t'))
          end
        end
        log = print

        -- Pure Lua sandbox: remove shell, file system, module loading, debug
        -- hooks and the CLR bridge (luanet) before any user code runs.
        luanet = nil
        io = nil
        os = nil
        dofile = nil
        loadfile = nil
        require = nil
        package = nil
        debug = nil
        __emit = nil
        """;
}
