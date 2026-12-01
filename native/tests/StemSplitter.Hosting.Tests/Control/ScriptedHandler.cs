using System.Text.Json;
using StemSplitter.Core.Commands;

namespace StemSplitter.Hosting.Tests;

/// <summary>A handler for a catalog entry whose behaviour a test supplies.</summary>
internal sealed class ScriptedHandler : ICommandHandler
{
    private readonly Func<JsonElement, CommandContext, Task<object>> _run;

    public ScriptedHandler(string name, Func<JsonElement, CommandContext, Task<object>> run)
    {
        Spec = CommandCatalog.Get(name);
        _run = run;
    }

    public CommandSpec Spec { get; }

    public Task<object> HandleAsync(JsonElement args, CommandContext context) => _run(args, context);
}
