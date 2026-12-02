using StemSplitter.Core.Recording;

namespace StemSplitter.Core.Tests.Recording;

public class WavWriterTests
{
    [Fact]
    public void A_new_file_is_already_a_valid_empty_wav()
    {
        var ms = new MemoryStream();
        using var writer = new WavWriter(ms, leaveOpen: true);
        var wav = WavFile.Parse(ms.ToArray());
        Assert.Equal(0, wav.Frames);
        Assert.Equal(44100, wav.SampleRate);
        Assert.Equal(2, wav.Channels);
    }

    [Fact]
    public void The_header_is_correct_after_every_write_without_closing_the_file()
    {
        // What a crash leaves behind: the writer is never disposed, the bytes on disk are whatever the last write left.
        var ms = new MemoryStream();
        var writer = new WavWriter(ms, leaveOpen: true);
        var expected = new List<int>();
        for (int block = 1; block <= 5; block++)
        {
            var frames = Enumerable.Range(0, block * 7 * 2).Select(i => ((i * 37 + block) % 200 - 100) / 100f).ToArray();
            writer.Write(frames);
            expected.AddRange(WavFile.Quantize(frames));
            var wav = WavFile.Parse(ms.ToArray(), $"after block {block}");
            Assert.Equal(expected, wav.Samples);
        }
    }

    [Fact]
    public void Samples_are_24_bit_symmetric_clamped_and_nan_is_silence()
    {
        Assert.Equal(0, WavWriter.ToInt24(0f));
        Assert.Equal(8388607, WavWriter.ToInt24(1f));
        Assert.Equal(-8388607, WavWriter.ToInt24(-1f));
        Assert.Equal(8388607, WavWriter.ToInt24(3f));
        Assert.Equal(-8388607, WavWriter.ToInt24(-3f));
        Assert.Equal(0, WavWriter.ToInt24(float.NaN));
        Assert.Equal(4194304, WavWriter.ToInt24(0.5f));       // 4194303.5 rounds away from zero
        Assert.Equal(-4194304, WavWriter.ToInt24(-0.5f));
        Assert.Equal(1.0f, WavWriter.FromInt24(8388607));

        var ms = new MemoryStream();
        using (var writer = new WavWriter(ms, leaveOpen: true)) writer.Write(new[] { 1f, -1f, 0.25f, -0.25f });
        Assert.Equal(new[] { 8388607, -8388607, WavWriter.ToInt24(0.25f), WavWriter.ToInt24(-0.25f) }, WavFile.Parse(ms.ToArray()).Samples);
    }

    [Fact]
    public void Half_a_frame_is_refused_and_a_disposed_writer_closes_its_stream()
    {
        var ms = new MemoryStream();
        var writer = new WavWriter(ms);
        Assert.Throws<ArgumentException>(() => writer.Write(new float[3]));
        writer.Dispose();
        writer.Dispose();
        Assert.False(ms.CanWrite);
        Assert.Throws<ObjectDisposedException>(() => writer.Write(new float[2]));
    }

    [Fact]
    public void A_stream_that_cannot_seek_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new WavWriter(new NoSeekStream()));
    }

    private sealed class NoSeekStream : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { }
    }
}
