using StemSplitter.Tests;

namespace StemSplitter.Core.Tests;

/// <summary>
/// Prove the lane tags reach the runner: <c>native/gate.sh slow</c> and <c>hardware</c> each run exactly one of these,
/// and <c>fast</c> runs neither. If the trait filter in the gate ever breaks, the lane scripts fail loudly (they
/// require at least one test to run).
/// </summary>
public class LaneTests
{
    [Fact, Slow]
    public void Slow_lane_runs_tagged_tests() { }

    [Fact, Hardware]
    public void Hardware_lane_runs_tagged_tests() { }
}
