using System.Collections.Generic;

namespace JueMingR.Features.Instruments
{
    // Worker-local candidates in strictly increasing source time. Once the
    // voice is built, scheduling may compare tempos but never edit this list.
    internal sealed class InstrumentPart
    {
        internal readonly List<PartHit> Hits = new List<PartHit>();
        internal bool Adapted;
        internal string Summary;
        internal string Failure;
    }

    internal readonly struct PartHit
    {
        internal readonly InstrumentEvent Action;
        internal readonly int Weight; // 1..100, higher protects the attack during thinning.
        internal readonly bool Replaced; // Only a retained substitution counts in the detail.

        internal PartHit(InstrumentEvent action, int weight, bool replaced = false)
        {
            Action = action;
            Weight = weight;
            Replaced = replaced;
        }
    }
}
