using StemSplitter.Core.Jobs;

namespace StemSplitter.ViewModels.State;

/// <summary>How splitting one song goes, whoever asked for it: the person at this window or another app.</summary>
/// <param name="Id">The song.</param>
/// <param name="Title">Its name as the window shows it, or null when it is gone from the library.</param>
/// <param name="State">Where it stands.</param>
/// <param name="Ready">Chunks ready so far.</param>
/// <param name="Total">Chunks in all; 0 until the file has been decoded.</param>
/// <param name="Left">Other songs still to be split, given when this one is <see cref="SplitState.Done"/>.</param>
/// <param name="Error">For <see cref="SplitState.Failed"/>: why, as the core's sentence.</param>
public sealed record SplitNews(string Id, string? Title, SplitState State, int Ready = 0, int Total = 0, int Left = 0, string? Error = null);
