using System;
using System.Reflection;
using System.Collections.Generic;
using UnityEditor;

namespace PerformanceMCP.Editor
{
    [Serializable]
    public sealed class MikuProfilerReadiness
    {
        public bool configurationAvailable, sampleConsumerConnected;
        public bool? deepLua, local, hookInstalled, luaVmReady;
        public bool requiresPlayRestart;
        public string guidance;
    }

    // Miku installs native/load-buffer hooks in BeforeSceneLoad. Configuration is intentionally
    // separate from recording: toggling an asset cannot retrofit already-loaded Lua functions.
    public static class MikuProfilerControl
    {
        const BindingFlags Static = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        const string AssetPath = "Assets/LuaDeepProfilerAssetSetting.asset";
        static readonly Dictionary<string, Type> Types = new Dictionary<string, Type>();
        static Type Find(string name)
        {
            if (Types.TryGetValue(name, out var cached)) return cached;
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            { var type = assembly.GetType("MikuLuaProfiler." + name, false); if (type != null) { Types[name] = type; return type; } }
            return null;
        }
        static object Settings(Type type, bool create)
        {
            if (type == null) return null;
            var current = type.GetField("instance", Static)?.GetValue(null) as UnityEngine.Object;
            if (current != null) return current;
            if (!create) return AssetDatabase.LoadAssetAtPath(type.Name == "LuaDeepProfilerSetting" ? "Assets/LuaDeepProfilerSetting.asset" : AssetPath, type);
            return type.GetProperty("Instance", Static)?.GetValue(null);
        }
        static bool? Flag(Type type, string name) => type?.GetField(name, Static)?.GetValue(null) is bool value ? value : (bool?)null;
        static bool? SettingFlag(object settings, Type type, string name) => settings != null && type?.GetField(name)?.GetValue(settings) is bool value ? value : (bool?)null;
        public static MikuProfilerReadiness Inspect()
        {
            var type = Find("LuaDeepProfilerAssetSetting");
            var setting = Settings(type, false);
            var result = new MikuProfilerReadiness {
                configurationAvailable = type?.GetField("isDeepLuaProfiler")?.FieldType == typeof(bool) && type?.GetField("isLocal")?.FieldType == typeof(bool),
                deepLua = SettingFlag(setting, type, "isDeepLuaProfiler"),
                local = SettingFlag(setting, type, "isLocal"),
                hookInstalled = Flag(Find("LuaDLL"), "isHook"), luaVmReady = Flag(Find("LuaProfiler"), "m_hasL"),
                sampleConsumerConnected = Find("LuaProfiler")?.GetField("m_onReceiveSample", Static)?.GetValue(null) is Delegate };
            result.requiresPlayRestart = EditorApplication.isPlaying && result.local == true && (result.deepLua != true || result.hookInstalled != true);
            result.guidance = Guidance(result);
            return result;
        }
        public static string Guidance(MikuProfilerReadiness state)
        {
            if (!state.configurationAvailable) return "This Miku configuration schema is unavailable.";
            if (state.deepLua != true) return "Deep Lua is disabled. Exit Play Mode, call perf_configure_lua(deep_lua=true), then enter Play Mode before the Lua VM loads.";
            if (state.local != true) return "Miku is configured for remote delivery. Configure sampling in the Player; Editor settings do not start a remote VM.";
            if (state.hookInstalled != true) return "Deep Lua is enabled but the native hook is not installed. Start a fresh Play session and check Miku/EasyHook initialization errors.";
            if (state.luaVmReady != true) return "Hook installed; waiting for a real Lua VM. Load the game's Lua runtime before recording.";
            if (!state.sampleConsumerConnected) return "Open the original Lua Profiler window to connect its sample consumer.";
            return "Deep Lua, native hook, Lua VM and sample consumer are ready; existing Miku sampling is externally owned.";
        }
        public static void ValidateStart(MikuProfilerReadiness state)
        {
            if (!state.configurationAvailable) throw new PerfException("PROVIDER_UNAVAILABLE", Guidance(state));
            if (state.deepLua == true && state.local != true) throw new PerfException("UNSUPPORTED", Guidance(state));
            if (state.deepLua != true || state.hookInstalled != true || state.luaVmReady != true || !state.sampleConsumerConnected)
                throw new PerfException("TARGET_NOT_READY", Guidance(state));
            if (state.local != true) throw new PerfException("UNSUPPORTED", Guidance(state));
        }
        public static MikuProfilerReadiness Configure(bool deepLua, bool? local)
        {
            EnsureEditable(EditorApplication.isPlayingOrWillChangePlaymode, CaptureCoordinator.IsBusy);
            var type = Find("LuaDeepProfilerAssetSetting");
            if (type == null || !Inspect().configurationAvailable) throw new PerfException("PROVIDER_UNAVAILABLE", "Compatible Miku Lua Profiler settings were not found.");
            // Do not implicitly change the separate Clean Mode option when disabling Deep Lua.
            var shared = Settings(Find("LuaDeepProfilerSetting"), false);
            if (!deepLua && shared?.GetType().GetProperty("isCleanMode")?.GetValue(shared) is bool clean && clean)
                throw new PerfException("UNSUPPORTED", "Disable Miku Clean Mode in the original profiler before disabling Deep Lua.");
            var settings = Settings(type, true);
            if (!(settings is UnityEngine.Object asset)) throw new PerfException("PROVIDER_UNAVAILABLE", "Miku settings asset could not be loaded or created.");
            ApplySettings(settings, deepLua, local, false, false, () => { EditorUtility.SetDirty(asset); AssetDatabase.SaveAssetIfDirty(asset); });
            return Inspect();
        }
        public static void EnsureEditable(bool playingOrTransitioning, bool captureBusy)
        {
            if (captureBusy) throw new PerfException("CAPTURE_BUSY", "Finish the active capture before changing Miku startup settings.");
            if (playingOrTransitioning) throw new PerfException("TARGET_NOT_READY", "Miku Deep Lua must be configured before entering Play Mode. Exit Play explicitly, configure it, then start a fresh Play session; this tool does not stop or restart the game.");
        }
        public static void ApplySettings(object settings, bool deepLua, bool? local, bool playingOrTransitioning, bool captureBusy, Action save)
        {
            EnsureEditable(playingOrTransitioning, captureBusy);
            var deepField = settings?.GetType().GetField("isDeepLuaProfiler");
            var localField = settings?.GetType().GetField("isLocal");
            if (deepField?.FieldType != typeof(bool) || localField?.FieldType != typeof(bool)) throw new PerfException("PROVIDER_UNAVAILABLE", "Miku settings field schema differs from the supported version.");
            bool oldDeep = (bool)deepField.GetValue(settings), oldLocal = (bool)localField.GetValue(settings);
            try { deepField.SetValue(settings, deepLua); if (local.HasValue) localField.SetValue(settings, local.Value); save(); }
            catch { deepField.SetValue(settings, oldDeep); localField.SetValue(settings, oldLocal); throw; }
        }
    }
}
