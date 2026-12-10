using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using UnityEditor;

namespace PerformanceMCP.Editor
{
    // Optional read-only bridge for the MikuLuaProfiler source used by the project.
    // All private API checks happen before attachment; no compile-time plugin/Assembly-CSharp reference.
    public sealed class MikuLuaProfilerProvider : ILuaProfilerProvider, IDisposable
    {
        const BindingFlags StaticFields = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        readonly object gate = new object();
        readonly MikuSampleReader reader;
        readonly MikuSampleTap localTap, remoteTap;
        readonly FieldInfo localHasVm, remoteConnection;
        readonly SortedDictionary<long, LuaFrameData> frames = new SortedDictionary<long, LuaFrameData>();
        readonly Queue<long> order = new Queue<long>();
        readonly int mainThread, maxFrames, maxNodes, maxBufferedNodes;
        LuaFrameData localPending, remotePending;
        object remoteOwner;
        long nextId, dropped;
        int bufferedNodes;
        double nextRefresh;
        volatile bool disposed;
        string failure;
        bool historyLoaded, receivedLive;
        int historyFrames;
        string anchorSession;
        readonly Dictionary<long, long> anchors = new Dictionary<long, long>();
        readonly Queue<long> anchorOrder = new Queue<long>();
        public string ProviderId => "miku-lua-profiler";

        MikuLuaProfilerProvider(Type sample, FieldInfo local, FieldInfo remote)
        {
            var settings = PerformanceSettings.instance;
            maxFrames = Math.Max(1, settings.maxLuaFrames);
            maxNodes = Math.Max(1, settings.maxSamplesPerThread);
            maxBufferedNodes = Math.Max(maxNodes, settings.maxNodesPerFrame);
            mainThread = Thread.CurrentThread.ManagedThreadId;
            localHasVm = local.DeclaringType.GetField("m_hasL", StaticFields);
            remoteConnection = remote?.DeclaringType.GetField("tcpClient", StaticFields);
            reader = new MikuSampleReader(sample, maxNodes, settings.maxCallDepth);
            localTap = new MikuSampleTap(local, s => Receive(s, true));
            if (remote != null) remoteTap = new MikuSampleTap(remote, s => Receive(s, false));
            TryBackfillExistingHistory();
            try { Refresh(); }
            catch { Dispose(); throw; }
            EditorApplication.update += Update;
            AssemblyReloadEvents.beforeAssemblyReload += Dispose;
            EditorApplication.quitting += Dispose;
            FrameSyncMarker.Emitted += OnFrameSync;
        }

        public static bool TryCreate(out MikuLuaProfilerProvider provider)
        {
            provider = null;
            Type sample = FindType("MikuLuaProfiler.Sample"), local = FindType("MikuLuaProfiler.LuaProfiler");
            if (sample == null || local == null) return false;
            try
            {
                var remote = FindType("MikuLuaProfiler.NetWorkServer")?.GetField("m_onReceiveSample", StaticFields);
                var slot = local.GetField("m_onReceiveSample", StaticFields);
                if (slot?.FieldType != typeof(Action<>).MakeGenericType(sample) ||
                    (remote != null && remote.FieldType != slot.FieldType)) return false;
                provider = new MikuLuaProfilerProvider(sample, slot, remote); return true;
            }
            catch (NotSupportedException) { return false; }
            catch (ArgumentException) { return false; }
        }
        static Type FindType(string name)
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            { var type = assembly.GetType(name, false); if (type != null) return type; }
            return null;
        }

