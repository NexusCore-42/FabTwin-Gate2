using System.Buffers;
using System.Diagnostics;
using System.Text.Json;
using FabTwin.Contracts;

namespace FabTwin.Persistence;

public sealed record JournalEntry(CommitRecord Record, JournalPosition Position);

public sealed record JournalReadResult(
    RunManifest Manifest,
    IReadOnlyList<JournalEntry> Entries,
    JournalPosition ManifestPosition,
    bool HasIncompleteTail)
{
    public JournalPosition Position => Entries.Count == 0 ? ManifestPosition : Entries[^1].Position;
}

/// <summary>Single-writer, hash-chained local commit journal. Only LF-terminated rows are records.</summary>
public sealed class JsonlJournal : ICommitJournal, IDisposable
{
    private readonly FileStream _stream;
    private bool _failed;
    private bool _disposed;

    private JsonlJournal(FileStream stream, RunManifest manifest, JournalPosition position)
    {
        _stream = stream;
        Manifest = manifest;
        Position = position;
    }

    public RunManifest Manifest { get; }
    public JournalPosition Position { get; private set; }
    public TimeSpan EncodeElapsed { get; private set; }
    public TimeSpan WriteElapsed { get; private set; }
    public TimeSpan FlushElapsed { get; private set; }

    public static JsonlJournal Create(string path, RunManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            var (bytes, hash) = EncodeFrame(new FramePayload("manifest", null, manifest, null));
            WriteBytes(stream, bytes);
            stream.Flush(flushToDisk: true);
            return new JsonlJournal(stream, manifest, new JournalPosition(0, hash));
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public static JsonlJournal OpenForAppend(string path, JournalPosition? expectedPosition = null, bool rejectIncompleteTail = false)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        try
        {
            // Inspect through the writer's own handle so another writer cannot change the validated prefix.
            var scan = Scan(stream, entries: null);
            if (expectedPosition is not null && expectedPosition != scan.Position)
            {
                throw new InvalidOperationException("The journal no longer matches the validated commit prefix.");
            }

            if (scan.HasIncompleteTail)
            {
                if (rejectIncompleteTail)
                    throw new InvalidDataException("Cannot append to an incomplete journal.");
                stream.SetLength(scan.ValidLength);
                stream.Flush(flushToDisk: true);
            }

            stream.Position = scan.ValidLength;
            return new JsonlJournal(stream, scan.Manifest, scan.Position);
        }
        catch
        {
            stream.Dispose();
            throw;
        }
    }

