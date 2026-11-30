using NUnit.Framework;

namespace PerformanceMCP.Tests
{
    public sealed class FrameSyncTests
    {
        [Test] public void InstrumentationDefaultsOff() { Assert.IsFalse(FrameSyncMarker.Enabled); }
        [Test] public void MissingProviderDoesNotInventFrames()
        {
            var provider = new MissingLuaProfilerProvider();
            Assert.IsFalse(provider.GetCapabilities().available);
            Assert.IsFalse(provider.GetAvailableFrames().available);
            Assert.IsFalse(provider.TryReadFrame(1, out var frame)); Assert.IsNull(frame);
            Assert.Throws<System.NotSupportedException>(() => provider.StartCapture(new LuaCaptureOptions()));
        }
    }
}
