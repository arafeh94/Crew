using System.Net.WebSockets;
using System.Threading.Channels;
using Crew.Core.Settings;

namespace Crew.Core.Tests.Fakes;

/// <summary>Secrets in memory.</summary>
public sealed class FakeSecrets : ISecretStore
{
    public Dictionary<string, string> Values { get; } = [];
    public string? Get(string resource) => Values.GetValueOrDefault(resource);
    public void Set(string resource, string value) => Values[resource] = value;
    public void Remove(string resource) => Values.Remove(resource);
}

/// <summary>Two WebSockets joined in memory (no network): what one sends, the other reads.</summary>
public static class FakeSockets
{
    public static (WebSocket Client, WebSocket Server) Pair()
    {
        var toServer = Channel.CreateUnbounded<byte[]>();
        var toClient = Channel.CreateUnbounded<byte[]>();
        var client = WebSocket.CreateFromStream(new PipeStream(toClient, toServer), new WebSocketCreationOptions { IsServer = false, KeepAliveInterval = TimeSpan.Zero });
        var server = WebSocket.CreateFromStream(new PipeStream(toServer, toClient), new WebSocketCreationOptions { IsServer = true, KeepAliveInterval = TimeSpan.Zero });
        return (client, server);
    }

    /// <summary>One end of the pipe: reads what the other end wrote.</summary>
    private sealed class PipeStream(Channel<byte[]> input, Channel<byte[]> output) : Stream
    {
        private byte[]? _current;
        private int _offset;
        private readonly CancellationTokenSource _closed = new();

        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            // Disposing the stream (an aborted socket) ends a waiting read, as closing a network stream does.
            using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, _closed.Token);
            while (_current is null || _offset >= _current.Length)
            {
                try { if (!await input.Reader.WaitToReadAsync(either.Token)) return 0; }
                catch (OperationCanceledException) when (_closed.IsCancellationRequested) { return 0; }
                if (input.Reader.TryRead(out _current)) _offset = 0;
            }
            var n = Math.Min(buffer.Length, _current.Length - _offset);
            _current.AsMemory(_offset, n).CopyTo(buffer);
            _offset += n;
            return n;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        {
            output.Writer.TryWrite(buffer.ToArray());
            return ValueTask.CompletedTask;
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) => WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override void Write(byte[] buffer, int offset, int count) => output.Writer.TryWrite(buffer.AsSpan(offset, count).ToArray());
        public override void Flush() { }
        public override Task FlushAsync(CancellationToken ct) => Task.CompletedTask;
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            _closed.Cancel();
            output.Writer.TryComplete();
            base.Dispose(disposing);
        }
    }
}