    public static JournalReadResult Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var entries = new List<JournalEntry>();
        var scan = Scan(stream, entries);
        return new JournalReadResult(scan.Manifest, entries.AsReadOnly(), scan.ManifestPosition, scan.HasIncompleteTail);
    }

    public JournalPosition Append(CommitRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_failed)
        {
            throw new InvalidOperationException("The previous journal write was not confirmed. Reopen the file to recover its valid prefix.");
        }

        if (record.CommitSequence != checked(Position.CommitSequence + 1))
        {
            throw new InvalidOperationException("A commit must follow the last journal sequence.");
        }

        var start = Stopwatch.GetTimestamp();
        var (bytes, hash) = EncodeFrame(new FramePayload("commit", Position.Hash, null, record));
        EncodeElapsed += Stopwatch.GetElapsedTime(start);
        // Once a write is attempted, an I/O failure leaves the on-disk boundary uncertain.
        _failed = true;
        start = Stopwatch.GetTimestamp();
        WriteBytes(_stream, bytes);
        WriteElapsed += Stopwatch.GetElapsedTime(start);
        start = Stopwatch.GetTimestamp();
        _stream.Flush(flushToDisk: true);
        FlushElapsed += Stopwatch.GetElapsedTime(start);
        Position = new JournalPosition(record.CommitSequence, hash);
        _failed = false;
        return Position;
    }

    public void Dispose()
    {
        if (!_disposed)
        {
            _disposed = true;
            _stream.Dispose();
        }
    }

    private static (byte[] Bytes, string Hash) EncodeFrame(FramePayload payload)
    {
        string hash = CanonicalJson.Hash(payload);
        return (CanonicalJson.Serialize(new Frame(payload, hash)), hash);
    }

    private static void WriteBytes(FileStream stream, ReadOnlySpan<byte> data)
    {
        stream.Write(data);
        stream.WriteByte((byte)'\n');
    }

    private static ScanResult Scan(FileStream stream, List<JournalEntry>? entries)
    {
        RunManifest? manifest = null;
        JournalPosition? manifestPosition = null;
        JournalPosition? position = null;
        long validLength = 0;
        long lineNumber = 0;
        var pending = new ArrayBufferWriter<byte>();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        try
        {
            int bytesRead;
            while ((bytesRead = stream.Read(buffer.AsSpan())) != 0)
            {
                ReadOnlySpan<byte> block = buffer.AsSpan(0, bytesRead);
                int start = 0;
                while (start < block.Length)
                {
                    int delimiter = block[start..].IndexOf((byte)'\n');
                    if (delimiter < 0)
                    {
                        pending.Write(block[start..]);
                        break;
                    }

                    var chunk = block.Slice(start, delimiter);
                    int frameLength = checked(pending.WrittenCount + chunk.Length);
                    ReadOnlySpan<byte> line;
                    if (pending.WrittenCount == 0)
                    {
                        line = chunk;
                    }
                    else
                    {
                        pending.Write(chunk);
                        line = pending.WrittenSpan;
                    }

                    lineNumber++;
                    var frame = DecodeFrame(line, lineNumber);
                    var payload = frame.Payload;
                    if (position is null)
                    {
                        if (payload.Kind != "manifest" || payload.PreviousHash is not null ||
                            payload.Manifest is null || payload.Record is not null)
                        {
                            throw InvalidRow(lineNumber, "The first record must be a manifest.");
                        }

                        manifest = payload.Manifest;
                        position = manifestPosition = new JournalPosition(0, frame.Hash);
                    }
                    else
                    {
                        if (payload.Kind != "commit" || payload.Manifest is not null ||
                            payload.Record is null || payload.PreviousHash != position.Hash ||
                            payload.Record.CommitSequence != checked(position.CommitSequence + 1))
                        {
                            throw InvalidRow(lineNumber, "The commit sequence or preceding hash is invalid.");
                        }

                        position = new JournalPosition(payload.Record.CommitSequence, frame.Hash);
                        entries?.Add(new JournalEntry(payload.Record, position));
                    }

                    validLength = checked(validLength + frameLength + 1);
                    pending.Clear();
                    start += delimiter + 1;
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        if (manifest is null || manifestPosition is null || position is null)
        {
            throw new InvalidDataException("The journal has no complete manifest.");
        }

        return new ScanResult(manifest, manifestPosition, position, validLength, pending.WrittenCount > 0);
    }

    private static Frame DecodeFrame(ReadOnlySpan<byte> line, long lineNumber)
    {
        try
        {
            var frame = CanonicalJson.Deserialize<Frame>(line);
            if (frame is null || frame.Payload is null ||
                frame.Hash != CanonicalJson.Hash(frame.Payload) ||
                !line.SequenceEqual(CanonicalJson.Serialize(frame)))
            {
                throw InvalidRow(lineNumber, "The record is not canonical or its hash is invalid.");
            }

            return frame;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException
                                   or FormatException or OverflowException)
        {
            throw InvalidRow(lineNumber, "The record does not match the journal JSON format.", ex);
        }
    }

    private static InvalidDataException InvalidRow(long lineNumber, string message, Exception? inner = null) =>
        new($"Journal line {lineNumber}: {message}", inner);

    private sealed record Frame(FramePayload Payload, string Hash);

    private sealed record FramePayload(string Kind, string? PreviousHash, RunManifest? Manifest, CommitRecord? Record);

    private sealed record ScanResult(
        RunManifest Manifest,
        JournalPosition ManifestPosition,
        JournalPosition Position,
        long ValidLength,
        bool HasIncompleteTail);
}
