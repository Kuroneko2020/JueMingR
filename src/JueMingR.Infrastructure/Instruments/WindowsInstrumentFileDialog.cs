using System;
using JueMingR.Infrastructure.Blueprint;
using JueMingR.Platform.Blueprint;
using JueMingR.Platform.Instruments;

namespace JueMingR.Infrastructure.Instruments
{
    public sealed class WindowsInstrumentFileDialog : IMidiFileDialog
    {
        private readonly WindowsBlueprintFileDialog dialog;
        private IMidiFile selection;

        public WindowsInstrumentFileDialog()
        {
            // Reuse the process-wide native dialog slot and STA shutdown.
            // This path bypasses blueprint tickets and export handling.
            dialog = new WindowsBlueprintFileDialog("导入曲目", "MIDI 文件 (*.mid;*.midi)", "*.mid;*.midi",
                path => selection = new WindowsMidiFile(path));
        }

        public bool TryShow(Guid request, IntPtr owner, long generation) =>
            dialog.TryShow(new BlueprintFileDialogRequest(request, BlueprintFileDialogKind.Import, owner,
                generation, default(DateTime), 0, null));

        public bool TryTake(out Guid request, out long generation, out IMidiFile file, out bool failed)
        {
            request = Guid.Empty; generation = 0; file = null; failed = false;
            if (!dialog.TryTake(out var result)) return false;
            request = result.RequestId;
            generation = result.SessionGeneration;
            // TryTake acquires the STA publication lock before we inspect its selection.
            if (result.Outcome == BlueprintFileDialogOutcome.Selected) file = selection;
            selection = null;
            failed = result.Outcome == BlueprintFileDialogOutcome.Failed ||
                result.Outcome == BlueprintFileDialogOutcome.Selected && file == null;
            return true;
        }

        public void RequestClose(Guid request) => dialog.RequestClose(request);
        public void BeginStop() => dialog.BeginStop();
    }
}
