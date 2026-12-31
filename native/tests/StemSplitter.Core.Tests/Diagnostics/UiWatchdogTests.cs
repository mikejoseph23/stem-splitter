using Microsoft.Extensions.Logging;
using StemSplitter.Core.Commands;
using StemSplitter.Core.Diagnostics;
using StemSplitter.TestSupport;

namespace StemSplitter.Core.Tests.Diagnostics;

/// <summary>When the watchdog says that the window doesn't answer, and when it keeps quiet.</summary>
public class UiWatchdogTests
{
    private sealed class Lines : ILogger<UiWatchdog>
    {
        public List<string> All { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (All) All.Add(LogText.Of(state, exception));
        }
    }

    private readonly ManualTime _time = new();
    private readonly Lines _lines = new();
    private readonly Queue<Action> _ui = new();
    private readonly RunningCommands _running;
    private readonly UiWatchdog _watchdog;

    public UiWatchdogTests()
    {
        _running = new RunningCommands(_time);
        _watchdog = new UiWatchdog(_running.ToString, _time, _lines);
        _watchdog.Begin(_ui.Enqueue);
    }

    private void Seconds(int count, bool uiRuns, int each = 1)
    {
        for (int i = 0; i < count; i++)
        {
            if (uiRuns) while (_ui.TryDequeue(out var work)) work();
            _time.Advance(TimeSpan.FromSeconds(each));
            _watchdog.Look();
        }
    }

    [Fact]
    public void A_window_that_answers_is_never_mentioned()
    {
        Seconds(60, uiRuns: true);
        Assert.Empty(_lines.All);
    }

    [Fact]
    public void Five_silent_seconds_are_told_once_with_what_is_running_and_so_is_the_recovery()
    {
        Seconds(3, uiRuns: true);
        using var command = _running.Note("devices.list");
        Seconds(4, uiRuns: false);
        Assert.Empty(_lines.All);
        Seconds(20, uiRuns: false);
        Assert.StartsWith("the window hasn't answered for 5 s; commands running: devices.list (5 s); thread pool: ", Assert.Single(_lines.All));
        Seconds(5, uiRuns: true);
        Assert.Equal(2, _lines.All.Count);
        Assert.Equal("the window answers again after about 25 s", _lines.All[1]);
        Seconds(6, uiRuns: false);
        Assert.Equal(3, _lines.All.Count); // the next time counts again
    }

    [Fact]
    public void A_computer_that_slept_is_not_a_window_that_hangs()
    {
        Seconds(1, uiRuns: false, each: 3600);
        Seconds(5, uiRuns: true);
        Assert.Empty(_lines.All);
    }

    [Fact]
    public async Task It_watches_on_a_thread_of_its_own_until_it_is_disposed()
    {
        var asked = new SemaphoreSlim(0);
        var watchdog = new UiWatchdog();
        watchdog.Start(answer => { answer(); asked.Release(); });
        for (int i = 0; i < 2; i++) Assert.True(await asked.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));
        watchdog.Dispose();
    }
}
