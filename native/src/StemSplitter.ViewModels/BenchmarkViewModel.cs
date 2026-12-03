using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Hardware;
using StemSplitter.Core.Platform;
using StemSplitter.ViewModels.Commands;

namespace StemSplitter.ViewModels;

/// <summary>Where the benchmark window is.</summary>
public enum BenchmarkStage
{
    /// <summary>Checking whether the model is installed.</summary>
    Checking,

    /// <summary>The model is not installed: the window says so and offers the download.</summary>
    NeedsModel,

    /// <summary>Downloading the model.</summary>
    Installing,

    /// <summary>Ready: one sentence and a Start button.</summary>
    Ready,

    /// <summary>Measuring, with a progress bar.</summary>
    Running,

    /// <summary>The result in plain words, with Email Results and Copy Results.</summary>
    Done,

    /// <summary>Something went wrong; the sentence says what, and Start tries again.</summary>
    Failed,
}

/// <summary>
/// Help > Run Benchmark: a small window that runs <c>bench</c> through the command catalog (the same measurement as
/// <c>stem-splitter bench</c>) and turns the result into a message a tester sends back with one press. Everything the
/// message says is built in the core (<see cref="BenchmarkShare"/>); the window only opens the mail link or copies the
/// text, through <see cref="OpenLink"/> and <see cref="CopyText"/>, which the view sets.
/// </summary>
public sealed partial class BenchmarkViewModel : ObservableObject
{
    /// <summary>The sentence at the top: what it does and how long it takes.</summary>
    public static readonly string Intro =
        $"Measures how fast {PlatformWording.ThisComputer()} separates music, so the developer can see how Stem Splitter runs on it. " +
        "It takes about a minute, plays no sound, and the report holds hardware and timing only.";

    private static readonly string CheckingText = $"Checking {PlatformWording.ThisComputer()}";

    private readonly BusClient _bus;
    private readonly IUiDispatcher _dispatcher;
    private CancellationTokenSource? _run;

    public BenchmarkViewModel(BusClient bus, IUiDispatcher dispatcher)
    {
        _bus = bus;
        _dispatcher = dispatcher;
    }

    /// <summary>Set by the view: opens a link (the <c>mailto:</c> one) with the system's handler.</summary>
    public Func<string, Task>? OpenLink { get; set; }

