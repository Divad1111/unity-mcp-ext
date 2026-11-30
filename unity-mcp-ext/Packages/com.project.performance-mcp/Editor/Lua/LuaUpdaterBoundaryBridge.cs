using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Profiling;
using UnityEngine;

namespace PerformanceMCP.Editor
{
    // Reversible instrumentation of the inspected project's actual XLua lifecycle delegate slots.
    // No game scripts, generated wrappers or native entry points are patched.
    public sealed class LuaUpdaterBoundaryBridge : IDisposable
    {
        readonly List<Binding> bindings = new List<Binding>();
        Type updaterType;
        public int AttachedCount => bindings.Count;
        public LuaUpdaterBoundaryBridge()
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType("LuaUpdater", false);
                if (type != null && typeof(MonoBehaviour).IsAssignableFrom(type)) { updaterType = type; break; }
            }
        }
        public void Refresh()
        {
            if (updaterType == null) return;
            foreach (var obj in Resources.FindObjectsOfTypeAll(updaterType))
                if (obj is MonoBehaviour behaviour && behaviour.gameObject.scene.IsValid() && behaviour.isActiveAndEnabled) Attach(behaviour);
        }
        public void Attach(object instance)
        {
            foreach (var name in new[] { "luaUpdate", "luaLateUpdate", "luaFixedUpdate", "luaOnApplicationPause", "luaOnApplicationFocus", "luaOnResolutionChanged" })
            {
                var field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (field == null) continue;
                var current = field.GetValue(instance) as Delegate;
                if (current == null || bindings.Exists(b => ReferenceEquals(b.Instance, instance) && b.Field == field && Equals(b.Wrapped, current))) continue;
                // A VM restart may replace the delegate; forget the stale binding without overwriting it.
                bindings.RemoveAll(b => ReferenceEquals(b.Instance, instance) && b.Field == field);
                var binding = new Binding(instance, field, current);
                if (binding.Wrapped != null) { field.SetValue(instance, binding.Wrapped); bindings.Add(binding); }
            }
        }
        public void Dispose()
        {
            foreach (var binding in bindings)
            {
                if (binding.Instance is UnityEngine.Object obj && obj == null) continue;
                if (Equals(binding.Field.GetValue(binding.Instance), binding.Wrapped)) binding.Field.SetValue(binding.Instance, binding.Original);
            }
            bindings.Clear();
        }
        sealed class Binding
        {
            public readonly object Instance;
            public readonly FieldInfo Field;
            public readonly Delegate Original, Wrapped;
            readonly ProfilerMarker marker;
            public Binding(object instance, FieldInfo field, Delegate original)
            {
                Instance = instance; Field = field; Original = original;
                marker = new ProfilerMarker("PerformanceMCP.Boundary.CSharpToLua.LuaUpdater." + field.Name);
                if (original is Action action) Wrapped = (Action)(() => { using (marker.Auto()) action(); });
                else if (original is Action<float> one) Wrapped = (Action<float>)(a => { using (marker.Auto()) one(a); });
                else if (original is Action<float, float> two) Wrapped = (Action<float, float>)((a, b) => { using (marker.Auto()) two(a, b); });
                else if (original is Action<bool> boolean) Wrapped = (Action<bool>)(a => { using (marker.Auto()) boolean(a); });
                else if (original is Action<int, int> size) Wrapped = (Action<int, int>)((a, b) => { using (marker.Auto()) size(a, b); });
            }
        }
    }
}
