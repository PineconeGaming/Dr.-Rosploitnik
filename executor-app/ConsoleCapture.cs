using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Dr__Rosploitnik;

/// <summary>
/// Script output capture for the Roblox/Xeno path.
///
/// Xeno.Execute is fire-and-forget: prints never come back through the DLL.
/// The only plausible channel home is the executor's own file API (writefile),
/// which this build exposes as a Lua global (its loader copies the whole
/// Xeno API table into the global environment). So every run is prefixed
/// with a small prelude that:
///   1. probes writefile (workspace-relative name, then absolute path),
///   2. mirrors print/warn into a line buffer, logging errors via xpcall,
///   3. rewrites the log file whole, with monotonically increasing sequence
///      numbers so the host can diff without missing or duplicating lines.
///
/// The host polls the file and appends new lines to the output console. If the
/// file never appears the capture is reported unavailable (once) instead of
/// failing silently. Everything degrades: no writefile -> no file -> the run
/// itself is untouched.
/// </summary>
public sealed class ConsoleCapture
{
    public const string FileName = "dr_console.log";

    /// <summary>%LOCALAPPDATA%\Xeno\workspace — Xeno's own script workspace.</summary>
    public static string LogPath
    {
        get
        {
            string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(root, "Xeno", "workspace", FileName);
        }
    }

    private readonly string? _logPathOverride;

    /// <summary>Production uses the workspace path; tests may inject their own.</summary>
    public ConsoleCapture(string? logPath = null) => _logPathOverride = logPath;

    /// <summary>The log file this instance reads/writes.</summary>
    public string FilePath => _logPathOverride ?? LogPath;

    /// <summary>Sequence number of the last line appended to the console.</summary>
    public long LastSequence { get; private set; }

    /// <summary>True once a log file has been observed for the current run.</summary>
    public bool SawFile { get; private set; }

    private string _pendingPath = string.Empty;

