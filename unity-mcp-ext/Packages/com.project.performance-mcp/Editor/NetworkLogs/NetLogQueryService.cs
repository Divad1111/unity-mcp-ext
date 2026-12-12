using Newtonsoft.Json.Linq;
using UnityEditor;

namespace PerformanceMCP.Editor.NetworkLogs
{
    [InitializeOnLoad]
    public static class NetLogQueryService
    {
        static readonly NetLogQueryEngine Engine = new NetLogQueryEngine(new HonorNetLogSource());
        public static bool IsUpdateSubscribed { get; private set; }
        static NetLogQueryService()
        {
            EditorApplication.playModeStateChanged += _ => { Engine.EnvironmentChanged(); UpdateSubscription(); };
        }
        static void UpdateSubscription()
        {
            bool needed = Engine.HasPendingWork;
            if (needed == IsUpdateSubscribed) return;
            if (needed) EditorApplication.update += Pump;
            else EditorApplication.update -= Pump;
            IsUpdateSubscribed = needed;
        }
        static void Pump()
        {
            try { Engine.Pump(); }
            finally { UpdateSubscription(); }
        }
        public static JObject Execute(string tool, JObject args)
        {
            try { return Engine.Execute(tool, args); }
            finally { UpdateSubscription(); }
        }
    }
}
