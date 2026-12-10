using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Unity.Profiling;
using UnityEditor;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEditorInternal;

namespace PerformanceMCP.Editor
{
    [InitializeOnLoad]
    public static class CaptureCoordinator
    {
        public static readonly CaptureStore Store;
        static readonly Dictionary<string, CaptureJob> jobs = new Dictionary<string, CaptureJob>();
        static readonly Dictionary<string, ExportJob> exports = new Dictionary<string, ExportJob>();
        static readonly ProfilerMarker Overhead = new ProfilerMarker("PerformanceMCP.Copy");
        public static readonly List<string> RecoveryWarnings = new List<string>();
        public static bool IsBusy => jobs.Values.Any(j => !j.Terminal);
        public static bool OwnsRecording => jobs.Values.Any(j => j.Metadata.mode == "record-new" && !j.Terminal);
        static CaptureCoordinator()
        {
            Store = new CaptureStore(Path.GetFullPath(Path.Combine(Application.dataPath, "..")));
            ProfilerStateGuard.Recover(RecoveryWarnings);
            Store.RecoverInterrupted();
            AssemblyReloadEvents.beforeAssemblyReload += Shutdown;
            EditorApplication.quitting += Shutdown;
            EditorApplication.playModeStateChanged += s => { if (s == PlayModeStateChange.ExitingPlayMode) StopForPlayExit(); };
            ProfilerDriver.profileCleared += DatasetChanged;
            ProfilerDriver.profileLoaded += DatasetChanged;
            // No permanent Editor update work: subscribe only for active jobs.
        }
        static void EnsureCapacity()
        {
            int active = jobs.Values.Count(j => !j.Terminal) + exports.Values.Count(j => !j.Completion.IsCompleted);
            if (active >= PerformanceSettings.instance.maxConcurrentJobs) throw new PerfException("CAPTURE_BUSY", "Concurrent job limit reached");
            if (jobs.Count > 128) foreach (var id in jobs.Where(p => p.Value.Terminal).Select(p => p.Key).ToArray()) jobs.Remove(id);
            if (exports.Count > 128) foreach (var id in exports.Where(p => p.Value.Completion.IsCompleted).Select(p => p.Key).ToArray()) exports.Remove(id);
        }
        static CaptureMetadata Create(string mode, int count, bool includeLua, Dictionary<string, string> conditions)
        {
            var m = new CaptureMetadata { captureId = Guid.NewGuid().ToString("N"), jobId = Guid.NewGuid().ToString("N"), sessionId = Guid.NewGuid().ToString("N"),
                instanceId = Store.InstanceId, targetId = ProfilerTargets.CurrentId, createdUtc = DateTime.UtcNow.ToString("o"), unityVersion = Application.unityVersion,
                mcpVersion = ProfilerTargets.McpVersion, luaProviderId = LuaProfilerRegistry.Provider.ProviderId, platform = Application.platform.ToString(),
                mode = mode, requestedFrames = count, includeLua = includeLua, state = mode == "record-new" ? CaptureState.Recording : CaptureState.Finalizing,
                conditions = conditions ?? new Dictionary<string, string>() };
            bool local = ProfilerTargets.IsEditor;
            if (local || !m.conditions.ContainsKey("unity_version")) m.conditions["unity_version"] = local ? Application.unityVersion : "remote:unknown";
            m.conditions["target_id"] = m.targetId;
            if (local || !m.conditions.ContainsKey("target_platform")) m.conditions["target_platform"] = local ? Application.platform.ToString() : "remote:unknown";
            m.platform = m.conditions["target_platform"];
            m.conditions["capture_mode"] = mode;
            m.conditions["deep_profile"] = ProfilerDriver.deepProfiling.ToString();
            m.conditions["allocation_callstacks"] = Profiler.enableAllocationCallstacks.ToString();
            if (local)
            {
                m.conditions["quality"] = QualitySettings.names[QualitySettings.GetQualityLevel()];
                m.conditions["resolution"] = Screen.width + "x" + Screen.height;
                m.conditions["v_sync_count"] = QualitySettings.vSyncCount.ToString();
                m.conditions["target_frame_rate"] = Application.targetFrameRate.ToString();
                m.conditions["device"] = SystemInfo.deviceModel + "/" + SystemInfo.processorType + "/" + SystemInfo.graphicsDeviceName;
                m.conditions["scene"] = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
            }
            if (includeLua && !string.IsNullOrEmpty(LuaProfilerRegistry.Provider.GetCapabilities().reason)) m.warnings.Add(LuaProfilerRegistry.Provider.GetCapabilities().reason);
            m.warnings.Add("GPU timings and counters are nullable and target dependent; missing values are not zero.");
            Store.Save(m); return m;
        }
        public static CaptureMetadata Snapshot(int? start, int? end, bool includeLua, string importedRaw = null)
        {
            EnsureCapacity();
            int first = UnityProfilerReader.FirstFrame, last = UnityProfilerReader.StableLastFrame;
            if (first < 0 || last < first) throw new PerfException("NO_DATA", "No stable Unity Profiler frames are available");
            int b = end ?? last, a = start ?? Math.Max(first, b - 299);
            if (a < 0 || b < a) throw new PerfException("INVALID_ARGUMENT", "Invalid frame range");
            if (a < first || b > last) throw new PerfException("FRAME_EXPIRED", "Requested frame range is outside stable history");
            if ((long)b - a + 1 > PerformanceSettings.instance.maxFrames) throw new PerfException("LIMIT_EXCEEDED", "Snapshot exceeds configured frame limit");
            var m = Create("read-existing", b - a + 1, includeLua, null);
            if (importedRaw != null)
            {
                foreach (var key in new[] { "device", "scene", "quality", "resolution", "v_sync_count", "target_frame_rate", "unity_version", "target_platform" }) m.conditions[key] = "imported:unknown";
                m.platform = "imported:unknown";
                m.warnings.Add("Imported raw provenance is not inferred from the current Editor connection. Original device/settings must be verified separately.");
                Store.Save(m);
            }
            return Add(new CaptureJob(m, a, b, 0, false, null, importedRaw));
        }
        public static CaptureMetadata Start(int frames, double seconds, bool includeLua, string target, bool captureLua, bool archiveRaw, Dictionary<string, string> conditions)
        {
            EnsureCapacity();
            if (IsBusy || Profiler.enabled || ProfilerDriver.enabled) throw new PerfException("CAPTURE_BUSY", "Another capture or external recording is active. Use perf_snapshot_existing for read-only access.");
            if (target != null && target != ProfilerTargets.CurrentId) throw new PerfException("TARGET_NOT_READY", "Connect to the requested target explicitly before recording");
            bool local = ProfilerTargets.IsEditor;
            if (!ProfilerTargets.IsCurrentAvailable) throw new PerfException("TARGET_NOT_READY", "Profiler target is no longer available");
            if (local && !EditorApplication.isPlaying) throw new PerfException("TARGET_NOT_READY", "Editor must already be in Play Mode; this tool does not change Play Mode");
            if (!local && !ProfilerTargets.CanConnect) throw new PerfException("TARGET_NOT_READY", "No connected target");
            if (FrameDebugger.enabled) throw new PerfException("CAPTURE_BUSY", "Disable Frame Debugger before a benchmark capture");
            if (frames < 1 || frames > PerformanceSettings.instance.maxFrames || seconds <= 0 || seconds > PerformanceSettings.instance.maxDurationSeconds)
                throw new PerfException("LIMIT_EXCEEDED", "Requested capture exceeds configured frame/duration limits");
            // Validate before creating artifacts or changing Unity recording state. Native startup hooks
            // cannot be retrofitted by setting Deep Lua after this VM has already loaded its scripts.
            if (includeLua && captureLua && LuaProfilerRegistry.Provider is MikuLuaProfilerProvider)
                MikuProfilerControl.ValidateStart(MikuProfilerControl.Inspect());
            var m = Create("record-new", frames, includeLua, conditions);
            m.conditions["deep_profile"] = "False"; m.conditions["allocation_callstacks"] = "False";
            m.conditions["frame_limit"] = frames.ToString(); m.conditions["duration_seconds"] = seconds.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            m.conditions["include_lua"] = includeLua.ToString(); m.conditions["archive_raw"] = archiveRaw.ToString();
            try
            {
                string raw = archiveRaw && local ? Path.Combine(Store.CaptureDirectory(m.captureId), "unity.raw") : null;
                if (archiveRaw && !local) throw new PerfException("UNSUPPORTED", "Remote raw archival uses Unity's own Profiler Save; record with archive_raw=false and export JSON");
                var job = new CaptureJob(m, Math.Max(0, ProfilerDriver.lastFrameIndex + 1), int.MaxValue, seconds, local, raw);
                jobs[m.jobId] = job;
                job.Start(captureLua);
                Hook(); return m;
            }
            catch (Exception e)
            {
                m.state = CaptureState.Failed; m.failureCode = e is PerfException p ? p.Code : "INTERNAL_ERROR"; m.failureMessage = e.Message;
                Store.Save(m); throw;
            }
        }
        static CaptureMetadata Add(CaptureJob job) { jobs[job.Metadata.jobId] = job; Hook(); return job.Metadata; }
        static void Hook() { EditorApplication.update -= Update; EditorApplication.update += Update; }
        static void Update()
        {
            double deadline = EditorApplication.timeSinceStartup + PerformanceSettings.instance.editorUpdateBudgetMs / 1000;
            using (Overhead.Auto())
            {
                foreach (var job in jobs.Values.Where(j => !j.Terminal).ToArray())
                {
                    do { job.Tick(); } while (!job.Terminal && job.CanProgress && EditorApplication.timeSinceStartup < deadline);
                    if (EditorApplication.timeSinceStartup >= deadline) break;
                }
            }
            if (!IsBusy) EditorApplication.update -= Update;
        }
        public static object Status(string capture, string jobId)
        {
            if (!string.IsNullOrWhiteSpace(capture))
            {
                var live = jobs.Values.FirstOrDefault(j => j.Metadata.captureId == capture);
                return live == null ? Store.Metadata(capture) : live.Metadata;
            }
            if (string.IsNullOrWhiteSpace(jobId)) throw new PerfException("INVALID_ARGUMENT", "capture_id or job_id is required");
            if (jobs.TryGetValue(jobId, out var job)) return job.Metadata;
            if (exports.TryGetValue(jobId, out var export)) return export.Status();
            var persisted = Store.List().FirstOrDefault(m => m.jobId == jobId);
            if (persisted != null) return persisted;
            throw new PerfException("JOB_NOT_FOUND", "Job does not belong to this Editor/project or expired after reload");
        }
        public static object Stop(string id)
        {
            var job = jobs.Values.FirstOrDefault(j => j.Metadata.captureId == id);
            if (job == null || job.Metadata.mode != "record-new") throw new PerfException("PERMISSION_DENIED", "Only a recording owned by this plugin can be stopped");
            job.Stop(false, "Explicit stop requested"); return job.Metadata;
        }
        public static object Cancel(string id)
        {
            if (jobs.TryGetValue(id, out var job)) { job.Stop(true, "Capture job canceled"); return job.Metadata; }
            if (exports.TryGetValue(id, out var export)) { export.Canceled = true; return export.Status(); }
            throw new PerfException("JOB_NOT_FOUND", "Unknown owned job");
        }
        public static object Export(string id, string format)
        {
            EnsureCapacity(); Store.Metadata(id, true);
            var job = new ExportJob(id, format); exports.Add(job.Id, job);
            return new { jobId = job.Id, captureId = id, state = "Finalizing" };
        }
        static void StopForPlayExit()
        {
            foreach (var j in jobs.Values.Where(j => !j.Terminal && j.Local && j.Metadata.mode == "record-new")) j.Stop(false, "Play Mode exited before collection completed");
        }
        static void DatasetChanged()
        {
            foreach (var j in jobs.Values.Where(j => !j.Terminal && j.HasStarted)) j.Stop(true, "Profiler dataset was cleared or replaced during copying; remaining data excluded");
        }
        static void Shutdown()
        {
            foreach (var e in exports.Values) e.Canceled = true;
            foreach (var j in jobs.Values.Where(j => !j.Terminal))
            {
                j.Stop(true, "Domain reload or Editor shutdown");
                j.FlushForShutdown();
            }
        }

