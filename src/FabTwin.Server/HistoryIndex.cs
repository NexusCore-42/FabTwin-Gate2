using System.Security.Cryptography;
using System.Text.Json;
using FabTwin.Cli;
using FabTwin.Contracts;
using FabTwin.Persistence;

namespace FabTwin.Server;

// Session-private, disposable read model. Only the sequentially verified prefix can populate it.
internal sealed class HistoryIndex : IDisposable
{
    internal const int Interval = 128;
    private readonly object sync = new();
    private readonly List<Row> rows = [];
    private readonly Dictionary<long,Blob> anchors = [];
    private readonly record struct Blob(long Start, int Size, byte[] Digest);
    private readonly record struct Row(long End, long Time, long Version, Blob Metrics, int EventCount);
    private FileStream? store;
    public long CacheBytes { get { lock (sync) return store?.Length ?? 0; } }
    private byte[]? digest;
    private bool disposed;
    private string? identity;
    private long length;

    private static FileStream Open(string path) => new(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite);
    private static byte[] Hash(FileStream input, long size, List<long>? offsets = null)
    {
        input.Position = 0;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] block = new byte[131072];
        while (size > 0)
        {
            var count = (int)Math.Min(block.Length,size);
            input.ReadExactly(block.AsSpan(0,count));
            hash.AppendData(block,0,count);
            if (offsets != null)
                for (var i=0;i<count;i++) if (block[i]==10) offsets.Add(input.Position-count+i+1);
            size -= count;
        }
        return hash.GetHashAndReset();
    }

    private Blob Write(byte[] bytes)
    {
        var start = store!.Position;
        store.Write(bytes);
        return new(start,bytes.Length,SHA256.HashData(bytes));
    }

    private byte[] Read(Blob b)
    {
        store!.Position = b.Start;
        var data = new byte[b.Size];
        store.ReadExactly(data);
        if (!SHA256.HashData(data).AsSpan().SequenceEqual(b.Digest))
            throw new InvalidDataException("History cache checksum mismatch.");
        return data;
    }

    private void Reset()
    {
        rows.Clear();
        anchors.Clear();
        digest = null;
        store?.Dispose();
        store = null;
    }

    private void Build(string path, string scenario, long end, FileStream source)
    {
        Reset();
        var offsets = new List<long>();
        var size = source.Length;
        var fingerprint = Hash(source,size,offsets);
        var journal = JsonlJournal.Read(path);
        if (journal.Manifest.ScenarioHash != scenario || journal.Manifest.ModelVersion!="gate3b-production-v1" ||
            offsets.Count <= end || journal.Entries.Count < end || offsets[(int)end]>size)
            throw new InvalidDataException("History does not match the requested run.");
        length = offsets[(int)end];
        identity = path;
        store = new FileStream(Path.Combine(Path.GetDirectoryName(path)!, "history-"+Guid.NewGuid().ToString("N")+".tmp"),
            FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,FileOptions.DeleteOnClose);
        var e = new Evidence();
        rows.Add(new(offsets[0],0,0,default,0));
        var count = 0;
        ProductionSessions.ReadRange(null,journal.Entries.Take((int)end).Select(x=>x.Record),(record,state)=>
        {
            e.Observe(record,state);
            if (!e.Audit.Passed) throw new InvalidDataException($"History invariant violation at {record.CommitSequence}.");
            count += record.Facts.Length;
            e.Events.Clear();
            var metrics = Write(CanonicalJson.Serialize(new { metrics=e.Audit.DomainMetrics(),e.PickPoints,e.FaultCommits }));
            rows.Add(new(offsets[rows.Count],record.Now.Microseconds,record.StateVersion,metrics,count));
        },n=>n%Interval==0, cp=>anchors.Add(cp.CommitSequence,Write(CanonicalJson.Serialize(cp))));
        store.Flush();
        if (!Hash(source,size).AsSpan().SequenceEqual(fingerprint))
            throw new InvalidDataException("Journal changed during history construction.");
        digest = size == length ? fingerprint : Hash(source,length);
    }

    public (SimulationCheckpoint Clock, JsonElement Meta, int EventCount, long Offset, int Replayed) Query(
        string path,string scenario,long current,long target)
    {
        lock(sync)
        {
            ObjectDisposedException.ThrowIf(disposed,this);
            try
            {
                using var input = Open(path);
                if (target < 1 || target > current) throw new ArgumentOutOfRangeException(nameof(target));
                if (digest == null || identity != path || target >= rows.Count) Build(path,scenario,current,input);
                // Pin the exact verified bytes even if another commit is appended.
                var at = (int)target;
                var start = at-at%Interval;
                var row = rows[at];
                var snapshot = start==0 ? SimulationCheckpoint.Empty() :
                    CanonicalJson.Deserialize<SimulationCheckpoint>(Read(anchors[start]));
                var records = new List<CommitRecord>();
                input.Position = rows[start].End;
                for (int i=start+1;i<=at;i++)
                {
                    var bytes = new byte[checked((int)(rows[i].End-rows[i-1].End))];
                    input.ReadExactly(bytes);
                    using var doc = JsonDocument.Parse(bytes);
                    records.Add(CanonicalJson.Deserialize<CommitRecord>(doc.RootElement.GetProperty("payload").GetProperty("record")));
                }
                if (!Hash(input,length).AsSpan().SequenceEqual(digest))
                    throw new InvalidDataException("History source changed. Refresh to revalidate.");
                var c = records.Count == 0 ? snapshot : ProductionSessions.ReadRange(snapshot,records);
                if (c.CommitSequence != target || c.StateVersion != row.Version || c.Now.Microseconds != row.Time)
                    throw new InvalidDataException("History coordinate mismatch.");
                return (c,JsonSerializer.Deserialize<JsonElement>(Read(row.Metrics)),row.EventCount,row.End,records.Count);
            }
            catch { Reset(); throw; }
        }
    }

    public void Dispose()
    {
        lock(sync){ disposed=true; Reset(); }
    }
}
