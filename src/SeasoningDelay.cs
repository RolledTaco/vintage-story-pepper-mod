using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace PepperMod
{
    // Native hunger drains all five delays in parallel. Only the longest one
    // determines when hunger resumes. We keep its source, never a second clock.
    internal readonly record struct SeasoningDelay(MealSeasoning.Bonus Bonus, float Start, float Remaining)
    {
        private const string Key = "peppermodSeasoningDelay";
        private static readonly string[] Timers = {
            "saturationlossdelayfruit", "saturationlossdelayvegetable", "saturationlossdelayprotein",
            "saturationlossdelaygrain", "saturationlossdelaydairy"
        };

        internal static float Longest(EntityPlayer player)
        {
            var hunger = player?.WatchedAttributes?.GetTreeAttribute("hunger");
            if (hunger == null) return 0;
            float max = 0;
            foreach (string name in Timers)
            {
                float value = hunger.GetFloat(name);
                if (float.IsFinite(value) && value > max) max = value;
            }
            return max;
        }

        internal static void Record(EntityPlayer player, MealSeasoning.Bonus bonus, float before)
        {
            float after = Longest(player);
            if (after <= before || !player.Alive || player.World?.Side != EnumAppSide.Server) return;
            if (bonus == default) { Clear(player); return; }
            var tree = player.WatchedAttributes.GetOrAddTreeAttribute(Key);
            tree.SetBool("sauce", bonus == MealSeasoning.Sauce);
            tree.SetFloat("start", after);
            tree.SetFloat("last", after);
            player.WatchedAttributes.MarkPathDirty(Key);
        }

        internal static SeasoningDelay Read(EntityPlayer player)
        {
            var tree = player?.WatchedAttributes?.GetTreeAttribute(Key);
            if (tree == null) return default;
            float remaining = Longest(player);
            float start = tree.GetFloat("start");
            if (remaining <= 0 || !float.IsFinite(start) || remaining > start) return default;
            return new SeasoningDelay(tree.GetBool("sauce") ? MealSeasoning.Sauce : MealSeasoning.Flakes, start, remaining);
        }

        internal static void Check(EntityPlayer player)
        {
            var tree = player.WatchedAttributes.GetTreeAttribute(Key);
            if (tree == null) return;
            float remaining = Longest(player);
            // A different food (including a non-meal) has overtaken the seasoning.
            if (remaining <= 0 || remaining > tree.GetFloat("last")) Clear(player);
            else if (remaining < tree.GetFloat("last")) tree.SetFloat("last", remaining);
        }

        internal static void Clear(EntityPlayer player)
        {
            if (player?.WatchedAttributes?.HasAttribute(Key) != true) return;
            player.WatchedAttributes.RemoveAttribute(Key);
            player.WatchedAttributes.MarkPathDirty(Key);
        }
    }
}