    /// <summary>
    /// Reset state before a run. The previous log is deleted so stale lines
    /// from an earlier run can never bleed into this one.
    /// </summary>
    public void BeginRun()
    {
        LastSequence = 0;
        SawFile = false;
        _pendingPath = FilePath;
        try
        {
            if (File.Exists(_pendingPath))
                File.Delete(_pendingPath);
        }
        catch (IOException) { /* a leftover handle is harmless: seq diff still works */ }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Full script: capture prelude + user code + closer. The user code is
    /// embedded in a long bracket whose level is chosen so it cannot collide,
    /// then executed under xpcall so uncaught errors are logged too.
    /// </summary>
    public static string BuildScript(string userCode, string absolutePath)
    {
        string open = "[==[";
        string close = "==]";
        int level = BracketLevel(userCode + absolutePath);
        open = "[" + new string('=', level) + "[";
        close = "]" + new string('=', level) + "]";

        string pathLiteral = ToLuaString(absolutePath);

        string prelude =
$@"local __dr_path = {pathLiteral}
local __dr_buf, __dr_seq, __dr_ok, __dr_wf = {{}}, 0, false, nil
local __dr_find = function(n)
  local f = rawget(_G, n)
  if type(f) == ""function"" then return f end
  local x = rawget(_G, ""Xeno"")
  if type(x) == ""table"" then
    f = rawget(x, n)
    if type(f) == ""function"" then return f end
  end
  return nil
end
__dr_wf = __dr_find(""writefile"") or __dr_find(""WriteFile"")
local __dr_write = function(text)
  if type(__dr_wf) ~= ""function"" then return false end
  if pcall(__dr_wf, ""{FileName}"", text) then return true end
  return pcall(__dr_wf, __dr_path, text)
end
local __dr_flush = function()
  if __dr_ok then __dr_write(table.concat(__dr_buf, ""\n"")) end
end
local __dr_emit = function(kind, msg)
  __dr_seq = __dr_seq + 1
  msg = tostring(msg or """")
  msg = string.gsub(msg, ""[\r\n]+"", "" "")
  if #msg > 4000 then msg = string.sub(msg, 1, 4000) .. ""..."" end
  __dr_buf[#__dr_buf + 1] = __dr_seq .. ""\t"" .. kind .. ""\t"" .. msg
  while #__dr_buf > 500 do table.remove(__dr_buf, 1) end
  __dr_flush()
end
__dr_ok = __dr_write(""# dr-ros console v1"")
if __dr_ok then
  __dr_emit(""I"", ""-- console capture active --"")
  local tp = rawget(_G, ""task"")
  if type(tp) == ""table"" and type(tp.spawn) == ""function"" and type(tp.wait) == ""function"" then
    tp.spawn(function()
      while true do tp.wait(1) __dr_flush() end
    end)
  end
end
local __dr_op = print
print = function(...)
  local n = select(""#"", ...)
  local parts = {{}}
  for i = 1, n do parts[i] = tostring(select(i, ...)) end
  __dr_emit(""P"", table.concat(parts, "" "" ))
  if __dr_op then return __dr_op(...) end
end
local __dr_ow = warn
warn = function(...)
  local n = select(""#"", ...)
  local parts = {{}}
  for i = 1, n do parts[i] = tostring(select(i, ...)) end
  __dr_emit(""W"", table.concat(parts, "" "" ))
  if __dr_ow then return __dr_ow(...) end
end
local __dr_load = loadstring or load
local __dr_run = function(__dr_code)
  if type(__dr_load) ~= ""function"" then
    __dr_emit(""E"", ""no loadstring available - cannot start script"")
    return
  end
  local f, err = __dr_load(__dr_code, ""=script"")
  if not f then
    __dr_emit(""E"", tostring(err))
    return
  end
  local ok, e = xpcall(f, function(m)
    __dr_emit(""E"", tostring(m))
    return m
  end)
  if not ok then __dr_emit(""I"", ""-- run stopped --"") end
  __dr_flush()
end
__dr_run({open}";

        string closer = $"{close})\n";

        return prelude + userCode + closer;
    }

    /// <summary>Long-bracket level whose closing sequence does not occur in <paramref name="text"/>.</summary>
    private static int BracketLevel(string text)
    {
        for (int level = 0; level < 64; level++)
        {
            string close = "]" + new string('=', level) + "]";
            if (!text.Contains(close))
                return level;
        }
        return 64;
    }

    /// <summary>Quote a string as a Lua literal.</summary>
    private static string ToLuaString(string value)
    {
        var sb = new StringBuilder("\"");
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 32)
                        sb.Append("\\").Append(((int)c).ToString("D3"));
                    else
                        sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    /// <summary>
    /// Read the log and return lines newer than <see cref="LastSequence"/> as
    /// (kind, text). Safe to call while the script is still writing: the file
    /// is read whole with shared access and malformed lines are skipped.
    /// </summary>
    public IReadOnlyList<(string Kind, string Text)> Poll()
    {
        var result = new List<(string, string)>();
        string path = _pendingPath.Length > 0 ? _pendingPath : FilePath;

        string content;
        try
        {
            if (!File.Exists(path))
                return result;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            content = reader.ReadToEnd();
        }
        catch (IOException)
        {
            return result; // mid-rewrite: try again next tick
        }
        catch (UnauthorizedAccessException)
        {
            return result;
        }

        SawFile = true;

        foreach (string raw in content.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0)
                continue;

            // protocol: <seq>\t<kind>\t<text>
            int tab1 = line.IndexOf('\t');
            if (tab1 <= 0 || !long.TryParse(line.AsSpan(0, tab1), out long seq))
                continue;
            if (seq <= LastSequence)
                continue;

            int tab2 = line.IndexOf('\t', tab1 + 1);
            string kind = tab2 > tab1 ? line[(tab1 + 1)..tab2] : "P";
            string text = tab2 > tab1 ? line[(tab2 + 1)..] : line[(tab1 + 1)..];
            result.Add((kind, text));
            LastSequence = seq;
        }

        return result;
    }
}
