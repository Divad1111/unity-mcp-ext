using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json;

namespace PerformanceMCP.Editor.NetworkLogs
{
    /// <summary>固定来源成员，仅保留不可变记录的引用；原始字节在后续步骤中按需复制。</summary>
    public sealed class NetLogSourceSnapshot
    {
        public readonly string SourceId;
        public readonly int Count;
        public readonly long Bytes;
        readonly Func<int, NetLogRecord> read;
        readonly Func<int, long> idAt;
        readonly Func<int, HashSet<string>, NetLogRecord> requestAt;
        public NetLogSourceSnapshot(string sourceId, int count, long bytes, Func<int, NetLogRecord> read,
            Func<int, long> idAt, Func<int, HashSet<string>, NetLogRecord> requestAt)
        { SourceId = sourceId; Count = count; Bytes = bytes; this.read = read; this.idAt = idAt; this.requestAt = requestAt; }
        public NetLogRecord Read(int index) => read(index);
        public static string RequestKey(NetLogRecord record) => record.Connection + ":" + record.UserData;

        public NetLogSnapshot CopyDetails(HashSet<long> ids, long maxBytes)
        {
            var selected = new List<NetLogRecord>();
            var keys = new HashSet<string>();
            long bytes = 0;
            for (int i = 0; i < Count; i++)
            {
                if (!ids.Contains(idAt(i))) continue;
                var record = Read(i);
                bytes += (record.Raw?.LongLength ?? 0) + 256;
                if (bytes > maxBytes) throw new PerfException("LIMIT_EXCEEDED", "Selected detail records exceed snapshot budget");
                var copy = record.CopyMetadata();
                copy.Raw = (byte[])(record.Raw ?? Array.Empty<byte>()).Clone();
                selected.Add(copy);
                if (record.Cmd == "r_ok" && record.UserData != 0) keys.Add(RequestKey(record));
            }
            var snapshot = new NetLogSnapshot(SourceId, selected);
            if (keys.Count > 0)
                for (int i = 0; i < Count; i++)
                {
                    // 回复关联只读取请求的元数据；已选记录在快照构造时已加入索引。
                    if (ids.Contains(idAt(i))) continue;
                    var request = requestAt(i, keys);
                    if (request != null) snapshot.AddRequest(request);
                }
            return snapshot;
        }
    }

    /// <summary>按固定大小的字节块复制快照，使大消息也能在更新回调之间让出执行。</summary>
    public sealed class NetLogSnapshotBuilder
    {
        public const int ChunkBytes = 64 * 1024;
        public readonly NetLogSourceSnapshot Source;
        public readonly NetLogSnapshot Snapshot;
        NetLogRecord pending;
        byte[] original;
        int offset;
        public int CopiedRecords => Snapshot.Records.Count;
        public long CopiedBytes { get; private set; }
        public bool Complete => CopiedRecords == Source.Count;
        public NetLogSnapshotBuilder(NetLogSourceSnapshot source)
        { Source = source; Snapshot = new NetLogSnapshot(source.SourceId, new List<NetLogRecord>()); }
        public void Step()
        {
            if (Complete) return;
            if (pending == null)
            {
                var record = Source.Read(CopiedRecords);
                original = record.Raw ?? Array.Empty<byte>();
                pending = record.CopyMetadata();
                pending.Raw = original.Length == 0 ? Array.Empty<byte>() : new byte[original.Length];
                offset = 0;
            }
            int count = Math.Min(ChunkBytes, original.Length - offset);
            if (count > 0) Buffer.BlockCopy(original, offset, pending.Raw, offset, count);
            offset += count; CopiedBytes += count;
            if (offset == original.Length)
            {
                Snapshot.Append(pending);
                pending = null; original = null;
            }
        }
    }

