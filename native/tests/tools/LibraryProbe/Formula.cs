namespace LibraryProbe;

/// <summary>
/// The deterministic sample values every conformance test writes and expects, so the two languages need no shared
/// file. <c>native/tests/tools/library_peer.py</c> holds the same formulas; change both or neither.
/// </summary>
internal static class Formula
{
    /// <summary>Planar float32 [stems][2][n] for absolute samples <c>start .. start + n</c>; |v| is at most 0.4.</summary>
    public static float[] Stems(int stems, long start, int n, int seed)
    {
        var data = new float[stems * 2 * n];
        for (int s = 0; s < stems; s++)
            for (int c = 0; c < 2; c++)
                for (int i = 0; i < n; i++)
                    data[(s * 2 + c) * n + i] = (((seed * 7L + s * 13 + c * 5 + start + i) % 200) - 100) / 250f;
        return data;
    }

    /// <summary>A planar stereo mix whose peaks the two sides compute: the value for channel c at sample i.</summary>
    public static float Mix(int channel, long i) => (((i * 31 + channel * 17) % 200) - 100) / 250f;
}
