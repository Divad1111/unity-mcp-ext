using System;
using System.Reflection;
using UnityEngine;

namespace PerformanceMCP.Demo
{
    // Optional probe for a separate Demo scene with the project's real XLua plugin installed.
    // It is disabled unless explicitly added/enabled by the user; it never registers a fake provider.
    public sealed class XLuaDemoProbe : MonoBehaviour
    {
        public int callsPerFrame = 3;
        IDisposable environment, function;
        Func<object[], object[]> call;
        static readonly object[] NoArguments = new object[0];
        void OnEnable()
        {
            try
            {
                Type type = null;
                foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
                { type = assembly.GetType("XLua.LuaEnv", false); if (type != null) break; }
                if (type == null) throw new NotSupportedException("Install the project's real XLua runtime before enabling the Lua Demo probe.");
                environment = (IDisposable)Activator.CreateInstance(type);
                var table = type.Assembly.GetType("XLua.LuaTable", true);
                var execute = type.GetMethod("DoString", new[] { typeof(string), typeof(string), table });
                if (execute == null) throw new NotSupportedException("XLua DoString signature differs from the inspected runtime.");
                const string code = "local function Child() return 42 end\nlocal function Root() local value=0 for i=1,3 do value=value+Child() end return value end\nreturn Root";
                var values = (object[])execute.Invoke(environment, new object[] { code, "@PerformanceMCPDemo.lua", null });
                function = values[0] as IDisposable;
                var method = values[0].GetType().GetMethod("Call", new[] { typeof(object[]) });
                call = (Func<object[], object[]>)Delegate.CreateDelegate(typeof(Func<object[], object[]>), values[0], method);
            }
            catch (Exception error) { OnDisable(); enabled = false; Debug.LogError("Performance MCP Lua Demo unavailable: " + error.GetBaseException().Message); }
        }
        void Update()
        {
            if (call == null) return;
            for (int i = 0; i < Mathf.Clamp(callsPerFrame, 0, 100); i++)
                using (CrossLanguageBoundary.EnterCSharpToLua()) call(NoArguments);
        }
        void OnDisable()
        {
            call = null;
            try { function?.Dispose(); }
            finally { function = null; environment?.Dispose(); environment = null; }
        }
    }
}