    public sealed class NetLogSnapshot
    {
        public readonly List<NetLogRecord> Records;
        public readonly string SourceId;
        readonly Dictionary<string, List<NetLogRecord>> requests = new Dictionary<string, List<NetLogRecord>>();
        public long Bytes { get; private set; }
        static string Key(NetLogRecord record) => record.Connection + ":" + record.UserData;
        public NetLogSnapshot(string sourceId, List<NetLogRecord> records)
        {
            SourceId = sourceId; Records = records;
            Bytes = records.Sum(x => (long)(x.Raw?.Length ?? 0) + 256);
            foreach (var record in records) AddRequest(record);
        }
        public void Append(NetLogRecord record)
        {
            Records.Add(record); Bytes += (record.Raw?.LongLength ?? 0) + 256;
            AddRequest(record);
        }
        public void AddRequest(NetLogRecord record)
        {
            if (record.Direction != "send" || record.UserData == 0) return;
            if (!requests.TryGetValue(Key(record), out var list)) requests[Key(record)] = list = new List<NetLogRecord>();
            list.Add(record);
        }
        public string RequestCmd(NetLogRecord record, out string failure)
        {
            failure = null;
            if (record.Cmd != "r_ok") return null;
            if (record.UserData == 0 || !requests.TryGetValue(Key(record), out var list))
            { failure = "REQUEST_CONTEXT_MISSING"; return null; }
            var candidates = list.Where(x => x.Timestamp <= record.Timestamp).Take(2).ToArray();
            if (candidates.Length != 1)
            { failure = candidates.Length == 0 ? "REQUEST_CONTEXT_MISSING" : "REQUEST_CONTEXT_AMBIGUOUS"; return null; }
            return candidates[0].Cmd;
        }
    }

    // 仅缓存成功解析的结果，容量限制独立于原始查询快照；失败或未就绪的记录
    // 会在后续查询中重试。编辑器切换播放状态时，由查询服务清除此缓存。
    public sealed class NetLogDecoder
    {
        sealed class Entry { public NetLogDecoded Value; public long Bytes; }
        readonly INetLogSource source;
        readonly Dictionary<string, Entry> cache = new Dictionary<string, Entry>();
        readonly Queue<string> order = new Queue<string>();
        long bytes;
        string version;
        public NetLogDecoder(INetLogSource source) { this.source = source; }
        public void Clear() { cache.Clear(); order.Clear(); bytes = 0; }
        public NetLogDecoded Decode(NetLogSnapshot snapshot, NetLogRecord record, bool refresh)
        {
            var current = source.ContextVersion;
            if (current != version) { Clear(); version = current; }
            var request = snapshot.RequestCmd(record, out var failure);
            // 快照中的字节保持不变，同一记录重复读取时复用哈希。
            if (record.RawHash == null)
                using (var sha = SHA256.Create()) record.RawHash = Convert.ToBase64String(sha.ComputeHash(record.Raw ?? Array.Empty<byte>()));
            string rawHash = record.RawHash;
            string key = snapshot.SourceId + "|" + record.Metadata().ToString(Formatting.None) + "|" + rawHash + "|" + request + "|" + failure;
            if (refresh && cache.TryGetValue(key, out var stale))
            {
                bytes -= stale.Bytes;
                cache.Remove(key);
                // 删除缓存后，队列可能仍保留旧键，后续清理时会检查该键是否仍在缓存中。
            }
            if (cache.TryGetValue(key, out var hit)) return hit.Value;
            NetLogDecoded decoded;
            try { decoded = source.Decode(record, request, failure); }
            catch (Exception e) { decoded = NetLogDecoded.Unavailable("PARSER_EXCEPTION:" + e.GetType().Name); }
            if (decoded == null) return NetLogDecoded.Unavailable("EMPTY_PARSER_RESULT");
            long size = decoded.Content == null ? 0 : Encoding.UTF8.GetByteCount(decoded.Content.ToString(Formatting.None));
            // 除序列化字节外，同时估算 JSON 对象树和字符串占用。
            size = size * 4 + key.Length * 2 + 256;
            if (decoded.Complete && size <= 16 * 1024 * 1024)
            {
                if (order.Count >= 4096)
                {
                    // 刷新会留下无效队列项；重建队列，并同时限制条目数量和字节占用。
                    order.Clear();
                    foreach (var existing in cache.Keys) order.Enqueue(existing);
                    while (cache.Count >= 4096 && order.Count > 0)
                    {
                        var oldest = order.Dequeue();
                        if (cache.TryGetValue(oldest, out var entry)) { bytes -= entry.Bytes; cache.Remove(oldest); }
                    }
                }
                while (bytes + size > 32 * 1024 * 1024 && order.Count > 0)
                {
                    var old = order.Dequeue();
                    if (cache.TryGetValue(old, out var entry)) { bytes -= entry.Bytes; cache.Remove(old); }
                }
                cache[key] = new Entry { Value = decoded, Bytes = size };
                order.Enqueue(key); bytes += size;
            }
            return decoded;
        }
    }
}
