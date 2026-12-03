using System.ComponentModel;
using System.Diagnostics;
using PadNook.Actions;

namespace PadNook.Platform;

/// <summary>Opens apps, files, folders and URLs the macOS way (open / open -a).</summary>
internal static class MacLaunch
{
    public static string Expand(string s)
    {
        s = Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'));
        if (s == "~" || s.StartsWith("~/", StringComparison.Ordinal))
            s = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) + s[1..];
        return s;
    }

    public static void Open(string target, string? args)
    {
        target = Expand(target);
        if (target.Length == 0) throw new ActionException(L.T("Nessun programma o indirizzo configurato"));
        var argv = string.IsNullOrWhiteSpace(args) ? [] : SplitArgs(Environment.ExpandEnvironmentVariables(args));
        var list = new List<string>();

        if (target.Contains("://", StringComparison.Ordinal) || target.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            list.Add(target);
        else if (target.EndsWith(".app", StringComparison.OrdinalIgnoreCase) || target.EndsWith(".app/", StringComparison.OrdinalIgnoreCase)
                 || (!target.Contains('/') && !File.Exists(target)))
        {
            // An app bundle, or just an app name ("Safari").
            list.AddRange(["-a", target.TrimEnd('/')]);
            if (argv.Count > 0) { list.Add("--args"); list.AddRange(argv); }
        }
        else if (File.Exists(target) && IsExecutable(target) && !target.EndsWith(".command", StringComparison.OrdinalIgnoreCase))
        {
            // A plain program or script: start it directly with its arguments.
            var psi = new ProcessStartInfo(target) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(target) ?? "" };
            foreach (var a in argv) psi.ArgumentList.Add(a);
            try { Process.Start(psi)?.Dispose(); }
            catch (Win32Exception ex) { throw new ActionException(L.F("Impossibile aprire \"{0}\": {1}", target, ex.Message)); }
            return;
        }
        else
        {
            if (!File.Exists(target) && !Directory.Exists(target)) throw new ActionException(L.F("Non trovato: {0}", target));
            list.Add(target);
        }

        var open = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false, RedirectStandardError = true };
        foreach (var a in list) open.ArgumentList.Add(a);
        using var p = Process.Start(open) ?? throw new ActionException(L.F("Impossibile aprire \"{0}\"", target));
        // "open" returns at once; an error (app not found) is reported on stderr.
        if (p.WaitForExit(5000) && p.ExitCode != 0)
        {
            var err = p.StandardError.ReadToEnd().Trim();
            throw new ActionException(L.F("Impossibile aprire \"{0}\": {1}", target, err.Length > 0 ? err : "open"));
        }
    }

    private static bool IsExecutable(string path)
    {
        try { return (File.GetUnixFileMode(path) & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0; }
        catch { return false; }
    }

    /// <summary>Splits a command line on spaces, keeping "quoted parts" together.</summary>
    public static List<string> SplitArgs(string s)
    {
        var list = new List<string>();
        var cur = new System.Text.StringBuilder();
        var quote = '\0';
        var any = false;
        foreach (var ch in s)
        {
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0'; else cur.Append(ch);
            }
            else if (ch is '"' or '\'') { quote = ch; any = true; }
            else if (char.IsWhiteSpace(ch))
            {
                if (cur.Length > 0 || any) list.Add(cur.ToString());
                cur.Clear();
                any = false;
            }
            else cur.Append(ch);
        }
        if (cur.Length > 0 || any) list.Add(cur.ToString());
        return list;
    }
}
