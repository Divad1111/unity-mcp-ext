using System;
using Unity.Profiling;

namespace PerformanceMCP
{
    // Put this around an actual bridge invocation in a development-only project-side adapter.
    // It is boundary evidence, not automatic sample-level C#/Lua correlation.
    public readonly struct CrossLanguageBoundary : IDisposable
    {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
        static readonly ProfilerMarker ToLua = new ProfilerMarker("PerformanceMCP.Boundary.CSharpToLua");
        static readonly ProfilerMarker ToCSharp = new ProfilerMarker("PerformanceMCP.Boundary.LuaToCSharp");
        readonly ProfilerMarker.AutoScope scope;
        readonly bool active;
        CrossLanguageBoundary(bool toLua) { scope = (toLua ? ToLua : ToCSharp).Auto(); active = true; }
        public static CrossLanguageBoundary EnterCSharpToLua() => FrameSyncMarker.Enabled ? new CrossLanguageBoundary(true) : default;
        public static CrossLanguageBoundary EnterLuaToCSharp() => FrameSyncMarker.Enabled ? new CrossLanguageBoundary(false) : default;
        public void Dispose() { if (active) scope.Dispose(); }
#else
        public static CrossLanguageBoundary EnterCSharpToLua() => default;
        public static CrossLanguageBoundary EnterLuaToCSharp() => default;
        public void Dispose() { }
#endif
    }
}
