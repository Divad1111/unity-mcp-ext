using System;
using System.Reflection;

namespace PerformanceMCP.Editor
{
    // Miku RegisterOnReceiveSample assigns a single field. Observe before the existing consumer,
    // which may enqueue, mutate or return samples to a pool. Never become the sole consumer.
    public sealed class MikuSampleTap : IDisposable
    {
        readonly FieldInfo slot;
        readonly Delegate observer;
        readonly Action<object> receive;
        public bool Attached { get; private set; }

        public MikuSampleTap(FieldInfo slot, Action<object> receive)
        {
            if (slot == null || !slot.IsStatic || !slot.FieldType.IsGenericType ||
                slot.FieldType.GetGenericTypeDefinition() != typeof(Action<>))
                throw new NotSupportedException("Miku receive callback schema mismatch");
            this.slot = slot; this.receive = receive;
            observer = Delegate.CreateDelegate(slot.FieldType, this, GetType().GetMethod(nameof(Observe), BindingFlags.Instance | BindingFlags.NonPublic));
        }
        void Observe(object sample) { receive(sample); }
        public void Refresh()
        {
            var current = (Delegate)slot.GetValue(null);
            var other = Delegate.Remove(current, observer);
            Attached = other != null;
            if (!Attached) { if (current != null) slot.SetValue(null, null); return; }
            if (!Equals(current, other)) return;
            slot.SetValue(null, Delegate.Combine(observer, other));
        }
        public void Dispose()
        {
            // Preserve replacements installed by the original window after our last Refresh.
            var current = (Delegate)slot.GetValue(null);
            slot.SetValue(null, Delegate.Remove(current, observer));
            Attached = false;
        }
    }
}
