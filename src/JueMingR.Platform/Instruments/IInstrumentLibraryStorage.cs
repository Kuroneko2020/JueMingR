using JueMingR.Platform.Settings;

namespace JueMingR.Platform.Instruments
{
    // Both identities are checked under a single writer lease. The library
    // owner must recognize the backup before allowing it to be rotated.
    public interface IInstrumentLibraryStorage : IPreferenceStorage
    {
        PreferenceReadResult ReadBackup();
    }
}
