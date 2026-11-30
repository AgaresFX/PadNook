using System.IO.Compression;
using System.Text.Json.Nodes;
using PadNook.Actions;
using PadNook.Core;

namespace PadNook.Plugins;

/// <summary>
/// A plugin package (.pdk): a ZIP with plugin.json at its root, or inside a single top folder.
/// Read and checked before anything is written: size limits, no path outside the plugin folder.
/// </summary>
public sealed class PluginPackage : IDisposable
{
    public const string Extension = ".pdk";
    private const long MaxPackageBytes = 50L * 1024 * 1024;
    private const long MaxUnpackedBytes = 200L * 1024 * 1024;
    private const int MaxEntries = 2000;

    private readonly ZipArchive _zip;
    private readonly List<(ZipArchiveEntry Entry, string Path)> _files;

    public JsonObject Manifest { get; }
    public string Id { get; }
    public long UnpackedBytes { get; }
    public int FileCount => _files.Count;

    private PluginPackage(ZipArchive zip, JsonObject manifest, string id, List<(ZipArchiveEntry, string)> files, long unpacked)
    {
        _zip = zip;
        Manifest = manifest;
        Id = id;
        _files = files;
        UnpackedBytes = unpacked;
    }

    public static PluginPackage Open(string path)
    {
        path = path.Trim().Trim('"');
        if (!File.Exists(path)) throw new ActionException(L.T("File del plugin non trovato"));
        if (new FileInfo(path).Length > MaxPackageBytes) throw new ActionException(L.T("Il file del plugin è troppo grande (massimo 50 MB)"));
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(path); }
        catch (InvalidDataException) { throw new ActionException(L.T("Il file non è un plugin di PadNook (.pdk)")); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new ActionException(L.F("Impossibile leggere il file: {0}", ex.Message)); }
        try { return Read(zip); }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    private static PluginPackage Read(ZipArchive zip)
    {
        if (zip.Entries.Count > MaxEntries) throw new ActionException(L.F("Il plugin contiene troppi file (massimo {0})", MaxEntries));

        // Entry names with forward slashes; directory entries end with '/'.
        var entries = zip.Entries.Select(e => (Entry: e, Name: e.FullName.Replace('\\', '/'))).ToList();
        foreach (var (_, name) in entries)
        {
            var parts = name.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (name.StartsWith('/') || name.Contains(':') || parts.Any(p => p is "." or ".."))
                throw new ActionException(L.F("Percorso non valido nel plugin: {0}", name));
        }

        // plugin.json at the root, or in one top folder (a zipped folder).
        var prefix = "";
        if (!entries.Any(e => e.Name.Equals("plugin.json", StringComparison.OrdinalIgnoreCase)))
        {
            var tops = entries.Where(e => !e.Name.StartsWith("__MACOSX/", StringComparison.Ordinal))
                .Select(e => e.Name.Split('/')[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (tops.Count == 1 && entries.Any(e => e.Name.Equals($"{tops[0]}/plugin.json", StringComparison.OrdinalIgnoreCase)))
                prefix = tops[0] + "/";
            else
                throw new ActionException(L.T("Nel file manca plugin.json: non è un plugin di PadNook"));
        }

        var files = new List<(ZipArchiveEntry, string)>();
        long unpacked = 0;
        foreach (var (entry, name) in entries)
        {
            if (name.EndsWith('/') || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
            unpacked += entry.Length;
            if (unpacked > MaxUnpackedBytes) throw new ActionException(L.T("Il plugin è troppo grande una volta estratto (massimo 200 MB)"));
            files.Add((entry, name[prefix.Length..]));
        }

        var manifestEntry = files.First(f => f.Item2.Equals("plugin.json", StringComparison.OrdinalIgnoreCase)).Item1;
        string text;
        using (var r = new StreamReader(manifestEntry.Open())) text = r.ReadToEnd();
        var manifest = PluginHost.ParseManifest(text, fallbackId: null);
        return new PluginPackage(zip, manifest, J.Str(manifest["id"])!, files, unpacked);
    }

    /// <summary>Programs the plugin can start, for the confirmation ("python main.py", "powershell.exe").</summary>
    public List<string> Programs()
    {
        var list = new List<string>();
        if (Manifest["service"] is JsonObject svc) list.Add(CommandLine(svc));
        foreach (var kind in new[] { "actions", "sources" })
            foreach (var item in (Manifest[kind] as JsonArray ?? []).OfType<JsonObject>())
                if (item["run"] is JsonObject run) list.Add(CommandLine(run));
        return list.Where(s => s.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string CommandLine(JsonObject run)
    {
        var parts = new List<string> { J.Str(run["file"]) ?? "" };
        parts.AddRange((run["args"] as JsonArray ?? []).Select(a => J.Str(a) ?? "").Select(a => a.Contains(' ') ? $"\"{a}\"" : a));
        var s = string.Join(' ', parts).Trim();
        return s.Length > 160 ? s[..160] + "…" : s;
    }

    /// <summary>Extracts every file into <paramref name="target"/> (an empty folder).</summary>
    public void ExtractTo(string target)
    {
        var root = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var (entry, rel) in _files)
        {
            var dest = Path.GetFullPath(Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!dest.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new ActionException(L.F("Percorso non valido nel plugin: {0}", rel));
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            entry.ExtractToFile(dest, overwrite: true);
        }
    }

    public void Dispose() => _zip.Dispose();
}
