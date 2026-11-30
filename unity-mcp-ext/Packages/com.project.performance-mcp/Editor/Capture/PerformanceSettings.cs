using UnityEditor;

namespace PerformanceMCP.Editor
{
    [FilePath("ProjectSettings/PerformanceMCP.asset", FilePathAttribute.Location.ProjectFolder)]
    public sealed class PerformanceSettings : ScriptableSingleton<PerformanceSettings>
    {
        public int maxFrames = 1800;
        public double maxDurationSeconds = 60;
        public long maxCaptureBytes = 512L * 1024 * 1024;
        public int maxSamplesPerThread = 50000;
        public int maxNodesPerFrame = 100000;
        public int maxCallDepth = 512;
        public int maxThreadsPerFrame = 256;
        public int writerQueueFrames = 8;
        public double editorUpdateBudgetMs = 4;
        public int maxLuaFrames = 1800;
        public int maxConcurrentJobs = 4;
        public void SaveSettings() => Save(true);
    }
}
