using System;

namespace JueMingR.Platform.Instruments
{
    // An opaque selection can only supply a bounded copy and a display name.
    // The worker never needs the original path or a write capability.
    public interface IMidiFile
    {
        byte[] Read(int maximumBytes, out string name);
    }

    public interface IMidiFileDialog
    {
        bool TryShow(Guid request, IntPtr owner, long generation);
        bool TryTake(out Guid request, out long generation, out IMidiFile file, out bool failed);
        void RequestClose(Guid request);
        void BeginStop();
    }
}
