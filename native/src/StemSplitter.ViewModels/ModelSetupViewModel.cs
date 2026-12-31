using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Models;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;
using StemSplitter.ViewModels.Display;
using StemSplitter.ViewModels.Localization;

namespace StemSplitter.ViewModels;

/// <summary>Where the model setup is.</summary>
public enum ModelSetupState
{
    /// <summary>Not read yet.</summary>
    Unknown,

    /// <summary>Not set up, and setting it up downloads the publisher's weights: the consent step shows.</summary>
    AskConsent,

    /// <summary>The user said "Not now": the app carries on without a model and says so.</summary>
    Declined,

    /// <summary>Not set up, nothing in the way (the yes is recorded, or the model needs none): one button sets it up.</summary>
    NotInstalled,

    /// <summary>Downloading, checking, building or compiling.</summary>
    Working,

    /// <summary>Stopped part way (cancelled, or an earlier run was interrupted); setting up again resumes the download.</summary>
    Paused,

    /// <summary>The last attempt failed; the reason is in plain words.</summary>
    Failed,

    /// <summary>The model is in place.</summary>
    Installed,
}

/// <summary>Where one step of the setup is.</summary>
public enum ModelSetupStepState
{
    Pending,
    Active,
    Done,
    Failed,
}

/// <summary>One of the four steps (download, check, build, compile) as the progress row shows it.</summary>
public sealed partial class ModelSetupStepViewModel : ObservableObject
{
    public ModelSetupStepViewModel(string stage, string title, string detail, bool isLast = false)
    {
        Stage = stage;
        Title = title;
        _detail = detail;
        IsLast = isLast;
    }

    /// <summary>The stage name <c>models.install</c> reports (<see cref="ModelSetupStages"/>).</summary>
    public string Stage { get; }

    /// <summary>The last step (no connecting line after it).</summary>
    public bool IsLast { get; }

    public string Title { get; }

    /// <summary>A few words under the title.</summary>
    [ObservableProperty]
    private string _detail;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPending), nameof(IsActive), nameof(IsDone), nameof(IsFailed), nameof(SpokenName))]
    private ModelSetupStepState _state;

    public bool IsPending => State == ModelSetupStepState.Pending;
    public bool IsActive => State == ModelSetupStepState.Active;
    public bool IsDone => State == ModelSetupStepState.Done;
    public bool IsFailed => State == ModelSetupStepState.Failed;

    /// <summary>The step for a screen reader: the mark beside the title says the state only to the eye.</summary>
    public string SpokenName => State switch
    {
        ModelSetupStepState.Active => UiText.Format("ModelSetup.StepActiveName", Title),
        ModelSetupStepState.Done => UiText.Format("ModelSetup.StepDoneName", Title),
        ModelSetupStepState.Failed => UiText.Format("ModelSetup.StepFailedName", Title),
        _ => Title,
    };
}

/// <summary>
/// The model setup in the first-run and Settings sheet: the consent step (what is downloaded, from where, the weights'
/// author's own statement, that the file is not ours), then progress through download, check, build and compile with
/// cancel and resume, plain-language errors, and once installed, the model, its source and a rebuild. Everything goes
/// through <c>models.list</c> and <c>models.install</c>, the same command the CLI and MCP use; the yes is recorded by
/// that command (<c>accept</c>), never here. The words come from <see cref="ModelSetupNotice"/> in the core.
/// </summary>
public sealed partial class ModelSetupViewModel : ObservableObject
{
    private readonly BusClient _bus;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action<string> _onError;
    private readonly Func<bool> _isVisible;
    private CancellationTokenSource? _cts;
    private int _run;

