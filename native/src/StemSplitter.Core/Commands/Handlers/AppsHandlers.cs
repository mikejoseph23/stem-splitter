using StemSplitter.Core.Commands.Shapes;
using StemSplitter.Core.LocalApi;
using StemSplitter.Core.Localization;

namespace StemSplitter.Core.Commands.Handlers;

/// <summary><c>apps.list</c>. There is no command that allows an app: only the person at the question can.</summary>
public sealed class AppsListHandler : CommandHandler<NoArgs, AppsListResult>
{
    private readonly ApprovedApps _apps;

    public AppsListHandler(ApprovedApps apps) : base(CommandNames.AppsList) => _apps = apps;

    protected override Task<AppsListResult> RunAsync(NoArgs args, CommandContext context) =>
        Task.FromResult(new AppsListResult(_apps.Allowed().Select(a => new AllowedAppWire(a.Id, a.Signer, a.Name, a.AnsweredUtc)).ToList()));
}

/// <summary><c>apps.remove</c>. Works at once, also on a connection that is open.</summary>
public sealed class AppsRemoveHandler : CommandHandler<AppsRemoveArgs, AppsRemoveResult>
{
    private readonly ApprovedApps _apps;

    public AppsRemoveHandler(ApprovedApps apps) : base(CommandNames.AppsRemove) => _apps = apps;

    protected override Task<AppsRemoveResult> RunAsync(AppsRemoveArgs args, CommandContext context)
    {
        string id = Need(args.Id, "An app id");
        var found = _apps.Allowed().Where(a => a.Id == id).ToList();
        if (found.Count == 0) throw new CommandException(CoreText.Format("Command.NoSuchApp", id));
        foreach (var app in found) _apps.Forget(app.Id, app.Signer);
        return Task.FromResult(new AppsRemoveResult(id));
    }
}
