using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Newtonsoft.Json;

namespace PerformanceMCP.Editor
{
    [Serializable]
    public sealed class FrameIndexEntry
    {
        public int frameIndex;
        public long frameOffset, unityOffset, luaOffset;
        public List<long> luaIds = new List<long>();
    }

    [Serializable]
    public sealed class FrameMapping
    {
        public int frameIndex;
        public long? luaFrameId;
        public string confidence;
        public double? residualMs;
        public string residualReason;
    }

    public sealed class CaptureStore
    {
        public readonly string Root, InstanceId;
        readonly Dictionary<string, List<FrameIndexEntry>> indices = new Dictionary<string, List<FrameIndexEntry>>();
        readonly Dictionary<string, FrameData> cache = new Dictionary<string, FrameData>();
        readonly Dictionary<string, Dictionary<int, FrameMapping>> mappings = new Dictionary<string, Dictionary<int, FrameMapping>>();
        public CaptureStore(string projectPath)
        {
            Root = Path.GetFullPath(Path.Combine(projectPath, "Library/PerformanceMCP"));
            InstanceId = PerfJson.Hash(Path.GetFullPath(projectPath).TrimEnd('\\', '/').Replace('\\', '/').ToLowerInvariant()).Substring(0, 24);
            Directory.CreateDirectory(Path.Combine(Root, "Captures"));
            Directory.CreateDirectory(Path.Combine(Root, "Exports"));
            Directory.CreateDirectory(Path.Combine(Root, "Imports"));
        }
        public static void AtomicWrite(string path, object value)
        {
            string full = Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full));
            string temp = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, PerfJson.Serialize(value), new UTF8Encoding(false));
                AtomicReplace(temp, full);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        [DllImport("kernel32.dll", EntryPoint = "MoveFileExW", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string existing, string destination, uint flags);
        public static void AtomicReplace(string source, string destination)
        {
            // Unity's Windows Mono File.Replace can fail with ERROR_UNABLE_TO_REMOVE_REPLACED.
            // Same-volume MoveFileEx provides atomic replacement without that metadata-copy step.
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                for (int retry = 0; retry < 3; retry++)
                {
                    if (MoveFileEx(source, destination, 1 | 8)) return; // REPLACE_EXISTING | WRITE_THROUGH
                    int error = Marshal.GetLastWin32Error();
                    if (retry == 2) throw new IOException("Atomic replacement failed: " + new System.ComponentModel.Win32Exception(error).Message);
                    System.Threading.Thread.Sleep(1);
                }
            }
            else if (File.Exists(destination)) File.Replace(source, destination, null); else File.Move(source, destination);
        }
        public string CaptureDirectory(string id)
        {
            if (id == null || id.Length != 32 || id.Any(c => !Uri.IsHexDigit(c))) throw new PerfException("INVALID_ARGUMENT", "Invalid capture ID");
            return Path.Combine(Root, "Captures", id);
        }
        public CaptureMetadata Metadata(string id, bool requireSealed = false)
        {
            var path = Path.Combine(CaptureDirectory(id), "metadata.json");
            if (!File.Exists(path)) throw new PerfException("NO_DATA", "Capture does not exist in this Unity project");
            var m = PerfJson.Read<CaptureMetadata>(File.ReadAllText(path));
            if (m.instanceId != InstanceId) throw new PerfException("PERMISSION_DENIED", "Capture belongs to another Unity instance/project");
            if (requireSealed && (m.state == CaptureState.Recording || m.state == CaptureState.Finalizing || m.state == CaptureState.Idle))
                throw new PerfException("CAPTURE_BUSY", "Capture is mutable; wait for finalization before querying");
            return m;
        }
        public List<CaptureMetadata> List()
        {
            var result = new List<CaptureMetadata>();
            foreach (var dir in Directory.EnumerateDirectories(Path.Combine(Root, "Captures")))
            {
                if (!File.Exists(Path.Combine(dir, "metadata.json"))) continue;
                var m = Metadata(Path.GetFileName(dir));
                result.Add(m);
            }
            return result.OrderByDescending(m => m.createdUtc, StringComparer.Ordinal).ThenBy(m => m.captureId, StringComparer.Ordinal).ToList();
        }
        public void Save(CaptureMetadata metadata) => AtomicWrite(Path.Combine(CaptureDirectory(metadata.captureId), "metadata.json"), metadata);
        public List<FrameIndexEntry> Index(string id)
        {
            Metadata(id, true);
            if (!indices.TryGetValue(id, out var entries))
            {
                string path = Path.Combine(CaptureDirectory(id), "index.jsonl");
                entries = new List<FrameIndexEntry>();
                if (File.Exists(path))
                    using (var reader = new StreamReader(path))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            try { entries.Add(PerfJson.Read<FrameIndexEntry>(line)); }
                            catch (JsonException) { if (!reader.EndOfStream) throw; } // A killed writer may leave only the final index row incomplete.
                        }
                    }
                if (indices.Count >= 8) indices.Clear();
                indices[id] = entries;
            }
            return entries;
        }
        Dictionary<int, FrameMapping> Mappings(string id)
        {
            if (!mappings.TryGetValue(id, out var value))
            {
                string path = Path.Combine(CaptureDirectory(id), "frame_mappings.json");
                value = File.Exists(path) ? PerfJson.Read<List<FrameMapping>>(File.ReadAllText(path)).ToDictionary(m => m.frameIndex) : new Dictionary<int, FrameMapping>();
                if (mappings.Count >= 8) mappings.Clear(); mappings[id] = value;
            }
            return value;
        }
        static void ApplyMapping(FrameData frame, Dictionary<int, FrameMapping> mappings)
        {
            if (!mappings.TryGetValue(frame.frameIndex, out var mapping)) return;
            frame.luaFrameId = mapping.luaFrameId; frame.mappingConfidence = mapping.confidence;
            frame.mappingResidualMs = mapping.residualMs; frame.mappingResidualReason = mapping.residualReason;
        }
        public List<FrameData> FrameHeaders(string id)
        {
            var entries = Index(id); var result = new List<FrameData>(); var map = Mappings(id);
            // One file handle; honor committed offsets so trailing uncommitted records stay hidden.
            using (var file = new FileStream(Path.Combine(CaptureDirectory(id), "frames.jsonl"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            using (var reader = new StreamReader(file, Encoding.UTF8, false))
                foreach (var entry in entries)
                {
                    file.Position = entry.frameOffset; reader.DiscardBufferedData();
                    var f = PerfJson.Read<FrameData>(reader.ReadLine()); ApplyMapping(f, map); result.Add(f);
                }
            return result;
        }
        public FrameData Frame(string id, int frame)
        {
            Metadata(id, true);
            string key = id + ":" + frame;
            if (cache.TryGetValue(key, out var cached)) return cached;
            var entry = Index(id).FirstOrDefault(e => e.frameIndex == frame);
            if (entry == null) throw new PerfException("FRAME_EXPIRED", "Frame is absent from this immutable capture; inspect coverage");
            string dir = CaptureDirectory(id);
            var data = ReadAt<FrameData>(Path.Combine(dir, "frames.jsonl"), entry.frameOffset);
            ApplyMapping(data, Mappings(id));
            data.threads = ReadAt<List<ThreadData>>(Path.Combine(dir, "unity_samples.jsonl"), entry.unityOffset);
            data.luaFrames = ReadAt<List<LuaFrameData>>(Path.Combine(dir, "lua_samples.jsonl"), entry.luaOffset);
            if (cache.Count >= 4) cache.Clear();
            cache[key] = data;
            return data;
        }
        public T ReadArtifact<T>(string id, string name)
        {
            Metadata(id, true);
            string path = Path.Combine(CaptureDirectory(id), name);
            if (!File.Exists(path)) throw new PerfException("NO_DATA", "Capture artifact unavailable: " + name);
            return PerfJson.Read<T>(File.ReadAllText(path));
        }
        static T ReadAt<T>(string path, long offset)
        {
            using (var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                f.Seek(offset, SeekOrigin.Begin);
                using (var reader = new StreamReader(f, Encoding.UTF8, false)) return PerfJson.Read<T>(reader.ReadLine());
            }
        }
        public string ControlledPath(string area, string relative)
        {
            if (area != "Imports" && area != "Exports") throw new ArgumentException(nameof(area));
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':')) throw new PerfException("PERMISSION_DENIED", "Use a relative path within Library/PerformanceMCP/" + area);
            var root = Path.GetFullPath(Path.Combine(Root, area));
            var full = Path.GetFullPath(Path.Combine(root, relative));
            if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new PerfException("PERMISSION_DENIED", "Path traversal rejected");
            for (var p = new DirectoryInfo(Path.GetDirectoryName(full)); p != null; p = p.Parent)
            {
                if (p.Exists && (p.Attributes & FileAttributes.ReparsePoint) != 0) throw new PerfException("PERMISSION_DENIED", "Symlinks/junctions are not allowed in controlled paths");
                if (p.FullName == root) break;
            }
            if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) throw new PerfException("PERMISSION_DENIED", "Symlink file rejected");
            return full;
        }
        public object Export(string id, string format, Func<bool> canceled)
        {
            var m = Metadata(id, true);
            var name = id + "-" + Guid.NewGuid().ToString("N") + (format == "raw" ? ".raw" : ".json");
            string path = ControlledPath("Exports", name), temp = path + ".incomplete";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    if (format == "raw")
                    {
                        string raw = Path.Combine(CaptureDirectory(id), "unity.raw");
                        if (!File.Exists(raw)) throw new PerfException("UNSUPPORTED", "No archived raw file exists for this capture");
                        using (var input = File.OpenRead(raw))
                        {
                            byte[] buffer = new byte[65536]; int n;
                            while ((n = input.Read(buffer, 0, buffer.Length)) > 0) { if (canceled()) throw new OperationCanceledException(); output.Write(buffer, 0, n); }
                        }
                    }
                    else
                    {
                        using (var writer = new StreamWriter(output, new UTF8Encoding(false), 65536, true))
                        using (var json = new JsonTextWriter(writer))
                        {
                            var serializer = JsonSerializer.Create(PerfJson.Settings);
                            json.WriteStartObject(); json.WritePropertyName("schemaVersion"); json.WriteValue(1);
                            json.WritePropertyName("metadata"); serializer.Serialize(json, m);
                            foreach (var artifact in new[] { "frames", "unity_samples", "lua_samples", "index" })
                            {
                                json.WritePropertyName(artifact); json.WriteStartArray();
                                var mapPath = Path.Combine(CaptureDirectory(id), "frame_mappings.json");
                                var map = artifact == "frames" && File.Exists(mapPath) ? PerfJson.Read<List<FrameMapping>>(File.ReadAllText(mapPath)).ToDictionary(v => v.frameIndex) : null;
                                foreach (var line in File.ReadLines(Path.Combine(CaptureDirectory(id), artifact + ".jsonl")))
                                {
                                    if (canceled()) throw new OperationCanceledException();
                                    if (map != null) { var f = PerfJson.Read<FrameData>(line); ApplyMapping(f, map); json.WriteRawValue(PerfJson.Serialize(f)); }
                                    else json.WriteRawValue(line);
                                }
                                json.WriteEndArray();
                            }
                            json.WritePropertyName("summary"); json.WriteRawValue(File.ReadAllText(Path.Combine(CaptureDirectory(id), "summary.json")));
                            json.WriteEndObject();
                        }
                    }
                }
                if (canceled()) throw new OperationCanceledException();
                File.Move(temp, path); // Unique names, never overwrite user exports.
                using (var input = File.OpenRead(path))
                using (var sha = System.Security.Cryptography.SHA256.Create())
                    return new { path = "Library/PerformanceMCP/Exports/" + name, bytes = input.Length, sha256 = BitConverter.ToString(sha.ComputeHash(input)).Replace("-", "").ToLowerInvariant() };
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }
        public void RecoverInterrupted()
        {
            foreach (var m in List().Where(m => m.state == CaptureState.Recording || m.state == CaptureState.Finalizing || m.state == CaptureState.Idle))
            {
                m.state = CaptureState.Partial;
                m.completedUtc = DateTime.UtcNow.ToString("o");
                m.warnings.Add("Editor terminated before finalization; only committed index entries are readable; summary may be unavailable");
                Save(m);
            }
        }
    }

    public sealed class CaptureWriter
    {
        readonly BlockingCollection<FrameData> queue;
        readonly string directory;
        readonly long maxBytes;
        readonly int requested;
        readonly string importedRaw;
        volatile int missing;
        public readonly Task Completion;
        public long Bytes { get; private set; }
        public int WrittenFrames { get; private set; }
        public int DroppedKeys { get; private set; }
        public bool HasCapacity => !queue.IsAddingCompleted && queue.Count < queue.BoundedCapacity && !Completion.IsCompleted;
        public CaptureWriter(string directory, int requested, long maxBytes, int queueCapacity, string importedRaw = null)
        {
            this.directory = directory; this.requested = requested; this.maxBytes = maxBytes;
            this.importedRaw = importedRaw;
            Directory.CreateDirectory(directory);
            queue = new BlockingCollection<FrameData>(queueCapacity);
            Completion = Task.Run(() => { try { Write(); } finally { while (queue.TryTake(out _)) { } } });
        }
        public bool TryAdd(FrameData frame) => !queue.IsAddingCompleted && queue.TryAdd(frame);
        public void Finish(int missingFrames) { missing = missingFrames; if (!queue.IsAddingCompleted) queue.CompleteAdding(); }
        void Write()
        {
            if (importedRaw != null)
            {
                long rawBytes = new FileInfo(importedRaw).Length;
                if (rawBytes >= maxBytes) throw new PerfException("LIMIT_EXCEEDED", "Raw archive leaves no room for copied frame data");
                File.Copy(importedRaw, Path.Combine(directory, "unity.raw"), false);
                Bytes += rawBytes;
            }
            var aggregate = new HotspotAggregator();
            var headers = new List<FrameData>();
            var syncCandidates = new List<LuaFrameData>();
            using (var frames = Open("frames.jsonl"))
            using (var unity = Open("unity_samples.jsonl"))
            using (var lua = Open("lua_samples.jsonl"))
            using (var index = Open("index.jsonl"))
            {
                void Commit(FrameData frame)
                {
                    var e = new FrameIndexEntry { frameIndex = frame.frameIndex, frameOffset = frames.Position, unityOffset = unity.Position, luaOffset = lua.Position, luaIds = frame.luaFrames.Select(l => l.frameId).ToList() };
                    aggregate.Add(frame);
                    string unityLine = PerfJson.Serialize(frame.threads), luaLine = PerfJson.Serialize(frame.luaFrames);
                    foreach (var l in frame.luaFrames) syncCandidates.Add(new LuaFrameData { frameId = l.frameId, targetId = l.targetId, sessionId = l.sessionId, runtimeFrame = l.runtimeFrame, clockDomain = l.clockDomain,
                        monotonicTimestamp = l.monotonicTimestamp, monotonicFrequency = l.monotonicFrequency, monotonicClockDomain = l.monotonicClockDomain });
                    frame.threads = frame.threads.Select(t => new ThreadData { threadId = t.threadId, threadIndex = t.threadIndex, group = t.group, name = t.name, role = t.role }).ToList();
                    frame.luaFrames = new List<LuaFrameData>();
                    string frameLine = PerfJson.Serialize(frame), indexLine = PerfJson.Serialize(e);
                    long additional = Encoding.UTF8.GetByteCount(unityLine) + Encoding.UTF8.GetByteCount(luaLine) + Encoding.UTF8.GetByteCount(frameLine) + Encoding.UTF8.GetByteCount(indexLine) + 4;
                    if (Bytes + additional > maxBytes) throw new PerfException("LIMIT_EXCEEDED", "Capture disk budget exceeded");
                    Line(unity, unityLine); Line(lua, luaLine); Line(frames, frameLine);
                    // Index last: it commits the three complete data records.
                    unity.Flush(); lua.Flush(); frames.Flush(); Line(index, indexLine); index.Flush();
                    Bytes += additional; WrittenFrames++;
                    headers.Add(frame);
                }
                FrameData pending = null;
                foreach (var frame in queue.GetConsumingEnumerable())
                {
                    if (pending != null)
                    {
                        // [start(F), start(F+1)) belongs to F. Never label the following frame
                        // as slow because the preceding frame was slow.
                        if (frame.frameIndex == pending.frameIndex + 1 && frame.clockDomain == pending.clockDomain &&
                            frame.clockDomain?.StartsWith("unverified-", StringComparison.Ordinal) != true && frame.frameStartMs.HasValue && pending.frameStartMs.HasValue)
                        {
                            double delta = frame.frameStartMs.Value - pending.frameStartMs.Value;
                            if (delta > 0) pending.frameIntervalMs = delta;
                        }
                        Commit(pending);
                    }
                    pending = frame;
                }
                if (pending != null) Commit(pending); // No next timestamp: final interval stays unknown.
            }
            // Lua events may arrive after the corresponding Unity frame. Correlate only once all
            // detached DTOs are copied. Publish a separate atomic mapping artifact; never rewrite
            // committed frame offsets as a pair of files (a crash between replacements would corrupt them).
            FrameCorrelator.CorrelateAll(headers, syncCandidates);
            Bytes = Directory.EnumerateFiles(directory).Where(p => Path.GetFileName(p) != "metadata.json" && !p.EndsWith(".tmp", StringComparison.Ordinal)).Sum(p => new FileInfo(p).Length);
            AtomicBudget("frame_mappings.json", headers.Select(f => new FrameMapping { frameIndex = f.frameIndex, luaFrameId = f.luaFrameId, confidence = f.mappingConfidence,
                residualMs = f.mappingResidualMs, residualReason = f.mappingResidualReason }).ToList());
            AtomicBudget("hotspots.json", aggregate.FinishHotspots());
            DroppedKeys = aggregate.DroppedKeys;
            AtomicBudget("summary.json", aggregate.Summary(requested, missing));
        }
        void AtomicBudget(string name, object data)
        {
            string json = PerfJson.Serialize(data); long n = Encoding.UTF8.GetByteCount(json);
            if (Bytes + n > maxBytes) throw new PerfException("LIMIT_EXCEEDED", "Analysis artifacts exceed capture disk budget");
            CaptureStore.AtomicWrite(Path.Combine(directory, name), data); Bytes += n;
        }
        FileStream Open(string name) => new FileStream(Path.Combine(directory, name), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        static void Line(FileStream stream, string text) { var b = Encoding.UTF8.GetBytes(text + "\n"); stream.Write(b, 0, b.Length); }
    }
}
