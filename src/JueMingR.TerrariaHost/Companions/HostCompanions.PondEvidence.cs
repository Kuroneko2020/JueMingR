using Microsoft.Xna.Framework;

namespace JueMingR.TerrariaHost.Companions
{
    internal sealed partial class HostCompanions
    {
        private CompanionFishingWater.Pond NewPondObservation(Point source) => new CompanionFishingWater.Pond(source)
        {
            MemoryEpoch = SharedWorldMemory?.Epoch ?? 0,
            TerrainRevision = SharedWorldMemory?.SiteTerrainStamp ?? 0
        };

        private bool PondObservationCurrent(CompanionFishingWater.Pond pond)
        {
            if (pond == null) return false;
            var memory = SharedWorldMemory;
            if (pond.MemoryEpoch != (memory?.Epoch ?? 0) ||
                memory?.SiteTerrainChanged(pond.ProofBounds, pond.TerrainRevision) == true) return false;
            // Extending a measurement or using its result may advance the stamp
            // only after the exact already-observed region has been checked.
            pond.TerrainRevision = memory?.SiteTerrainStamp ?? 0;
            return true;
        }

        private CompanionFishingWater.Pond ContinuePondObservation(CompanionFishingWater.Pond prior, Point source) =>
            PondObservationCurrent(prior) ? prior : NewPondObservation(source);
    }
}
