using System.Collections.Concurrent;
using StemSplitter.Core.Platform;

namespace StemSplitter.Core.Tests;

internal sealed class FakeToolLocator : IToolLocator
{
    public ToolLocation FFmpeg { get; init; } = new("ffmpeg", "/fake/bin/ffmpeg", Capability.Yes);
    public ToolLocation FFprobe { get; init; } = new("ffprobe", "/fake/bin/ffprobe", Capability.Yes);

    public ToolLocation Locate(string toolName) => toolName == "ffprobe" ? FFprobe : FFmpeg;

    public static FakeToolLocator Missing(string reason) => new()
    {
        FFmpeg = new ToolLocation("ffmpeg", null, Capability.No(reason)),
        FFprobe = new ToolLocation("ffprobe", null, Capability.No(reason)),
    };
}

/// <summary>A scripted ffmpeg and ffprobe: records what it was asked to run and answers from a script.</summary>
internal sealed class FakeFfmpegRunner : IProcessRunner
{
    public ProcessResult Probe { get; set; } = new(0, "2\n", "");
    public ProcessResult Diagnostic { get; set; } = new(1, "", "");
    public byte[] Output { get; set; } = Array.Empty<byte>();
    public string[] ErrorLines { get; set; } = Array.Empty<string>();
    public int ExitCode { get; set; }
    public int ReadSize { get; set; } = 4096;

    public ConcurrentQueue<ProcessSpec> Runs { get; } = new();
    public ConcurrentQueue<ProcessSpec> Starts { get; } = new();
    public MemoryStream Stdin { get; } = new();

    public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken ct = default)
    {
        Runs.Enqueue(spec);
        if (Path.GetFileName(spec.FileName).StartsWith("ffprobe", StringComparison.Ordinal)) return Task.FromResult(Probe);
        return Task.FromResult(Diagnostic);
    }

    public IRunningProcess Start(ProcessSpec spec)
    {
        Starts.Enqueue(spec);
        // an encoder run "writes" its output file, as the real one does
        if (spec.Arguments.Contains("libmp3lame") && ExitCode == 0) File.WriteAllBytes(spec.Arguments[^1], new byte[] { 1, 2, 3 });
        return new Running(this);
    }

    private sealed class Running : IRunningProcess
    {
        private readonly FakeFfmpegRunner _owner;
        private Action<string>? _handlers;

        public Running(FakeFfmpegRunner owner) => _owner = owner;

        public Stream StandardInput => new NonClosingStream(_owner.Stdin);
        public Stream StandardOutput => new ChoppedStream(_owner.Output, _owner.ReadSize);

        public event Action<string> ErrorLine
        {
            add
            {
                _handlers += value;
                foreach (var line in _owner.ErrorLines) value(line);
            }
            remove => _handlers -= value;
        }

        public bool HasExited => true;
        public Task<int> WaitForExitAsync(CancellationToken ct = default) => Task.FromResult(_owner.ExitCode);
        public void Kill() { }
        public void Dispose() { }
    }

    /// <summary>Hands out the bytes in awkward slices so partial frames straddle reads.</summary>
    private sealed class ChoppedStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _slice;
        private int _at;

        public ChoppedStream(byte[] data, int slice)
        {
            _data = data;
            _slice = slice;
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            int n = Math.Min(Math.Min(count, _slice), _data.Length - _at);
            Array.Copy(_data, _at, buffer, offset, n);
            _at += n;
            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class NonClosingStream : Stream
    {
        private readonly Stream _inner;

        public NonClosingStream(Stream inner) => _inner = inner;

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => _inner.Write(buffer, offset, count);
        protected override void Dispose(bool disposing) { /* the test reads what was written afterwards */ }
    }
}