    /// <param name="bus">The command bus.</param>
    /// <param name="dispatcher">Progress arrives on the command's thread; this brings it to the UI thread.</param>
    /// <param name="onError">Shows a sentence in the window's alert bar (used when a setup fails while the sheet is closed).</param>
    /// <param name="isVisible">True while the sheet showing this is open.</param>
    public ModelSetupViewModel(BusClient bus, IUiDispatcher dispatcher, Action<string> onError, Func<bool> isVisible)
    {
        _bus = bus;
        _dispatcher = dispatcher;
        _onError = onError;
        _isVisible = isVisible;
        Steps =
        [
            new(ModelSetupStages.Download, UiText.Get("ModelSetup.StepDownload"), UiText.Get("ModelSetup.StepDownloadDetail")),
            new(ModelSetupStages.Check, UiText.Get("ModelSetup.StepCheck"), UiText.Get("ModelSetup.StepCheckDetail")),
            new(ModelSetupStages.Build, UiText.Get("ModelSetup.StepBuild"), UiText.Get(PlatformWording.Current == PlatformKind.MacOS ? "ModelSetup.StepBuildDetail.Mac" : "ModelSetup.StepBuildDetail.Other")),
            // Core ML compiles the model for the Mac's chip; ONNX Runtime has no compile step, but the first load prepares the
            // graphics card (or the CPU) and measures the machine, which is the same stage.
            PlatformWording.Current == PlatformKind.MacOS
                ? new(ModelSetupStages.Compile, UiText.Get("ModelSetup.StepCompile"), UiText.Get("ModelSetup.StepCompileDetail"), isLast: true)
                : new(ModelSetupStages.Compile, UiText.Get("ModelSetup.StepPrepare"), UiText.Get("ModelSetup.StepPrepareDetail"), isLast: true),
        ];
    }

    /// <summary>Raised on the UI thread when a setup has finished, so the sheet can check the computer again.</summary>
    public event Action? Finished;

    /// <summary>Opens a web page (set by the view; null in tests unless a test sets it).</summary>
    public Func<string, Task>? OpenLink { get; set; }

