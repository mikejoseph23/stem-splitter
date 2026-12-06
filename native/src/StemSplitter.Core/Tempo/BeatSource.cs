namespace StemSplitter.Core.Tempo;

/// <summary>Which separated audio a grid's beats were tracked in.</summary>
public enum BeatSource
{
    /// <summary>The <c>drums</c> stem: the usual source.</summary>
    Drums,

    /// <summary>The mix without drums and vocals (<c>bass</c> plus <c>other</c>, and any other instrument stems), where the drums are missing or too weak to follow.</summary>
    Mix,
}
