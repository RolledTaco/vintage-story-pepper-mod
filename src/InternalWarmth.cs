using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.GameContent;

namespace PepperMod
{
    internal readonly record struct InternalWarmth(int Percent, float Duration, float Remaining)
    {
        private const string Key = "peppermodInternalWarmth";
        internal static InternalWarmth FromMeal(float heatPerServing, float eaten)
        {
            if (!float.IsFinite(heatPerServing) || !float.IsFinite(eaten) || heatPerServing < 1 || eaten <= 0)
                return default;
            var (percent, minutes) = heatPerServing switch {
                >= 50 => (40, 6), >= 25 => (30, 5), >= 10 => (20, 3), _ => (10, 2)
            };
            float seconds = minutes * 60 * Math.Min(eaten, 1);
            return new InternalWarmth(percent, seconds, seconds);
        }

        internal static InternalWarmth Read(EntityPlayer player)
        {
            var tree = player?.WatchedAttributes?.GetTreeAttribute(Key);
            if (tree == null) return default;
            int percent = tree.GetInt("percent");
            float duration = tree.GetFloat("duration"), left = tree.GetFloat("remaining");
            return percent is 10 or 20 or 30 or 40 && duration is > 0 and <= 360 && left > 0 && left <= duration
                ? new InternalWarmth(percent, duration, left) : default;
        }

        internal void Apply(EntityPlayer player)
        {
            if (Percent == 0 || player?.World?.Side != EnumAppSide.Server || !player.Alive) return;
            var current = Read(player);
            if (current.Percent > Percent || current.Percent == Percent && current.Remaining >= Remaining) return;
            var tree = player.WatchedAttributes.GetOrAddTreeAttribute(Key);
            tree.SetInt("percent", Percent);
            tree.SetFloat("duration", Duration);
            tree.SetFloat("remaining", Remaining);
            player.WatchedAttributes.MarkPathDirty(Key);
        }

        internal static void Tick(EntityPlayer player, float dt)
        {
            var tree = player.WatchedAttributes.GetTreeAttribute(Key);
            if (tree == null) return;
            float before = tree.GetFloat("remaining");
            float left = before - dt;
            if (!(left > 0 && left <= 360)) { Clear(player); return; }
            tree.SetFloat("remaining", left);
            if (MathF.Ceiling(left) != MathF.Ceiling(before)) player.WatchedAttributes.MarkPathDirty(Key);
        }

        internal static void Clear(EntityPlayer player)
        {
            if (player?.WatchedAttributes?.HasAttribute(Key) != true) return;
            player.WatchedAttributes.RemoveAttribute(Key);
            player.WatchedAttributes.MarkPathDirty(Key);
        }

        // Modify the environmental delta, before vanilla clamps body temperature
        // and checks for freezing. Other changes (food, damage, fire) bypass this.
        internal static IEnumerable<CodeInstruction> AdjustColdLoss(IEnumerable<CodeInstruction> instructions)
        {
            var code = instructions.ToList();
            var change = AccessTools.Field(typeof(EntityBehaviorBodyTemperature), "tempChange");
            if (change == null) throw new MissingFieldException("Temperature behavior changed.");
            for (int i = 3; i < code.Count; i++)
            {
                if (code[i].opcode != OpCodes.Add || code[i-1].opcode != OpCodes.Mul ||
                    !code[i-3].LoadsField(change)) continue;
                code.Insert(i, new CodeInstruction(OpCodes.Ldarg_0));
                code.Insert(i+1, CodeInstruction.Call(typeof(InternalWarmth), nameof(ReduceExposure)));
                return code;
            }
            throw new InvalidOperationException("Could not locate the environmental temperature change.");
        }

        private static float ReduceExposure(float delta, EntityBehaviorBodyTemperature body)
        {
            if (delta >= 0 || body.entity is not EntityPlayer player || !player.Alive ||
                player.World?.Side != EnumAppSide.Server) return delta;
            int percent = Read(player).Percent;
            return delta * (1 - percent / 100f);
        }
    }
}