        void Update()
        {
            if (EditorApplication.timeSinceStartup < nextRefresh) return;
            nextRefresh = EditorApplication.timeSinceStartup + .25;
            try { if (!historyLoaded && !receivedLive) TryBackfillExistingHistory(); Refresh(); }
            catch (Exception e) { lock (gate) failure = e.GetBaseException().Message; }
        }
        void Refresh()
        {
            if (disposed) return;
            localTap.Refresh(); remoteTap?.Refresh();
        }
        void BackfillExistingHistory()
        {
            var window = FindType("MikuLuaProfiler.LuaProfilerWindow");
            var tree = window?.GetField("m_TreeView", StaticFields)?.GetValue(null);
            var history = tree?.GetType().GetField("history")?.GetValue(tree) as IList;
            if (history == null || history.Count == 0) return;
            bool sourceActive = (UnityEditor.EditorApplication.isPlaying && localHasVm?.GetValue(null) is bool hasVm && hasVm) || remoteConnection?.GetValue(null) != null;
            var historyReader = new MikuHistoryReader();
            var copied = historyReader.Read(history, reader, sourceActive, maxFrames, maxNodes, maxBufferedNodes);
            lock (gate)
            {
                foreach (var frame in copied) Publish(frame);
                historyFrames = copied.Count; dropped += historyReader.ExcludedFrames; historyLoaded = true;
            }
        }
        void TryBackfillExistingHistory()
        {
            try { BackfillExistingHistory(); }
            catch (Exception error)
            {
                // A damaged or unsupported saved tree must not prevent observing new live samples.
                historyLoaded = true;
                lock (gate) { dropped++; failure = "History backfill: " + error.GetBaseException().Message; }
            }
        }
        void OnFrameSync(FrameSyncData sync)
        {
            lock (gate)
            {
                string session = FrameSyncMarker.RuntimeSessionId;
                if (anchorSession != session) { anchors.Clear(); anchorOrder.Clear(); anchorSession = session; }
                if (!anchors.ContainsKey(sync.runtimeFrame)) anchorOrder.Enqueue(sync.runtimeFrame);
                anchors[sync.runtimeFrame] = sync.monotonicTimestamp;
                while (anchorOrder.Count > maxFrames) anchors.Remove(anchorOrder.Dequeue());
                ApplyAnchor(localPending);
            }
        }
        void ApplyAnchor(LuaFrameData data)
        {
            if (data?.runtimeFrame == null || data.sessionId != anchorSession || !anchors.TryGetValue(data.runtimeFrame.Value, out var timestamp)) return;
            data.monotonicTimestamp = timestamp; data.monotonicFrequency = Stopwatch.Frequency;
            data.monotonicClockDomain = "runtime-stopwatch:" + data.sessionId;
        }
        public bool IsRecording
        {
            get
            {
                if (disposed) return false;
                bool localReady = localTap.Attached && (localHasVm == null || (bool)localHasVm.GetValue(null));
                if (localHasVm != null)
                {
                    var state = MikuProfilerControl.Inspect();
                    if (state.configurationAvailable) localReady &= state.deepLua == true && state.hookInstalled == true;
                }
                return localReady || (remoteTap?.Attached == true && (remoteConnection == null || remoteConnection.GetValue(null) != null));
            }
        }
        public LuaProfilerCapabilities GetCapabilities()
        {
            var readiness = MikuProfilerControl.Inspect();
            string reason = readiness.guidance + " " +
                "Existing window history is backfilled with unknown runtime identity; live samples are cached thereafter. The last incomplete live frame is withheld. " +
                "Remote packets lack tick frequency/target/session: remote timing and Unity mapping remain unknown.";
            lock (gate)
            {
                if (dropped > 0) reason += " Dropped/incomplete Lua samples or frames: " + dropped + ".";
                if (historyFrames > 0) reason += " Backfilled history frames: " + historyFrames + ".";
                if (failure != null) reason += " Last adapter error: " + failure;
            }
            return new LuaProfilerCapabilities { available = !disposed, hierarchy = true, selfTime = true,
                callCount = true, netMemoryDelta = true, sourceLocation = true, runtimeFrame = true,
                configurationControl = readiness.configurationAvailable, deepSamplingEnabled = readiness.deepLua,
                hookInstalled = readiness.hookInstalled, luaVmReady = readiness.luaVmReady, requiresPlayModeRestart = readiness.requiresPlayRestart,
                remotePlayer = remoteTap != null, version = "Miku Sample schema (project source 2026-11-30)", reason = reason };
        }
        public void StartCapture(LuaCaptureOptions options) => throw new NotSupportedException("Enable sampling in the original Miku Lua Profiler window; this adapter is read-only.");
        public void StopCapture() => throw new NotSupportedException("The Miku recorder is externally owned; this adapter cannot stop it.");

