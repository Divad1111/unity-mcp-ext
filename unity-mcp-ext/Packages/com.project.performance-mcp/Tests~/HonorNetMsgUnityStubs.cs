// 仅用于独立桥接测试的宿主环境，不得编入 Unity 工程。
using System;
using System.IO;
using System.Threading;

namespace UnityEngine
{
    public enum RuntimeInitializeLoadType { SubsystemRegistration, BeforeSceneLoad, AfterSceneLoad }
    [AttributeUsage(AttributeTargets.Method)]
    public sealed class RuntimeInitializeOnLoadMethodAttribute : Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType type) { }
    }
    public static class Application
    {
        public static event Action quitting;
        public static string dataPath => AppContext.BaseDirectory;
        public static string persistentDataPath => Path.Combine(AppContext.BaseDirectory, "TestLogs");
    }
    public class TextAsset { public string text; }
    public static class Resources
    {
        public static int MainThreadId;
        public static T Load<T>(string name) where T : class
        {
            if (Thread.CurrentThread.ManagedThreadId != MainThreadId)
                throw new InvalidOperationException("Resources.Load called outside the test main thread");
            return null;
        }
    }
    public static class Mathf { public static int CeilToInt(float value) => (int)Math.Ceiling(value); }
    public static class Debug
    {
        public static void Log(object message) { }
        public static void LogWarning(object message) { }
        public static void LogError(object message) { Console.Error.WriteLine(message); }
    }
}