    // ---------------------------------------------------------------- state

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAskingConsent), nameof(IsDeclined), nameof(IsNotInstalled), nameof(IsWorking), nameof(IsPaused),
        nameof(IsFailed), nameof(IsInstalled), nameof(ShowsSteps), nameof(IsKnown))]
    [NotifyCanExecuteChangedFor(nameof(AcceptCommand), nameof(SetUpCommand), nameof(RebuildCommand), nameof(CancelCommand))]
    private ModelSetupState _state;

    public bool IsKnown => State != ModelSetupState.Unknown;
    public bool IsAskingConsent => State == ModelSetupState.AskConsent;
    public bool IsDeclined => State == ModelSetupState.Declined;
    public bool IsNotInstalled => State == ModelSetupState.NotInstalled;
    public bool IsWorking => State == ModelSetupState.Working;
    public bool IsPaused => State == ModelSetupState.Paused;
    public bool IsFailed => State == ModelSetupState.Failed;
    public bool IsInstalled => State == ModelSetupState.Installed;

    /// <summary>The step row shows while working and after a failure (where the failed step is marked).</summary>
    public bool ShowsSteps => IsWorking || (IsFailed && Steps.Any(s => s.State != ModelSetupStepState.Pending));

    /// <summary>The model this setup is for.</summary>
    [ObservableProperty]
    private string _modelId = DefaultManifest.DefaultModelId;

    /// <summary>The four steps.</summary>
    public ObservableCollection<ModelSetupStepViewModel> Steps { get; }

    // ---------------------------------------------------------------- the consent step

    /// <summary>Where the weights come from (the checkpoint URL).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ServerName))]
    private string _sourceUrl = DefaultManifest.HtdemucsCheckpoint.Url;

    /// <summary>The download size in bytes.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SizeText), nameof(WhatHappens), nameof(SizeDetail), nameof(ConsentSpoken))]
    private long _downloadBytes = DefaultManifest.HtdemucsCheckpoint.Size;

    /// <summary>"Meta's server".</summary>
    public string ServerName => UiText.Core(ModelSetupNotice.ServerName(SourceUrl));

    /// <summary>"about 84 MB".</summary>
    public string SizeText => UiText.Core(ModelSetupNotice.Size(DownloadBytes));

    /// <summary>"84.1 MB, checked against its SHA-256 before use".</summary>
    public string SizeDetail => UiText.Format("ModelSetup.SizeDetail", DownloadBytes / 1e6);

    public string Heading => UiText.Get("ModelSetup.Heading");

    public string WhatHappens => UiText.Core(ModelSetupNotice.WhatHappens(DownloadBytes));

    public string AuthorStatement => UiText.Format("ModelSetup.Quoted", UiText.Core(ModelSetupNotice.AuthorStatement));

    public string AuthorAttribution => UiText.Core(ModelSetupNotice.AuthorAttribution);

    public string StatementCitation => UiText.Core(ModelSetupNotice.StatementCitation);

    /// <summary>The link to the statement, naming where it is ("GitHub issue #327, May 2022").</summary>
    public string StatementLinkText => UiText.Get("ModelSetup.StatementLink");

    public string NotOurs => UiText.Core(ModelSetupNotice.NotOurs);

    /// <summary>When the yes was recorded, or null.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ConsentText))]
    private DateTimeOffset? _consentUtc;

    /// <summary>"You agreed to download it on 2 Dec 2026 at 22:41." or empty.</summary>
    public string ConsentText => ConsentUtc is { } at ? UiText.Format("ModelSetup.Consented", ServerName, Format.Day(at), Format.Clock(at)) : string.Empty;

    // ---------------------------------------------------------------- progress

    /// <summary>0 to 1 over the whole setup.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    private double _progress;

    public string PercentText => UiText.Format("ModelSetup.Percent", Math.Round(Progress * 100));

    /// <summary>What is happening now, in a sentence ("Downloading from Meta's server: 41.2 of 84.1 MB").</summary>
    [ObservableProperty]
    private string _progressText = string.Empty;

    /// <summary>The heading over the steps: "Setting up the model", or "Building the model again".</summary>
    [ObservableProperty]
    private string _workingHeading = UiText.Get("ModelSetup.SettingUp");

    /// <summary>Bytes of a download waiting to resume.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PartialText), nameof(SetUpText))]
    private long _partialBytes;

    /// <summary>"41.2 of 84.1 MB are downloaded; setup picks up where it stopped."</summary>
    public string PartialText => PartialBytes > 0
        ? UiText.Format("ModelSetup.Partial", PartialBytes / 1e6, DownloadBytes / 1e6)
        : UiText.Get("ModelSetup.NothingYet");

    /// <summary>The set-up button: "Resume" when part of the download is here.</summary>
    public string SetUpText => PartialBytes > 0 ? UiText.Get("ModelSetup.Resume") : UiText.Get("ModelSetup.SetUp");

    /// <summary>
    /// For a screen reader only: the setup's start, each step, every quarter of the download, and how it ended. The bar
    /// itself moves far too often to be read out.
    /// </summary>
    [ObservableProperty]
    private string _spoken = string.Empty;

    private (string? Stage, int Quarter) _spokenAt;

    /// <summary>The consent step in one go, read with its heading: what is downloaded, the author's words, whose file it is.</summary>
    public string ConsentSpoken => string.Join(" ", WhatHappens, AuthorStatement, AuthorAttribution + ".", NotOurs);

    // ---------------------------------------------------------------- failure

    [ObservableProperty]
    private string _errorTitle = string.Empty;

    [ObservableProperty]
    private string _errorMessage = string.Empty;

    /// <summary>The technical sentence behind the plain one, small, for a bug report; empty when there is none.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasErrorDetail))]
    private string _errorDetail = string.Empty;

    public bool HasErrorDetail => ErrorDetail.Length > 0;

    /// <summary>What failed, for the view and tests.</summary>
    [ObservableProperty]
    private ModelStoreErrorKind _errorKind;

    // ---------------------------------------------------------------- installed

    /// <summary>"The htdemucs model is ready and runs on Core ML."</summary>
    [ObservableProperty]
    private string _readySummary = string.Empty;

    /// <summary>"Built on this Mac on 2 Dec 2026 from the weights downloaded from Meta's server."</summary>
    [ObservableProperty]
    private string _builtText = string.Empty;

    /// <summary>The model was installed while another engine was already loaded: the app uses it after a restart.</summary>
    [ObservableProperty]
    private bool _restartNeeded;

    public string RestartText => UiText.Get("ModelSetup.Restart");

    /// <summary>True when the installed model was built from a publisher's download (and so can be rebuilt).</summary>
    [ObservableProperty]
    private bool _canRebuild;

    /// <summary>
    /// When not set up, but songs still separate on another engine (the Python fallback on a developer's Mac), a line
    /// saying so; empty otherwise.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFallbackNote))]
    private string _fallbackNote = string.Empty;

    public bool HasFallbackNote => FallbackNote.Length > 0;

    // ---------------------------------------------------------------- reading the state

    /// <summary>
    /// Reads the model's state (<c>models.list</c>). <paramref name="doctorModel"/> and <paramref name="engine"/> are the
    /// doctor's model check and engine, for the ready line and the fallback note. Leaves a running setup alone.
    /// </summary>
    public async Task Refresh(DoctorCheck? doctorModel = null, string? engine = null)
    {
        if (IsWorking) return;
        var list = await _bus.RunAsync<ModelsListInfo>(UiCommandNames.ModelsList);
        if (IsWorking) return; // a setup started while the list was read
        if (!list.Ok)
        {
            Fail(ModelStoreErrorKind.Other, list.Error!, null);
            return;
        }
        var models = list.Value?.Models ?? [];
        var model = models.FirstOrDefault(m => m.IsDefault) ?? models.FirstOrDefault();
        if (model is null)
        {
            State = ModelSetupState.Unknown; // a manifest with no model: the doctor's model check says what is wrong
            return;
        }
        Apply(model, doctorModel, engine);
    }

    private void Apply(ModelSetupInfo model, DoctorCheck? doctorModel, string? engine)
    {
        ModelId = model.Id;
        if (model.Source is { Length: > 0 } source) SourceUrl = source;
        if (model.DownloadBytes > 0) DownloadBytes = model.DownloadBytes;
        ConsentUtc = model.ConsentUtc;
        PartialBytes = model.PartialBytes;
        CanRebuild = model.BuildsFromCheckpoint;
        FallbackNote = !model.Installed && doctorModel is { Ok: true } && engine is { Length: > 0 } && engine != model.Engine
            ? UiText.Format("ModelSetup.Fallback", EngineName(engine))
            : string.Empty;

        if (model.Installed)
        {
            // RestartNeeded comes only from an install in this session and holds until the app restarts: the doctor names
            // the engine it would choose now, not the one this session has loaded.
            ReadySummary = !RestartNeeded && doctorModel is { Ok: true } && engine == model.Engine
                ? UiText.Format("ModelSetup.Ready", model.Id, EngineName(model.Engine))
                : UiText.Format("ModelSetup.IsSetUp", model.Id);
            BuiltText = model.BuildsFromCheckpoint
                ? model.InstalledUtc is { } at
                    ? UiText.Format(PlatformWording.Current == PlatformKind.MacOS ? "ModelSetup.BuiltOn.Mac" : "ModelSetup.BuiltOn.Other", Format.Day(at), ServerName)
                    : UiText.Format(PlatformWording.Current == PlatformKind.MacOS ? "ModelSetup.Built.Mac" : "ModelSetup.Built.Other", ServerName)
                : model.InstalledUtc is { } at2 ? UiText.Format("ModelSetup.InstalledOn", Format.Day(at2)) : UiText.Get("ModelSetup.Installed");
            State = ModelSetupState.Installed;
            return;
        }

        if (State == ModelSetupState.Declined && model.ConsentUtc is null) return; // the user said not now; keep saying so
        if (State == ModelSetupState.Failed) return; // keep the reason on screen until the user acts on it
        State = model.PartialBytes > 0 && (model.ConsentUtc is not null || !model.BuildsFromCheckpoint) ? ModelSetupState.Paused
            : model.BuildsFromCheckpoint && model.ConsentUtc is null ? ModelSetupState.AskConsent
            : ModelSetupState.NotInstalled;
    }

    // ---------------------------------------------------------------- actions

    /// <summary>"Agree and set up": runs <c>models.install</c> with <c>accept</c>, which records the yes, then sets up.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    public Task Accept() => Install(accept: true, rebuild: false);

    /// <summary>Set up (or resume) when nothing needs agreeing to.</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    public Task SetUp() => Install(accept: false, rebuild: false);

    /// <summary>Build the installed model again (downloads the weights again).</summary>
    [RelayCommand(CanExecute = nameof(CanStart))]
    public Task Rebuild() => Install(accept: false, rebuild: true);

    /// <summary>"Not now": nothing is downloaded and nothing recorded; the app runs without a model and says so.</summary>
    [RelayCommand]
    public void Decline()
    {
        if (IsWorking) return;
        State = ModelSetupState.Declined;
    }

    /// <summary>From the "no model yet" note, back to the consent step (or straight to the button when the yes is recorded).</summary>
    [RelayCommand]
    public void Reconsider()
    {
        if (IsWorking) return;
        State = ConsentUtc is null && CanRebuild ? ModelSetupState.AskConsent : PartialBytes > 0 ? ModelSetupState.Paused : ModelSetupState.NotInstalled;
    }

    /// <summary>Try again after a failure: the consent step if the yes is missing, else straight to setting up.</summary>
    [RelayCommand]
    public Task Retry()
    {
        if (ErrorKind == ModelStoreErrorKind.ConsentRequired || (ConsentUtc is null && CanRebuild))
        {
            State = ModelSetupState.AskConsent;
            return Task.CompletedTask;
        }
        return Install(accept: false, rebuild: false);
    }

    /// <summary>Stops the setup; a partial download stays and the next setup resumes it.</summary>
    [RelayCommand(CanExecute = nameof(IsWorking))]
    public void Cancel() => _cts?.Cancel();

    /// <summary>Opens the author's statement on GitHub.</summary>
    [RelayCommand]
    public async Task OpenStatement()
    {
        if (OpenLink is null) return;
        try { await OpenLink(ModelSetupNotice.StatementUrl); }
        catch (Exception ex) { _onError(UiText.Format("ModelSetup.LinkFailed", ex.Message, ModelSetupNotice.StatementUrl)); }
    }

    private bool CanStart() => !IsWorking;

    private async Task Install(bool accept, bool rebuild)
    {
        if (IsWorking) return;
        using var cts = new CancellationTokenSource();
        _cts = cts;
        int run = ++_run;
        foreach (var step in Steps) step.State = ModelSetupStepState.Pending;
        Steps[0].Detail = UiText.Format("ModelSetup.DownloadFrom", DownloadBytes / 1e6, ServerName);
        Progress = 0;
        ProgressText = PartialBytes > 0 ? UiText.Get("ModelSetup.Resuming") : UiText.Format("ModelSetup.Connecting", ServerName);
        WorkingHeading = rebuild ? UiText.Get("ModelSetup.Rebuilding") : UiText.Get("ModelSetup.SettingUp");
        ErrorKind = ModelStoreErrorKind.Other;
        ErrorTitle = ErrorMessage = ErrorDetail = string.Empty;
        State = ModelSetupState.Working;
        MarkStage(ModelSetupStages.Download);
        _spokenAt = (ModelSetupStages.Download, 0);
        Spoken = $"{WorkingHeading}. {ProgressText}";

        var progress = new UiProgress(this, run);
        CommandOutcome<ModelInstallInfo> outcome;
        try
        {
            outcome = await _bus.RunAsync<ModelInstallInfo>(UiCommandNames.ModelsInstall, new { id = ModelId, accept, rebuild }, progress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            _run++;
            _cts = null;
            State = ModelSetupState.Paused;
            await Refresh();
            if (!IsInstalled) State = ModelSetupState.Paused;
            Spoken = IsInstalled ? ReadySummary : PartialText;
            return;
        }
        finally
        {
            if (ReferenceEquals(_cts, cts)) _cts = null;
        }
        _run++; // progress posted after this point is stale

        if (!outcome.Ok)
        {
            var kind = ModelSetupNotice.KindOf(outcome.ErrorCode);
            if (kind == ModelStoreErrorKind.ConsentRequired)
            {
                ConsentUtc = null;
                State = ModelSetupState.AskConsent;
                return;
            }
            var failed = Steps.FirstOrDefault(s => s.IsActive);
            if (failed is not null) failed.State = ModelSetupStepState.Failed;
            Fail(kind, outcome.Error!, outcome.ErrorDetail);
            string failure = UiText.Format("ModelSetup.FailedAlert", ErrorTitle, ErrorMessage);
            if (_isVisible()) Spoken = failure;
            else _onError(failure); // the alert bar is read out itself
            await RefreshPartial();
            return;
        }

        foreach (var step in Steps) step.State = ModelSetupStepState.Done;
        Progress = 1;
        RestartNeeded = outcome.Value!.RestartNeeded;
        State = ModelSetupState.Installed;
        await Refresh();
        Spoken = RestartNeeded ? $"{ReadySummary} {RestartText}" : ReadySummary;
        Finished?.Invoke();
    }

    /// <summary>After a failure, the partial download (for the resume wording) without leaving the failure.</summary>
    private async Task RefreshPartial()
    {
        var list = await _bus.RunAsync<ModelsListInfo>(UiCommandNames.ModelsList);
        if (list.Ok && list.Value!.Models.FirstOrDefault(m => m.Id == ModelId) is { } model)
        {
            PartialBytes = model.PartialBytes;
            ConsentUtc = model.ConsentUtc;
        }
    }

    private void Fail(ModelStoreErrorKind kind, string message, string? detail)
    {
        ErrorKind = kind;
        ErrorTitle = UiText.Core(ModelSetupNotice.ErrorTitle(kind));
        ErrorMessage = message;
        ErrorDetail = detail ?? string.Empty;
        State = ModelSetupState.Failed;
        OnPropertyChanged(nameof(ShowsSteps));
    }

    /// <summary>One progress report, on the UI thread.</summary>
    private void OnProgress(CommandProgress p, int run)
    {
        if (run != _run || !IsWorking) return;
        if (p.Fraction is { } f) Progress = Math.Clamp(f, Progress, 1); // never runs backwards
        if (p.Message.Length > 0) ProgressText = p.Message;
        if (p.Stage is { } stage) MarkStage(stage);
        // The download is the first 80 % of the bar; the steps after it are short, so their first sentence is enough.
        var at = (p.Stage ?? _spokenAt.Stage, p.Stage == ModelSetupStages.Download ? (int)(Progress / 0.80 * 4) : 0);
        if (at == _spokenAt || p.Message.Length == 0) return;
        _spokenAt = at;
        Spoken = ProgressText;
    }

    private void MarkStage(string stage)
    {
        int at = Steps.Select(s => s.Stage).ToList().IndexOf(stage);
        if (at < 0) return;
        for (int i = 0; i < Steps.Count; i++)
            Steps[i].State = i < at ? ModelSetupStepState.Done : i == at ? ModelSetupStepState.Active : ModelSetupStepState.Pending;
    }

    private sealed class UiProgress(ModelSetupViewModel owner, int run) : IProgress<CommandProgress>
    {
        public void Report(CommandProgress value)
        {
            if (owner._dispatcher.CheckAccess()) owner.OnProgress(value, run);
            else owner._dispatcher.Post(() => owner.OnProgress(value, run));
        }
    }

    // ---------------------------------------------------------------- words

    /// <summary>An engine kind as a user reads it.</summary>
    public static string EngineName(string engine) => engine switch
    {
        DefaultManifest.CoreMLEngine => "Core ML",
        DefaultManifest.OnnxEngine => "ONNX Runtime",
        "python" => "Python",
        _ => engine,
    };


}
