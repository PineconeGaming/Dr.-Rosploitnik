using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace Dr__Rosploitnik;

public enum XenoClientState
{
    Failed = 0,
    Attaching = 1,
    Waiting = 2,
    Attached = 3,
}

public sealed record XenoClient(int Pid, string Name, string Version, XenoClientState State, long PlaceId)
{
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? $"PID {Pid}" : $"{Name} (PID {Pid})";
}

/// <summary>
/// Native bridge to Xeno.dll (v1.4.0).
///
/// The DLL is loaded from <c>xeno\Xeno.dll</c> next to the app (or from
/// <c>XENO_DLL_PATH</c>) and the six C exports are resolved by name:
///   Initialize(bool), Attach(), Version(), Execute(src, pids, count),
///   GetClients(), SetSetting(int, int).
///
/// Windows x64 only. Xeno has no shutdown export and keeps background threads
/// running, so a loaded module is intentionally never unloaded.
/// </summary>
public sealed class XenoApi
{
    public const int SettingAutoAttach = 0;
    public const int SettingDiscordRpc = 1;

    private const uint LoadWithAlteredSearchPath = 0x00000008;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryExW(string lpLibFileName, IntPtr hFile, uint dwFlags);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectoryW(string? lpPathName);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    [return: MarshalAs(UnmanagedType.I1)]
    private delegate bool InitializeFn([MarshalAs(UnmanagedType.I1)] bool debugConsole);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void AttachFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr VersionFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate IntPtr GetClientsFn();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void ExecuteFn(IntPtr source, IntPtr pids, UIntPtr count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void SetSettingFn(int type, int value);

    // Xeno.Execute hands the source pointer to a worker thread that converts it
    // (CP_UTF8) after the call returns, so the buffer must outlive the call.
    // The official XenoUI frees it immediately (same race); we instead retain
    // each buffer briefly and reclaim it on the next Execute.
    private readonly List<(IntPtr Ptr, long Ticks)> _retiredSources = new();
    private const long SourceGraceTicks = 5 * TimeSpan.TicksPerSecond;

    private readonly object _sync = new();
    private readonly InitializeFn _initialize;
    private readonly AttachFn _attach;
    private readonly VersionFn _version;
    private readonly GetClientsFn _getClients;
    private readonly ExecuteFn _execute;
    private readonly SetSettingFn _setSetting;
    private bool _initialized;
    private string? _versionText;

    public string DllPath { get; }

    private XenoApi(
        string dllPath,
        InitializeFn initialize,
        AttachFn attach,
        VersionFn version,
        GetClientsFn getClients,
        ExecuteFn execute,
        SetSettingFn setSetting)
    {
        DllPath = dllPath;
        _initialize = initialize;
        _attach = attach;
        _version = version;
        _getClients = getClients;
        _execute = execute;
        _setSetting = setSetting;
    }

    /// <summary>Locate xeno\Xeno.dll (or XENO_DLL_PATH) and bind all six exports.</summary>
    public static XenoApi Create()
    {
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Xeno.dll is a Windows x64 library");
        if (!Environment.Is64BitProcess)
            throw new PlatformNotSupportedException("Xeno.dll requires a 64-bit process");

        string dllPath = FindDll();
        string? dir = Path.GetDirectoryName(dllPath);
        if (!string.IsNullOrEmpty(dir))
            SetDllDirectoryW(dir);

        IntPtr module = LoadLibraryExW(dllPath, IntPtr.Zero, LoadWithAlteredSearchPath);
        if (module == IntPtr.Zero)
            throw new InvalidOperationException(
                $"could not load {dllPath} (Win32 error {Marshal.GetLastWin32Error()})");

        return new XenoApi(
            dllPath,
            Bind<InitializeFn>(module, "Initialize"),
            Bind<AttachFn>(module, "Attach"),
            Bind<VersionFn>(module, "Version"),
            Bind<GetClientsFn>(module, "GetClients"),
            Bind<ExecuteFn>(module, "Execute"),
            Bind<SetSettingFn>(module, "SetSetting"));
    }

    private static string FindDll()
    {
        string? env = Environment.GetEnvironmentVariable("XENO_DLL_PATH");
        if (!string.IsNullOrWhiteSpace(env) && File.Exists(env))
            return Path.GetFullPath(env);

        string inFolder = Path.Combine(AppContext.BaseDirectory, "xeno", "Xeno.dll");
        if (File.Exists(inFolder))
            return inFolder;

        string besideExe = Path.Combine(AppContext.BaseDirectory, "Xeno.dll");
        if (File.Exists(besideExe))
            return besideExe;

        throw new FileNotFoundException(
            $"Xeno.dll not found (expected at {inFolder})", inFolder);
    }

    private static T Bind<T>(IntPtr module, string exportName) where T : Delegate
    {
        try
        {
            IntPtr address = NativeLibrary.GetExport(module, exportName);
            return Marshal.GetDelegateForFunctionPointer<T>(address);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException($"Xeno.dll is missing export '{exportName}': {ex.Message}", ex);
        }
    }

    /// <summary>Call Xeno.dll's Initialize once; repeated calls return the first result.</summary>
    public bool Initialize(bool debugConsole = false)
    {
        lock (_sync)
        {
            if (_initialized)
                return true;
            if (!_initialize(debugConsole))
                return false;
            _initialized = true;
            _versionText = ReadVersion();
            return true;
        }
    }

    public bool IsInitialized
    {
        get { lock (_sync) return _initialized; }
    }

    /// <summary>Request attachment to running Roblox clients (asynchronous inside Xeno).</summary>
    public void Attach()
    {
        lock (_sync)
            _attach();
    }

    public string Version
    {
        get
        {
            lock (_sync)
                return _versionText ??= ReadVersion();
        }
    }

    public string GetClientsJson()
    {
        lock (_sync)
        {
            IntPtr ptr = _getClients();
            return ptr == IntPtr.Zero ? "[]" : Marshal.PtrToStringUTF8(ptr) ?? "[]";
        }
    }

    /// <summary>Fresh client list parsed from Xeno.dll's JSON (array of positional arrays).</summary>
    public IReadOnlyList<XenoClient> GetClients()
    {
        string json = GetClientsJson();
        return ParseClients(json);
    }

    public void SetSetting(int type, int value)
    {
        lock (_sync)
            _setSetting(type, value);
    }

    /// <summary>Run a Lua source string on the given Roblox client PIDs (fire-and-forget).</summary>
    public void Execute(string source, IReadOnlyList<int> pids)
    {
        byte[] sourceBytes = Encoding.UTF8.GetBytes(source + "\0");
        int[] ids = new int[pids.Count];
        for (int i = 0; i < ids.Length; i++)
            ids[i] = pids[i];

        IntPtr sourcePtr = Marshal.AllocHGlobal(sourceBytes.Length);
        IntPtr pidsPtr = ids.Length > 0 ? Marshal.AllocHGlobal(ids.Length * sizeof(int)) : IntPtr.Zero;
        try
        {
            Marshal.Copy(sourceBytes, 0, sourcePtr, sourceBytes.Length);
            if (pidsPtr != IntPtr.Zero)
                Marshal.Copy(ids, 0, pidsPtr, ids.Length);

            lock (_sync)
                _execute(sourcePtr, pidsPtr, (UIntPtr)(uint)ids.Length);
        }
        catch
        {
            // The call never happened, so no thread owns the source buffer.
            Marshal.FreeHGlobal(sourcePtr);
            sourcePtr = IntPtr.Zero;
            throw;
        }
        finally
        {
            if (pidsPtr != IntPtr.Zero)
                Marshal.FreeHGlobal(pidsPtr);   // PIDs are consumed synchronously
        }

        // Keep the source alive for the worker thread's grace window.
        if (sourcePtr != IntPtr.Zero)
        {
            lock (_sync)
            {
                long now = DateTime.UtcNow.Ticks;
                for (int i = _retiredSources.Count - 1; i >= 0; i--)
                {
                    if (now - _retiredSources[i].Ticks >= SourceGraceTicks)
                    {
                        Marshal.FreeHGlobal(_retiredSources[i].Ptr);
                        _retiredSources.RemoveAt(i);
                    }
                }
                _retiredSources.Add((sourcePtr, now));
            }
        }
    }

    private string ReadVersion()
    {
        IntPtr ptr = _version();
        return ptr == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUTF8(ptr) ?? string.Empty;
    }

    /// <summary>
    /// Xeno v1.4.0 GetClients format: JSON array of arrays
    /// [pid, name, version, state, placeId?] (state: 0 Failed, 1 Attaching,
    /// 2 Waiting, 3 Attached). Object form is also accepted defensively.
    /// </summary>
    public static List<XenoClient> ParseClients(string? json)
    {
        var list = new List<XenoClient>();
        if (string.IsNullOrWhiteSpace(json))
            return list;

        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
                return list;

            foreach (JsonElement element in doc.RootElement.EnumerateArray())
            {
                if (element.ValueKind == JsonValueKind.Array)
                {
                    if (element.GetArrayLength() < 4)
                        continue;
                    if (!TryGetInt(element[0], out int pid))
                        continue;
                    if (element[1].ValueKind != JsonValueKind.String || element[2].ValueKind != JsonValueKind.String)
                        continue;
                    TryGetInt(element[3], out int state);

                    long placeId = 0;
                    if (element.GetArrayLength() > 4)
                    {
                        if (element[4].ValueKind == JsonValueKind.Number && element[4].TryGetInt64(out long p))
                            placeId = p;
                        else if (element[4].ValueKind == JsonValueKind.String)
                            long.TryParse(element[4].GetString(), out placeId);
                    }

                    list.Add(new XenoClient(
                        pid,
                        element[1].GetString() ?? string.Empty,
                        element[2].GetString() ?? string.Empty,
                        (XenoClientState)state,
                        Math.Max(0, placeId)));
                }
                else if (element.ValueKind == JsonValueKind.Object)
                {
                    if (!TryGetPropertyInt(element, "pid", out int pid) || pid <= 0)
                        continue;
                    TryGetPropertyInt(element, "state", out int state);
                    long placeId = TryGetPropertyLong(element, "placeId");
                    list.Add(new XenoClient(
                        pid,
                        GetPropertyString(element, "name"),
                        GetPropertyString(element, "version"),
                        (XenoClientState)state,
                        Math.Max(0, placeId)));
                }
            }
        }
        catch (JsonException)
        {
            // Malformed/partial JSON: return whatever was parsed so far.
        }

        return list;
    }

    private static bool TryGetInt(JsonElement element, out int value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt32(out value))
            return true;
        if (element.ValueKind == JsonValueKind.String && int.TryParse(element.GetString(), out value))
            return true;
        return false;
    }

    private static bool TryGetInt64(JsonElement element, out long value)
    {
        value = 0;
        if (element.ValueKind == JsonValueKind.Number && element.TryGetInt64(out value))
            return true;
        if (element.ValueKind == JsonValueKind.String && long.TryParse(element.GetString(), out value))
            return true;
        return false;
    }

    private static bool TryGetPropertyInt(JsonElement obj, string name, out int value)
    {
        value = 0;
        return obj.TryGetProperty(name, out JsonElement prop) && TryGetInt(prop, out value);
    }

    private static long TryGetPropertyLong(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out JsonElement prop) && TryGetInt64(prop, out long value) ? value : 0;
    }

    private static string GetPropertyString(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;
    }
}
