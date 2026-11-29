using System.Text.Json.Nodes;
using PadNook.Config;
using PadNook.Core;
using PadNook.Platform;

namespace PadNook.Live;

/// <summary>
/// Conditions of "if" actions and automations: { subject, op, value?, value2? }.
/// Subjects: var:NAME, counter:NAME, toggle:KEYID, mic (muted), vol (%), appvol:NAME (%), app.fg (process in front),
/// app.open:NAME, time (HH:MM), weekday (1 = Monday … 7 = Sunday), or any other live source (obs.*, media, cpu…).
/// Ops: on, off, eq, ne, gt, lt, contains, between, in.
/// </summary>
public sealed class Conditions(LiveService live, ToggleStore toggles)
{
    private readonly record struct Val(string? Text, double? Num, bool? Bool);

    private HashSet<string>? _openApps;
    private DateTime _openAppsAt;

    /// <summary>Windowed apps, cached briefly (several conditions in a row ask for them).</summary>
    private HashSet<string> OpenApps()
    {
        if (_openApps is null || (DateTime.UtcNow - _openAppsAt).TotalMilliseconds > 250)
        {
            _openApps = WindowControl.WindowedApps().ToHashSet(StringComparer.OrdinalIgnoreCase);
            _openAppsAt = DateTime.UtcNow;
        }
        return _openApps;
    }

    private static Val FromText(string? s) =>
        new(s, LiveStateStore.TryNumber(s, out var d) ? d : null, LiveStateStore.Truthy(s));

    private static Val FromLive(JsonNode? v)
    {
        if (v is null) return new(null, null, null);
        var text = J.Str(v["text"]);
        var num = J.Num(v["value"]);
        var st = J.Bool(v["state"]);
        return new(text, num ?? (LiveStateStore.TryNumber(text, out var d) ? d : null), st ?? (num is { } n ? n != 0 : LiveStateStore.Truthy(text)));
    }

    private Val Read(string subject)
    {
        var state = live.State;
        if (subject.StartsWith("var:", StringComparison.Ordinal)) return FromText(state.Variable(subject[4..]));
        if (subject.StartsWith("counter:", StringComparison.Ordinal))
        {
            var c = state.CounterValueOf(subject[8..]);
            return new(c.ToString(L.Culture), c, c != 0);
        }
        if (subject.StartsWith("toggle:", StringComparison.Ordinal))
        {
            var on = toggles.Get(subject[7..]);
            return new(on ? "true" : "false", on ? 1 : 0, on);
        }
        if (subject.StartsWith("app.open:", StringComparison.Ordinal))
        {
            var open = OpenApps().Contains(CoreAudio.NormalizeApp(subject[9..]));
            return new(open ? "true" : "false", open ? 1 : 0, open);
        }
        switch (subject)
        {
            case "mic":
                var muted = CoreAudio.GetMicMuted();
                return new(muted is null ? null : muted.Value ? "true" : "false", null, muted);
            case "vol":
                var m = CoreAudio.GetMasterState();
                return m is { } ms ? new($"{Math.Round(ms.Volume * 100)}", Math.Round(ms.Volume * 100), !ms.Muted) : new(null, null, null);
            case "app.fg":
                var fg = live.Foreground?.Exe;
                return new(fg, null, fg is not null);
            case "time":
                var now = DateTime.Now;
                return new(now.ToString("HH:mm"), now.Hour * 60 + now.Minute, null);
            case "weekday":
                var wd = ((int)DateTime.Now.DayOfWeek + 6) % 7 + 1;
                return new(wd.ToString(), wd, null);
        }
        if (subject.StartsWith("appvol:", StringComparison.Ordinal))
        {
            var states = CoreAudio.GetAppStates(new HashSet<string> { CoreAudio.NormalizeApp(subject[7..]) });
            return states.Values.FirstOrDefault() is var st && states.Count > 0
                ? new($"{Math.Round(st.Volume * 100)}", Math.Round(st.Volume * 100), !st.Muted)
                : new(null, null, null);
        }
        return FromLive(live.Get(subject));
    }

    /// <summary>"HH:MM" -> minutes of the day.</summary>
    private static double? Minutes(string? s) =>
        TimeSpan.TryParse(s?.Trim(), out var t) ? t.TotalMinutes : null;

    public bool Test(JsonNode? c)
    {
        if (c is null) return true;
        var subject = J.Str(c["subject"]) ?? "";
        var op = J.Str(c["op"]) ?? "on";
        var value = J.Str(c["value"]);
        var v = Read(subject);
        var isTime = subject == "time";
        double? Arg(string? s) => isTime ? Minutes(s) : LiveStateStore.TryNumber(s, out var d) ? d : null;

        switch (op)
        {
            case "on": return v.Bool == true;
            case "off": return v.Bool == false;
            case "gt": return v.Num is { } a && Arg(value) is { } b && a > b;
            case "lt": return v.Num is { } a2 && Arg(value) is { } b2 && a2 < b2;
            case "between":
            {
                if (v.Num is not { } x || Arg(value) is not { } lo || Arg(J.Str(c["value2"])) is not { } hi) return false;
                // Time ranges may cross midnight (22:00 – 06:00).
                return lo <= hi ? x >= lo && x <= hi : x >= lo || x <= hi;
            }
            case "in":
                return (value ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Any(p => Same(v, p));
            case "contains":
                return v.Text is { } t && !string.IsNullOrEmpty(value) && t.Contains(value, StringComparison.OrdinalIgnoreCase);
            case "ne": return !Same(v, value);
            default: return Same(v, value);
        }
    }

    /// <summary>Equality: numbers as numbers, yes/no as yes/no, app names without .exe, text ignoring case.</summary>
    private static bool Same(Val v, string? value)
    {
        if (value is null) return v.Text is null;
        if (v.Num is { } n && LiveStateStore.TryNumber(value, out var d)) return Math.Abs(n - d) < 1e-9;
        if (v.Bool is { } b && LiveStateStore.Truthy(value) is { } bb && !LiveStateStore.TryNumber(value, out _)) return b == bb;
        var a = v.Text ?? "";
        return string.Equals(CoreAudio.NormalizeApp(a), CoreAudio.NormalizeApp(value), StringComparison.OrdinalIgnoreCase)
               || string.Equals(a.Trim(), value.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A list of conditions with match = all (default) or any. An empty list is true.</summary>
    public bool TestAll(JsonNode? conditions, string? match)
    {
        var list = (conditions as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        if (list.Count == 0) return true;
        return match == "any" ? list.Any(Test) : list.All(Test);
    }
}
