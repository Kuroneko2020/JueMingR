using System.Collections.Generic;

namespace JueMingR.Features.Instruments
{
    // Worker-local candidates in strictly increasing source time. Once the
    // voice is built, scheduling may compare tempos but never edit this list.
    internal sealed class InstrumentPart
    {
        internal readonly List<PartHit> Hits = new List<PartHit>();
        internal bool Adapted;
        internal bool HarmonyOnly; // Whole-score evidence for choosing accompaniment over a guitar solo.
        internal string Summary;
        internal string Failure;
    }

    internal readonly struct PartHit
    {
        internal readonly InstrumentEvent Action;
        internal readonly long HeldUntilUs; // Physical key release on the source clock, excluding pedal.
        internal readonly int Weight; // 1..100, higher protects the attack during thinning.
        internal readonly int SourceKey; // Original MIDI pitch. Negative for unpitched or harmonic backing.
        internal readonly int Tier; // 0 structural, 1 characteristic, 2 passing, 3 ornamental.
        internal readonly int Model; // Corresponding melodic candidate in an earlier statement, if known.
        internal readonly bool Replaced; // Only a retained substitution counts in the detail.
        internal readonly bool StartsPhrase;

        internal PartHit(InstrumentEvent action, int weight, bool replaced = false,
            int sourceKey = -1, int tier = 1, long heldUntilUs = 0, bool startsPhrase = false, int model = -1)
        {
            Action = action;
            Weight = weight;
            Replaced = replaced;
            SourceKey = sourceKey;
            Tier = tier;
            Model = model;
            HeldUntilUs = heldUntilUs;
            StartsPhrase = startsPhrase;
        }
    }
}
