using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace PepperMod
{
    // Keep the fresh and spoiling phases separate. A long dried lifetime must not turn spoiled food fresh.
    internal static class PepperFreshness
    {
        // Quern output and flakes saved by earlier versions both start with a
        // dried pepper's 120-day clock. Preserve the fraction used in each phase.
        internal static void ExtendFlakeTimer(ITreeAttribute timer, CollectibleObject flakes)
        {
            if (timer?["freshHours"] is not FloatArrayAttribute { value: [2880f] } fresh ||
                timer["transitionedHours"] is not FloatArrayAttribute { value.Length: 1 } elapsed ||
                flakes?.TransitionableProps is not [{ Type: EnumTransitionType.Perish } perish]) return;
            float lifetime = perish.FreshHours.avg;
            if (!(lifetime > fresh.value[0])) return;
            float used = elapsed.value[0];
            elapsed.value[0] = used < fresh.value[0]
                ? used * (lifetime / fresh.value[0])
                : lifetime + (used - fresh.value[0]);
            fresh.value[0] = lifetime;
        }

        internal static float Age(TransitionState state) => state == null ? -1
            : state.TransitionedHours <= state.FreshHours
                ? state.TransitionedHours / Math.Max(1, state.FreshHours)
                : 1 + (state.TransitionedHours - state.FreshHours) / Math.Max(1, state.TransitionHours);

        internal static void Transfer(TransitionState source, ItemStack result)
        {
            var timer = result?.Attributes.GetTreeAttribute("transitionstate");
            if (timer?["freshHours"] is not FloatArrayAttribute fresh || fresh.value.Length != 1 ||
                timer["transitionHours"] is not FloatArrayAttribute spoil || spoil.value.Length != 1 ||
                timer["transitionedHours"] is not FloatArrayAttribute elapsed || elapsed.value.Length != 1) return;
            float age = Age(source);
            if (age < 0 || !float.IsFinite(age)) return;
            elapsed.value[0] = age <= 1 ? age * fresh.value[0] : fresh.value[0] + (age - 1) * spoil.value[0];
        }
    }
}
