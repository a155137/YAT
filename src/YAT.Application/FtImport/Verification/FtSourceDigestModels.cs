using System.Security.Cryptography;

namespace YAT.Application.FtImport.Verification;

/// <summary>
/// Defines the exact byte stream covered by a streaming SHA-256 source digest.
/// </summary>
public enum FtSourceDigestScope
{
    /// <summary>
    /// Complete original byte stream of a plain-text datalog file, hashed before BOM stripping,
    /// text decoding, or newline normalization.
    /// </summary>
    PlainTextRawBytes = 0,

    /// <summary>
    /// Complete decompressed byte stream of the single selected datalog entry inside a ZIP archive,
    /// hashed before BOM stripping, text decoding, or newline normalization.
    /// Does not hash outer ZIP container metadata or unrelated archive headers.
    /// </summary>
    ZipEntryDecompressedBytes = 1
}

/// <summary>
/// Immutable streaming SHA-256 digest captured while reading a source datalog stream.
/// Partial digests (<see cref="IsComplete"/> == false) must never be treated as complete integrity evidence.
/// </summary>
public sealed record FtSourceDigest(
    FtSourceDigestScope Scope,
    string? ArchiveEntryName,
    string Sha256Hex,
    long ByteCount,
    bool IsComplete);

/// <summary>
/// Read-only pass-through stream wrapper that computes a streaming SHA-256 digest over all raw bytes
/// read from the underlying stream without an extra file pass or unbounded buffering.
/// </summary>
public sealed class StreamingSha256Stream : Stream
{
    private readonly Stream _inner;
    private readonly bool _leaveOpen;
    private readonly IncrementalHash _hash;
    private long _byteCount;
    private bool _reachedEof;
    private bool _finalized;
    private string? _cachedHex;
    private long _cachedByteCount;
    private bool _cachedReachedEof;
    private bool _disposed;

    public StreamingSha256Stream(Stream inner, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
        _leaveOpen = leaveOpen;
        _hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    }

    public long ByteCount => _byteCount;

    public bool ReachedEof => _reachedEof;

    public override bool CanRead => _inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => _byteCount;
        set => throw new NotSupportedException();
    }

    public override void Flush() => _inner.Flush();

    public override int Read(byte[] buffer, int offset, int count)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateBufferArguments(buffer, offset, count);
        if (_finalized)
        {
            throw new InvalidOperationException("Cannot read from StreamingSha256Stream after the digest has been finalized.");
        }

        if (count == 0)
        {
            return 0;
        }

        var bytesRead = _inner.Read(buffer, offset, count);
        if (bytesRead == 0)
        {
            _reachedEof = true;
            return 0;
        }

        _hash.AppendData(buffer, offset, bytesRead);
        _byteCount += bytesRead;
        return bytesRead;
    }

    public override int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finalized)
        {
            throw new InvalidOperationException("Cannot read from StreamingSha256Stream after the digest has been finalized.");
        }

        if (buffer.IsEmpty)
        {
            return 0;
        }

        var bytesRead = _inner.Read(buffer);
        if (bytesRead == 0)
        {
            _reachedEof = true;
            return 0;
        }

        _hash.AppendData(buffer[..bytesRead]);
        _byteCount += bytesRead;
        return bytesRead;
    }

    public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateBufferArguments(buffer, offset, count);
        if (_finalized)
        {
            throw new InvalidOperationException("Cannot read from StreamingSha256Stream after the digest has been finalized.");
        }

        if (count == 0)
        {
            return 0;
        }

        var bytesRead = await _inner.ReadAsync(buffer.AsMemory(offset, count), cancellationToken).ConfigureAwait(false);
        if (bytesRead == 0)
        {
            _reachedEof = true;
            return 0;
        }

        _hash.AppendData(buffer, offset, bytesRead);
        _byteCount += bytesRead;
        return bytesRead;
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_finalized)
        {
            throw new InvalidOperationException("Cannot read from StreamingSha256Stream after the digest has been finalized.");
        }

        if (buffer.IsEmpty)
        {
            return 0;
        }

        var bytesRead = await _inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (bytesRead == 0)
        {
            _reachedEof = true;
            return 0;
        }

        _hash.AppendData(buffer.Span[..bytesRead]);
        _byteCount += bytesRead;
        return bytesRead;
    }

    /// <summary>
    /// Drains any unread trailing bytes from the underlying stream until EOF so the digest covers
    /// the complete stream (for example, when a reader stops right before trailing EOF detection).
    /// </summary>
    public void DrainToEof(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_reachedEof || _finalized)
        {
            return;
        }

        var buffer = new byte[16 * 1024];
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var read = Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Finalizes and returns the digest snapshot. Can be called once after reading completes or aborts.
    /// </summary>
    public FtSourceDigest CompleteDigest(FtSourceDigestScope scope, string? archiveEntryName)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_finalized)
        {
            var hashBytes = _hash.GetHashAndReset();
            _cachedHex = Convert.ToHexStringLower(hashBytes);
            _cachedByteCount = _byteCount;
            _cachedReachedEof = _reachedEof;
            _finalized = true;
        }

        return new FtSourceDigest(
            Scope: scope,
            ArchiveEntryName: archiveEntryName,
            Sha256Hex: _cachedHex!,
            ByteCount: _cachedByteCount,
            IsComplete: _cachedReachedEof);
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (!_disposed)
        {
            _disposed = true;
            if (disposing)
            {
                _hash.Dispose();
                if (!_leaveOpen)
                {
                    _inner.Dispose();
                }
            }
        }

        base.Dispose(disposing);
    }
}