        sealed class ExportJob
        {
            public readonly string Id = Guid.NewGuid().ToString("N");
            public readonly Task<object> Completion;
            public volatile bool Canceled;
            public ExportJob(string id, string format) { Completion = Task.Run(() => Store.Export(id, format, () => Canceled)); }
            public object Status()
            {
                if (!Completion.IsCompleted) return new { jobId = Id, state = "Finalizing" };
                if (Completion.IsCanceled || Completion.Exception?.GetBaseException() is OperationCanceledException) return new { jobId = Id, state = "Canceled" };
                if (Completion.IsFaulted)
                {
                    var e = Completion.Exception.GetBaseException();
                    return new { jobId = Id, state = "Failed", error = new { code = e is PerfException p ? p.Code : "INTERNAL_ERROR", message = e.Message } };
                }
                return new { jobId = Id, state = "Ready", result = Completion.Result };
            }
        }

        sealed class CaptureJob
        {
            public readonly CaptureMetadata Metadata;
            public readonly bool Local;
            readonly CaptureWriter writer;
            readonly ILuaProfilerProvider lua;
            readonly double duration, started;
            readonly int startRuntimeFrame;
            readonly string rawPath;
            ProfilerStateGuard guard;
            LuaUpdaterBoundaryBridge luaBoundaries;
            double nextBoundaryRefresh;
            UnityProfilerReader.FrameCopy copy;
            int next, end;
            bool stopped, finishQueued, canceled, luaOwned, installedSync;
            long luaNext, luaLast;
            bool luaPending;
            int copiedLuaFrames;
            public bool Terminal => Metadata.state == CaptureState.Ready || Metadata.state == CaptureState.Failed || Metadata.state == CaptureState.Partial || Metadata.state == CaptureState.Canceled;
            public bool HasStarted => Metadata.mode == "read-existing" || guard != null;
            public bool CanProgress => !finishQueued && (copy != null || next <= Math.Min(end, UnityProfilerReader.StableLastFrame)) && writer.HasCapacity;
            public CaptureJob(CaptureMetadata metadata, int first, int last, double seconds, bool local, string raw, string importedRaw = null)
            {
                Metadata = metadata; next = first; end = last; Local = local; duration = seconds; rawPath = raw;
                started = EditorApplication.timeSinceStartup; startRuntimeFrame = Time.frameCount;
                writer = new CaptureWriter(Store.CaptureDirectory(metadata.captureId), metadata.requestedFrames, PerformanceSettings.instance.maxCaptureBytes, PerformanceSettings.instance.writerQueueFrames, importedRaw);
                lua = LuaProfilerRegistry.Provider;
                if (metadata.includeLua && lua.GetCapabilities().available)
                {
                    SetLuaRange();
                    if (metadata.mode == "record-new" && luaPending) luaNext = luaLast == long.MaxValue ? luaLast : luaLast + 1;
                }
            }
            void SetLuaRange()
            {
                var range = lua.GetAvailableFrames();
                if (!range.available) return;
                luaNext = Math.Max(range.first, range.last - PerformanceSettings.instance.maxLuaFrames + 1);
                luaLast = range.last; luaPending = true;
            }
            public void Start(bool startLua)
            {
                try
                {
                    guard = new ProfilerStateGuard(rawPath);
                    if (Local && !FrameSyncPlayerLoop.IsInstalled) { FrameSyncPlayerLoop.Install(); installedSync = true; }
                    if (Local && Metadata.includeLua) { luaBoundaries = new LuaUpdaterBoundaryBridge(); luaBoundaries.Refresh(); }
                    if (Metadata.includeLua && startLua && lua.GetCapabilities().available)
                    {
                        if (lua.IsRecording) Metadata.warnings.Add("Lua profiler already recording; consuming read-only, ownership not taken");
                        else if (!lua.GetCapabilities().captureControl) Metadata.warnings.Add("Lua provider does not support capture control; reading cached frames");
                        else
                        {
                            luaOwned = true; // Even a partially failing start must attempt stop.
                            lua.StartCapture(new LuaCaptureOptions { sessionId = FrameSyncMarker.RuntimeSessionId, targetId = Metadata.targetId, frameLimit = Metadata.requestedFrames, durationSeconds = duration });
                            SetLuaRange();
                        }
                    }
                }
                catch { Restore(); writer.Finish(Metadata.requestedFrames); throw; }
            }
            public void Tick()
            {
                if (Terminal) return;
                try
                {
                    if (writer.Completion.IsFaulted) throw writer.Completion.Exception.GetBaseException();
                    if (finishQueued) { if (writer.Completion.IsCompleted) Complete(); return; }
                    if (Metadata.targetId != ProfilerTargets.CurrentId) { Stop(true, "Profiler target changed during capture; remaining source data excluded"); return; }
                    if (Metadata.mode == "record-new" && !stopped)
                    {
                        if (luaBoundaries != null && EditorApplication.timeSinceStartup >= nextBoundaryRefresh)
                        { luaBoundaries.Refresh(); nextBoundaryRefresh = EditorApplication.timeSinceStartup + .25; }
                        bool limit = Local ? Time.frameCount - startRuntimeFrame >= Metadata.requestedFrames : UnityProfilerReader.StableLastFrame - next + Metadata.copiedFrames >= Metadata.requestedFrames;
                        if (guard != null && !guard.StillOwned(Metadata.targetId)) Stop(false, "External profiler state change detected; owned recording ended");
                        else if (EditorApplication.timeSinceStartup - started >= duration || limit) Stop(false, null);
                        if (rawPath != null && File.Exists(rawPath) && new FileInfo(rawPath).Length + writer.Bytes > PerformanceSettings.instance.maxCaptureBytes)
                            throw new PerfException("LIMIT_EXCEEDED", "Raw archive and copied data exceed disk budget");
                    }
                    if (!writer.HasCapacity) return;
                    int stable = UnityProfilerReader.StableLastFrame;
                    if (copy == null && next <= Math.Min(end, stable))
                    {
                        if (next < UnityProfilerReader.FirstFrame)
                        {
                            int lost = Math.Min(end + (end == int.MaxValue ? 0 : 1), UnityProfilerReader.FirstFrame) - next;
                            lost = Math.Max(0, lost);
                            int evidence = Math.Min(lost, Math.Max(0, 256 - Metadata.missingFrameIndices.Count));
                            for (int i = 0; i < evidence; i++) Metadata.missingFrameIndices.Add(next + i);
                            if (evidence < lost) AddWarning("Missing-frame index evidence capped at 256; missingFrames retains the full count");
                            Metadata.missingFrames += lost; next += lost;
                            if (lost > 0) AddWarning("Profiler ring buffer overwrote frames before copy");
                        }
                        if (next <= Math.Min(end, stable)) copy = UnityProfilerReader.Begin(next, Metadata.targetId);
                    }
                    if (copy != null)
                    {
                        copy.Step();
                        if (copy.Done)
                        {
                            var frame = copy.Frame;
                            if (Metadata.includeLua) CopyLua(frame);
                            FrameCorrelator.Correlate(frame, frame.luaFrames);
                            if (!frame.valid) { Metadata.missingFrames++; if (Metadata.missingFrameIndices.Count < 256) Metadata.missingFrameIndices.Add(frame.frameIndex); }
                            if (frame.truncated) { Metadata.droppedSamples++; AddWarning("One or more frames have truncated data; droppedSamples is a lower bound"); }
                            foreach (var warning in frame.warnings) AddWarning(warning);
                            if (!writer.TryAdd(frame)) throw new PerfException("LIMIT_EXCEEDED", "Writer queue saturated");
                            Metadata.copiedFrames++; next++; copy = null;
                        }
                    }
                    if ((stopped || Metadata.mode == "read-existing") && next > end && copy == null) Finish();
                    if (EditorApplication.timeSinceStartup - started > Math.Max(duration, 10) + 120) Stop(true, "Capture finalization timed out");
                }
                catch (Exception e)
                {
                    Metadata.failureCode = e is PerfException p ? p.Code : "INTERNAL_ERROR"; Metadata.failureMessage = e.ToString();
                    Stop(false, "Capture failed: " + e.Message); end = next - 1; copy = null; Finish();
                    if (writer.Completion.IsCompleted) Complete();
                }
            }
            void CopyLua(FrameData frame)
            {
                var capabilities = lua.GetCapabilities();
                if (!string.IsNullOrEmpty(capabilities.reason)) AddWarning(capabilities.reason);
                if (!capabilities.available) return;
                try
                {
                    if (Metadata.mode == "record-new")
                    {
                        var range = lua.GetAvailableFrames();
                        if (range.available)
                        {
                            if (!luaPending) { luaNext = range.first; luaPending = true; }
                            if (luaNext < range.first) { AddWarning("Lua profiler ring buffer overwrote uncopied frames"); luaNext = range.first; }
                            luaLast = range.last;
                        }
                    }
                    int budget = 8;
                    while (luaPending && luaNext <= luaLast && budget-- > 0)
                    {
                        if (copiedLuaFrames >= PerformanceSettings.instance.maxLuaFrames) { AddWarning("Lua frame budget exhausted; Lua coverage is partial"); return; }
                        long id = luaNext++;
                        if (lua.TryReadFrame(id, out var data))
                        {
                            if (data == null || data.nodes == null) throw new PerfException("PROVIDER_UNAVAILABLE", "Lua provider returned null data");
                            int nodes = frame.threads.Sum(t => t.hierarchy.Count + t.timeline.Count) + frame.luaFrames.Sum(l => l.nodes.Count);
                            if (nodes + data.nodes.Count > PerformanceSettings.instance.maxNodesPerFrame)
                            { luaNext = id; AddWarning("Lua copy deferred by frame node budget"); return; }
                            frame.luaFrames.Add(LuaProfilerRegistry.ValidateAndCopy(data)); copiedLuaFrames++;
                        }
                        else AddWarning("Lua frame missing/expired: " + id);
                    }
                }
                catch (Exception e) { AddWarning("Lua provider read failed: " + e.Message); }
            }
            void AddWarning(string s) { if (Metadata.warnings.Count < 64 && !Metadata.warnings.Contains(s)) Metadata.warnings.Add(s); }
            void Restore()
            {
                try { luaBoundaries?.Dispose(); } catch (Exception e) { AddWarning("Lua boundary restore failed: " + e.Message); }
                luaBoundaries = null;
                if (luaOwned) { luaOwned = false; try { lua.StopCapture(); } catch (Exception e) { AddWarning("Lua capture stop failed: " + e.Message); } }
                if (installedSync) { FrameSyncPlayerLoop.Remove(); installedSync = false; }
                guard?.Restore(Metadata.warnings);
            }
            public void Stop(bool cancel, string reason)
            {
                if (Terminal) return;
                canceled |= cancel;
                if (reason != null) AddWarning(reason);
                if (!stopped)
                {
                    stopped = true; Restore();
                    end = Metadata.mode == "record-new" ? Math.Min(ProfilerDriver.lastFrameIndex, next + Math.Max(0, Metadata.requestedFrames - Metadata.copiedFrames) - 1) : end;
                    Metadata.state = CaptureState.Finalizing;
                }
                if (cancel) { copy = null; end = next - 1; Finish(); }
                Store.Save(Metadata);
            }
            void Finish()
            {
                if (finishQueued) return;
                Restore();
                if (luaPending && luaNext <= luaLast) { AddWarning("Lua coverage incomplete; remaining cached frames were not attached to a Unity frame"); Metadata.droppedSamples++; }
                finishQueued = true; Metadata.state = CaptureState.Finalizing;
                Metadata.missingFrames = Math.Max(Metadata.missingFrames, Metadata.requestedFrames - Metadata.copiedFrames);
                writer.Finish(Metadata.missingFrames); Store.Save(Metadata);
            }
            void Complete()
            {
                Metadata.storedBytes = writer.Bytes; Metadata.copiedFrames = writer.WrittenFrames; Metadata.droppedSamples += writer.DroppedKeys;
                Metadata.missingFrames = Math.Max(Metadata.missingFrames, Metadata.requestedFrames - writer.WrittenFrames);
                if (writer.Completion.IsFaulted)
                {
                    var e = writer.Completion.Exception.GetBaseException();
                    Metadata.failureCode = e is PerfException p ? p.Code : "INTERNAL_ERROR"; Metadata.failureMessage = e.ToString();
                }
                Metadata.storedBytes = Directory.EnumerateFiles(Store.CaptureDirectory(Metadata.captureId)).Sum(p => new FileInfo(p).Length);
                if (Metadata.storedBytes > PerformanceSettings.instance.maxCaptureBytes)
                { Metadata.failureCode = "LIMIT_EXCEEDED"; Metadata.failureMessage = "Final capture exceeds configured disk budget"; }
                Metadata.state = canceled ? CaptureState.Canceled : Metadata.failureCode != null ? (writer.WrittenFrames > 0 ? CaptureState.Partial : CaptureState.Failed)
                    : Metadata.missingFrames > 0 || Metadata.droppedSamples > 0 ? CaptureState.Partial : CaptureState.Ready;
                Metadata.completedUtc = DateTime.UtcNow.ToString("o"); Store.Save(Metadata);
            }
            public void FlushForShutdown()
            {
                Finish();
                try { if (writer.Completion.Wait(TimeSpan.FromSeconds(3))) Complete(); }
                catch { Complete(); }
                if (!writer.Completion.IsCompleted) { Metadata.state = CaptureState.Partial; AddWarning("Writer did not finish before reload; uncommitted data is excluded"); Store.Save(Metadata); }
            }
        }
    }
}
