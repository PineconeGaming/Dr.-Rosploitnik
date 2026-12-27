using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Dr__Rosploitnik;

/// <summary>
/// Folder of saved .lua scripts shown in the sidebar.
///
/// Lives in a <c>scripts\</c> folder next to the exe (portable, shareable
/// with the zip) and falls back to %LOCALAPPDATA%\DrRosploitnik\scripts when
/// the exe folder is not writable. The folder is created on first use and
/// seeded with a starter script so the panel is never empty.
/// </summary>
public sealed class ScriptLibrary
{
    private const string SeedName = "hello.lua";

    private const string SeedScript = """
        -- Dr Rosploitnik script library
        -- Click a script in the sidebar to load it here, Ctrl+Enter to run.

        print("hello from the script library")
        for i = 1, 3 do
            print("line", i)
        end
        """;

    public string Directory { get; }

    public ScriptLibrary()
    {
        Directory = ResolveDirectory();
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            string seed = Path.Combine(Directory, SeedName);
            if (!File.Exists(seed) && !Enumerate().Any())
                File.WriteAllText(seed, SeedScript);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string ResolveDirectory()
    {
        string beside = Path.Combine(AppContext.BaseDirectory, "scripts");
        try
        {
            System.IO.Directory.CreateDirectory(beside);
            // probe writability: zip extractions are writable, Program Files is not
            string probe = Path.Combine(beside, ".w");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return beside;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            string local = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "DrRosploitnik", "scripts");
            System.IO.Directory.CreateDirectory(local);
            return local;
        }
    }

    /// <summary>Script names (file name with extension) sorted alphabetically.</summary>
    public IReadOnlyList<string> Enumerate()
    {
        try
        {
            return System.IO.Directory.EnumerateFiles(Directory)
                .Where(f => f.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ||
                            f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .Where(n => n is not null)
                .Select(n => n!)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    public string PathFor(string name) => Path.Combine(Directory, Sanitize(name));

    public string Read(string name) => File.ReadAllText(PathFor(name));

    public void Write(string name, string content) => File.WriteAllText(PathFor(name), content);

    public void Delete(string name) => File.Delete(PathFor(name));

    /// <summary>Turn arbitrary input into a safe file name (keeps .lua).</summary>
    public static string Sanitize(string name)
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length == 0)
            return "script.lua";

        foreach (char c in Path.GetInvalidFileNameChars())
            name = name.Replace(c, '_');

        name = name.Trim('.', ' ');
        if (name.Length == 0)
            return "script.lua";

        return name.Contains('.') ? name : name + ".lua";
    }
}
