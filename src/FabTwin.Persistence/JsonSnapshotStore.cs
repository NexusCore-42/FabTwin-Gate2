using System.Security.Cryptography;
using System.Text.Json;
using FabTwin.Contracts;

namespace FabTwin.Persistence;

/// <summary>Persists a checkpoint with a content hash and its exact journal position.</summary>
public sealed class JsonSnapshotStore : ISnapshotStore
{
    private readonly string _path;

    public JsonSnapshotStore(string path)
    {
        _path = Path.GetFullPath(path);
    }

    public void Save(SimulationCheckpoint checkpoint, JournalPosition position) =>
        Write(checkpoint, position, overwrite: true);

    public void SaveNew(SimulationCheckpoint checkpoint, JournalPosition position) =>
        Write(checkpoint, position, overwrite: false);

    public void SaveNew(SimulationCheckpoint checkpoint, JournalPosition position, JsonElement experimentState) =>
        Write(checkpoint, position, overwrite: false, experimentState);

    private void Write(SimulationCheckpoint checkpoint, JournalPosition position, bool overwrite, JsonElement? experimentState = null)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(position);
        if (!Matches(checkpoint, position))
        {
            throw new ArgumentException("The checkpoint and journal position must identify the same commit.", nameof(position));
        }

        var payload = new SnapshotPayload(1, new StoredSnapshot(checkpoint, position) { ExperimentState = experimentState });
        byte[] bytes = CanonicalJson.Serialize(new SnapshotFrame(payload, CanonicalJson.Hash(payload)));
        string stagingPath = Path.Combine(Path.GetDirectoryName(_path)!, $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");
        bool stagingExists = false;
        try
        {
            using (var stream = new FileStream(stagingPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                stagingExists = true;
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
                stream.Position = 0;
                if (!SHA256.HashData(stream).AsSpan().SequenceEqual(SHA256.HashData(bytes)))
                {
                    throw new IOException("The staged snapshot does not match the bytes written.");
                }
            }

            File.Move(stagingPath, _path, overwrite);
            stagingExists = false;
        }
        finally
        {
            if (stagingExists)
            {
                TryRemoveStagingFile(stagingPath);
            }
        }
    }

    public StoredSnapshot Load()
    {
        byte[] bytes = File.ReadAllBytes(_path);
        try
        {
            var frame = CanonicalJson.Deserialize<SnapshotFrame>(bytes);
            if (frame is null || frame.Payload is not { SchemaVersion: 1, Snapshot: { } snapshot } ||
                snapshot.Checkpoint is null || snapshot.Position is null ||
                !Matches(snapshot.Checkpoint, snapshot.Position) ||
                frame.Hash != CanonicalJson.Hash(frame.Payload) ||
                !bytes.AsSpan().SequenceEqual(CanonicalJson.Serialize(frame)))
            {
                throw new InvalidDataException("The snapshot format, checkpoint position or content hash is invalid.");
            }

            return snapshot;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException
                                   or FormatException or OverflowException)
        {
            throw new InvalidDataException("The snapshot does not match the checkpoint JSON format.", ex);
        }
    }

    private static bool Matches(SimulationCheckpoint checkpoint, JournalPosition position) =>
        position.CommitSequence >= 0 &&
        position.CommitSequence == checkpoint.CommitSequence &&
        position.Hash is { Length: 64 } hash &&
        hash.All(static digit => digit is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static void TryRemoveStagingFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // Preserve the original write or replacement error.
        }
        catch (UnauthorizedAccessException)
        {
            // Preserve the original write or replacement error.
        }
    }

    private sealed record SnapshotPayload(int SchemaVersion, StoredSnapshot Snapshot);

    private sealed record SnapshotFrame(SnapshotPayload Payload, string Hash);
}