    /// <summary>Set by the view: puts text on the clipboard.</summary>
    public Func<string, Task>? CopyText { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsChecking), nameof(NeedsModel), nameof(IsInstalling), nameof(CanStart), nameof(IsRunning),
        nameof(IsDone), nameof(IsFailed), nameof(ShowsProgress), nameof(LiveKeepsUp), nameof(LiveFallsBehind))]
    private BenchmarkStage _stage = BenchmarkStage.Checking;

    /// <summary>0 to 1 while running or installing.</summary>
    [ObservableProperty]
    private double _progress;

    /// <summary>What is happening now, or why it stopped.</summary>
    [ObservableProperty]
    private string _message = CheckingText;

    /// <summary>The result in plain words, once it is done.</summary>
    [ObservableProperty]
    private string _resultText = string.Empty;

    /// <summary>A short note after Copy Results or Email Results.</summary>
    [ObservableProperty]
    private string _note = string.Empty;

    /// <summary>The finished share, or null.</summary>
    public BenchmarkShareMessage? Share { get; private set; }

    /// <summary>The model the benchmark measures (from <c>doctor</c>).</summary>
    public string ModelId { get; private set; } = "htdemucs";

    public bool IsChecking => Stage == BenchmarkStage.Checking;
    public bool NeedsModel => Stage == BenchmarkStage.NeedsModel;
    public bool IsInstalling => Stage == BenchmarkStage.Installing;
    public bool CanStart => Stage is BenchmarkStage.Ready or BenchmarkStage.Failed;
    public bool IsRunning => Stage == BenchmarkStage.Running;
    public bool IsDone => Stage == BenchmarkStage.Done;
    public bool IsFailed => Stage == BenchmarkStage.Failed;
    public bool ShowsProgress => Stage is BenchmarkStage.Running or BenchmarkStage.Installing;

    /// <summary>Done, and live mode will keep up (the green lamp).</summary>
    public bool LiveKeepsUp => IsDone && Share?.Report.LiveKeepsUp == true;

    /// <summary>Done, and live mode will not keep up (the amber lamp).</summary>
    public bool LiveFallsBehind => IsDone && Share?.Report.LiveKeepsUp == false;

    /// <summary>Called when the window opens: checks the model is installed.</summary>
    public async Task OpenAsync()
    {
        Stage = BenchmarkStage.Checking;
        Message = CheckingText;
        var doctor = await _bus.RunAsync<DoctorResult>(UiCommandNames.Doctor);
        if (!doctor.Ok) { Fail(doctor.Error!); return; }
        ModelId = doctor.Value!.ModelId;
        if (doctor.Value.Model.Ok)
        {
            Stage = BenchmarkStage.Ready;
            Message = Intro;
            return;
        }
        Stage = BenchmarkStage.NeedsModel;
        Message = $"The separation model is not installed yet ({doctor.Value.Model.Summary}) Download it first; the benchmark measures it.";
    }

    /// <summary>Downloads the model, then gets ready to start.</summary>
    [RelayCommand]
    private async Task DownloadModel()
    {
        Stage = BenchmarkStage.Installing;
        Progress = 0;
        Message = "Downloading the model";
        var outcome = await _bus.RunAsync<System.Text.Json.JsonElement>(UiCommandNames.ModelsInstall, new { id = ModelId }, new ProgressSink(this));
        if (!outcome.Ok) { Fail(outcome.Error!); return; }
        await OpenAsync();
    }

    /// <summary>Runs the benchmark.</summary>
    [RelayCommand]
    private async Task Start()
    {
        if (!CanStart) return;
        _run?.Dispose();
        _run = new CancellationTokenSource();
        Stage = BenchmarkStage.Running;
        Progress = 0;
        Note = string.Empty;
        Message = "Loading the model";
        CommandOutcome<BenchShareResult> outcome;
        try
        {
            outcome = await _bus.RunAsync<BenchShareResult>(UiCommandNames.Bench, new { }, new ProgressSink(this), _run.Token);
        }
        catch (OperationCanceledException)
        {
            Fail("The benchmark was stopped.");
            return;
        }
        if (!outcome.Ok) { Fail(outcome.Error!); return; }
        if (outcome.Value?.Share is not { } share) { Fail("The benchmark finished but sent no report."); return; }
        Share = share;
        ResultText = share.Summary;
        Progress = 1;
        Stage = BenchmarkStage.Done;
        Message = "Done. Send the result with Email Results (it opens your mail app with the message ready), or copy it.";
    }

    /// <summary>Opens the mail app with the message addressed and filled in.</summary>
    [RelayCommand]
    private async Task EmailResults()
    {
        if (Share is null || OpenLink is null) return;
        try
        {
            await OpenLink(Share.MailtoUrl);
            Note = string.IsNullOrEmpty(Share.Recipient)
                ? "Your mail app has the message ready. Add the address you were given, then press Send."
                : "Your mail app has the message ready. Press Send.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Note = $"No mail app opened ({ex.Message}). Use Copy Results and paste the text into an email instead.";
        }
    }

    /// <summary>Puts the same text as the email body on the clipboard.</summary>
    [RelayCommand]
    private async Task CopyResults()
    {
        if (Share is null || CopyText is null) return;
        await CopyText(Share.Body);
        Note = "Copied. Paste it into an email or a message.";
    }

    /// <summary>Stops a run when the window closes.</summary>
    public void Cancel() => _run?.Cancel();

    private void Fail(string error)
    {
        Stage = BenchmarkStage.Failed;
        Message = error;
    }

    /// <summary>Progress arrives on the bus's thread and is posted to the UI thread.</summary>
    private sealed class ProgressSink(BenchmarkViewModel vm) : IProgress<CommandProgress>
    {
        public void Report(CommandProgress value) => vm._dispatcher.Post(() =>
        {
            if (vm.Stage is not (BenchmarkStage.Running or BenchmarkStage.Installing)) return; // a late report after the end
            if (value.Fraction is { } f) vm.Progress = Math.Clamp(f, 0, 1);
            if (!string.IsNullOrWhiteSpace(value.Message)) vm.Message = value.Message;
        });
    }
}
