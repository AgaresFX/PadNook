using System.Text.Json.Nodes;
using PadNook.Core;
using PadNook.Live;

namespace PadNook.Actions;

/// <summary>{ type: "variable", name, op: set|add|sub|toggle|reset, value? } — named values shared by all devices.</summary>
public sealed class VariableAction(LiveStateStore state) : IActionHandler
{
    public string Type => "variable";

    public Task ExecuteAsync(JsonObject action, ActionContext ctx)
    {
        state.SetVariable(J.Str(action["name"]) ?? "", J.Str(action["op"]) ?? "set", J.Str(action["value"]));
        return Task.CompletedTask;
    }
}

/// <summary>
/// { type: "if", conditions: [...], match: all|any, then: Action?, else: Action? } — runs one of two actions
/// depending on variables, toggles, the PC's state, the time…
/// </summary>
public sealed class IfAction(Conditions conditions) : IActionHandler
{
    private const int MaxDepth = 6;

    public string Type => "if";

    public async Task ExecuteAsync(JsonObject action, ActionContext ctx)
    {
        if (ctx.Depth >= MaxDepth) throw new ActionException(L.T("Condizioni annidate troppo in profondità"));
        var ok = await Task.Run(() => conditions.TestAll(action["conditions"], J.Str(action["match"])));
        if ((ok ? action["then"] : action["else"]) is not JsonObject next) return;
        var error = await ctx.Executor.ExecuteAsync(next, ctx with { Depth = ctx.Depth + 1 });
        if (error is not null) throw new ActionException(error);
    }
}