        void Receive(object sample, bool local)
        {
            if (disposed) return;
            LuaFrameData data = null;
            object connection = null;
            try
            {
                // Network callbacks run on Miku's receive thread: do not access any Unity API there.
                bool localMain = local && Thread.CurrentThread.ManagedThreadId == mainThread;
                if (!local) connection = remoteConnection?.GetValue(null);
                data = new LuaFrameData { runtimeFrame = reader.RuntimeFrame(sample), nodes = null };
                if (localMain && EditorApplication.isPlaying)
                {
                    data.sessionId = FrameSyncMarker.RuntimeSessionId;
                    if (ProfilerTargets.IsEditor) data.targetId = ProfilerTargets.CurrentId;
                    data.clockDomain = "runtime:" + data.sessionId;
                }
                else data.clockDomain = local ? "miku:local:unknown" : "miku:remote:unknown";
                data.nodes = reader.Read(sample, local, local ? Stopwatch.Frequency : 0).nodes;
                lock (gate)
                {
                    if (disposed) return;
                    receivedLive = true;
                    Append(data, local, connection);
                }
            }
            // An adapter error must never interrupt the game or the original consumer's callback.
            catch (Exception e)
            {
                lock (gate)
                {
                    dropped++; failure = e.GetBaseException().Message;
                    // Do not publish the remaining roots of a frame whose tree could not be copied.
                    if (!disposed && data != null) { data.nodes = null; Append(data, local, connection); }
                }
            }
        }
        void Append(LuaFrameData data, bool local, object connection)
        {
            if (!local && !ReferenceEquals(remoteOwner, connection))
            {
                if (remotePending != null) dropped++;
                remotePending = null; remoteOwner = connection;
            }
            var pending = local ? localPending : remotePending;
            if (pending != null && (pending.sessionId != data.sessionId || pending.targetId != data.targetId || data.runtimeFrame < pending.runtimeFrame))
            { dropped++; pending = null; } // New runtime/connection; never combine equal frame counts across sessions.
            if (pending != null && pending.runtimeFrame != data.runtimeFrame)
            {
                if (pending.nodes != null && pending.nodes.Count > 0) Publish(pending);
                pending = null;
            }
            if (pending == null) pending = data;
            else if (pending.nodes != null)
            {
                if (data.nodes == null) pending.nodes = null;
                else if (pending.nodes.Count + data.nodes.Count > maxNodes) { pending.nodes = null; dropped++; }
                else
                {
                    int offset = pending.nodes.Count;
                    foreach (var node in data.nodes)
                    { node.nodeId += offset; if (node.parentId.HasValue) node.parentId += offset; pending.nodes.Add(node); }
                }
            }
            if (local) localPending = pending; else remotePending = pending;
            if (local) ApplyAnchor(pending);
        }
        void Publish(LuaFrameData data)
        {
            data.frameId = nextId++;
            frames.Add(data.frameId, data); order.Enqueue(data.frameId); bufferedNodes += data.nodes.Count;
            while (order.Count > maxFrames || bufferedNodes > maxBufferedNodes)
            { long id = order.Dequeue(); bufferedNodes -= frames[id].nodes.Count; frames.Remove(id); }
        }
        public LuaFrameRange GetAvailableFrames()
        {
            lock (gate) return order.Count == 0 ? new LuaFrameRange() :
                new LuaFrameRange { available = true, first = order.Peek(), last = nextId - 1 };
        }
        public bool TryReadFrame(long frameId, out LuaFrameData frame)
        {
            lock (gate)
            {
                frame = frames.TryGetValue(frameId, out var value) ? LuaProfilerRegistry.ValidateAndCopy(value) : null;
                return frame != null;
            }
        }
        public void Dispose()
        {
            disposed = true;
            EditorApplication.update -= Update;
            AssemblyReloadEvents.beforeAssemblyReload -= Dispose;
            EditorApplication.quitting -= Dispose;
            FrameSyncMarker.Emitted -= OnFrameSync;
            localTap?.Dispose(); remoteTap?.Dispose();
            lock (gate) { frames.Clear(); order.Clear(); anchors.Clear(); anchorOrder.Clear(); localPending = remotePending = null; bufferedNodes = 0; }
        }
    }
}
