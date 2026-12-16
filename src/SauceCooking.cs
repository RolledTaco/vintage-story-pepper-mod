using System;
using System.Linq;
using System.Text;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace PepperMod
{
    internal static class SauceCooking
    {
        internal static void Install(Harmony harmony, ILogger log)
        {
            void Hook(Type owner, string name, Type[] args, string before = null, string after = null, Type handler = null)
            {
                var method = AccessTools.DeclaredMethod(owner, name, args);
                if (method == null)
                {
                    log?.Warning("Pepper Mod: missing {0}.{1}; cannot apply sauce integration.", owner.Name, name);
                    return;
                }
                HarmonyMethod Patch(string patch) => patch == null ? null : new HarmonyMethod(handler ?? typeof(SauceCooking), patch);
                try { harmony.Patch(method, Patch(before), Patch(after)); }
                catch (Exception e) { log?.Warning("Pepper Mod: skipped sauce integration for {0}.{1}: {2}",owner.Name,name,e.Message); }
            }
            Hook(typeof(BlockCookingContainer), nameof(BlockCookingContainer.CanSmelt),
                [typeof(IWorldAccessor), typeof(ISlotProvider), typeof(ItemStack), typeof(ItemStack)], nameof(CanCook));
            Hook(typeof(BlockCookingContainer), nameof(BlockCookingContainer.GetOutputText),
                [typeof(IWorldAccessor), typeof(ISlotProvider), typeof(ItemSlot)], nameof(Preview));
            Hook(typeof(BlockCookingContainer), nameof(BlockCookingContainer.DoSmelt),
                [typeof(IWorldAccessor), typeof(ISlotProvider), typeof(ItemSlot), typeof(ItemSlot)], nameof(Cook));
            Hook(typeof(BlockLiquidContainerBase), "tryEatStop", [typeof(float), typeof(ItemSlot), typeof(EntityAgent)],
                nameof(StartDrink), nameof(FinishDrink));
            Hook(typeof(BlockLiquidContainerBase), nameof(BlockLiquidContainerBase.GetContentInfo),
                [typeof(ItemSlot), typeof(StringBuilder), typeof(IWorldAccessor)], after: nameof(DescribeContents));
            Hook(typeof(ItemSlotWatertight), "ActivateSlotRightClick",
                [typeof(ItemSlot), typeof(ItemStackMoveOperation).MakeByRefType()], nameof(FillContainer));
            Hook(typeof(ItemSlotWatertight), "ActivateSlotLeftClick",
                [typeof(ItemSlot), typeof(ItemStackMoveOperation).MakeByRefType()], nameof(PourIntoSlot));
            Hook(typeof(BlockMeal), nameof(BlockMeal.GetContentNutritionProperties),
                [typeof(IWorldAccessor), typeof(ItemSlot), typeof(ItemStack[]), typeof(EntityAgent), typeof(bool),
                 typeof(float), typeof(float)], after: nameof(MealSeasoning.SeasonedNutrition), handler: typeof(MealSeasoning));
            foreach (var type in new[] { typeof(BlockMeal), typeof(BlockCookedContainer), typeof(BlockGroundStorage) })
                Hook(type, nameof(Block.OnBlockInteractStart),
                    [typeof(IWorldAccessor), typeof(IPlayer), typeof(BlockSelection)],
                    nameof(MealSeasoning.DeferToSeasoning), handler: typeof(MealSeasoning));
        }

        // Native top-ups can pass the contents of the *destination* back as the
        // source, limiting the pour and giving new sauce the existing batch's age.
        private static bool FillContainer(ItemSlotWatertight __instance, ItemSlot __0, ref ItemStackMoveOperation __1)
        {
            var source = __instance.Itemstack;
            if (!SauceRecipe.IsSauce(source) || __0?.Itemstack?.Block is not BlockLiquidContainerBase vessel) return true;
            if (__0.StackSize <= 0 || source.StackSize <= 0 || __instance.Inventory.TakeLocked) return false;
            source.Collectible.UpdateAndGetTransitionState(__instance.Inventory.Api.World, __instance, EnumTransitionType.Perish);
            if (__instance.Itemstack != source || !SauceRecipe.IsSauce(source)) return false;
            int count = __0.StackSize;
            float litres = __1.ShiftDown || __1.ActingPlayer?.Entity?.Controls?.ShiftKey == true
                ? vessel.CapacityLitres : vessel.TransferSizeLitres;
            int units = Math.Min(__instance.StackSize / count, (int)Math.Round(litres * SauceRecipe.PerLitre));
            if (units <= 0) return false;
            int transferred = vessel.TryPutLiquid(__0.Itemstack, source, units / (float)SauceRecipe.PerLitre) * count;
            if (transferred > 0)
            {
                __instance.TakeOut(transferred);
                __1.MovedQuantity = transferred;
                __0.MarkDirty();
                __instance.MarkDirty();
            }
            return false;
        }

        private static bool PourIntoSlot(ItemSlotWatertight __instance, ItemSlot __0, ref ItemStackMoveOperation __1)
        {
            if (__0?.Itemstack?.Block is not BlockLiquidContainerBase vessel) return true;
            var sauce = vessel.GetContent(__0.Itemstack);
            if (!SauceRecipe.IsSauce(sauce)) return true;
            if (__0.StackSize <= 0 || sauce.StackSize <= 0 || __instance.Inventory.PutLocked) return false;
            var contents = __instance.Itemstack;
            var world = __instance.Inventory.Api.World;
            if (contents != null && !contents.Equals(world, sauce, GlobalConstants.IgnoredStackAttributes)) return false;
            int count = __0.StackSize;
            float litres = __1.ShiftDown || __1.ActingPlayer?.Entity?.Controls?.ShiftKey == true
                ? vessel.CapacityLitres : vessel.TransferSizeLitres;
            int free = (int)Math.Round(__instance.capacityLitres * SauceRecipe.PerLitre) - __instance.StackSize;
            int units = Math.Min(free / count, Math.Min(sauce.StackSize, (int)Math.Round(litres * SauceRecipe.PerLitre)));
            if (units <= 0) return false;
            int moved = units * count;
            float Age(ItemSlot slot) => slot.Itemstack.Collectible.UpdateAndGetTransitionState(world, slot, EnumTransitionType.Perish)?.TransitionedHours ?? 0;
            float storedAge = contents == null ? 0 : Age(__instance);
            var incoming = new DummySlot(sauce);
            float incomingAge = Age(incoming);
            if (incoming.Itemstack != sauce || !SauceRecipe.IsSauce(sauce)) return false;
            if (__instance.Itemstack != contents || contents != null && !SauceRecipe.IsSauce(contents)) return false;
            var poured = vessel.TryTakeContent(__0.Itemstack, units);
            if (poured == null) return false;
            if (contents == null)
            {
                poured.StackSize = moved;
                __instance.Itemstack = poured;
            }
            else
            {
                float blended = (storedAge * contents.StackSize + incomingAge * moved) / (contents.StackSize + moved);
                contents.StackSize += moved;
                contents.Collectible.SetTransitionState(contents, EnumTransitionType.Perish, blended);
            }
            __1.MovedQuantity = moved;
            __0.MarkDirty();
            __instance.MarkDirty();
            return false;
        }

        private static bool HasMash(BlockCookingContainer pot, ISlotProvider provider)
        {
            if (provider?.Slots == null || pot.Attributes?["isDirtyPot"].AsBool() == true) return false;
            foreach (var slot in provider.Slots)
                if (SauceRecipe.IsMash(slot?.Itemstack)) return true;
            return false;
        }

        private static bool CanCook(BlockCookingContainer __instance, IWorldAccessor __0, ISlotProvider __1, ref bool __result)
        {
            if (!HasMash(__instance, __1)) return true;
            __result = SauceRecipe.CanBlend(__0, __1.Slots, __instance.MaxServingSize);
            return false;
        }

        private static bool Preview(BlockCookingContainer __instance, IWorldAccessor __0, ISlotProvider __1, ref string __result)
        {
            if (!HasMash(__instance, __1)) return true;
            var result = SauceRecipe.BlendPot(__0, __1.Slots, __instance.MaxServingSize);
            __result = result == null ? Lang.Get("peppermod:sauce-invalid", __instance.MaxServingSize)
                : Lang.Get("peppermod:sauce-output", result.StackSize * 10, result.GetName(), SauceRecipe.Heat(result));
            return false;
        }

        // Like the game's other liquid recipes, leave the clean cooking pot in place
        // with the finished liquid in its first watertight slot for collection.
        private static bool Cook(BlockCookingContainer __instance, IWorldAccessor __0, ISlotProvider __1, ItemSlot __2)
        {
            if (!HasMash(__instance, __1)) return true;
            var slots = __1.Slots;
            if (__0.Side != EnumAppSide.Server || __2?.Itemstack?.Collectible != __instance) return false;
            foreach (var slot in slots)
            {
                if (slot?.Itemstack?.Collectible is not { } ingredient) continue;
                ingredient.UpdateAndGetTransitionState(__0, slot, EnumTransitionType.Perish);
                if (slot.Itemstack?.Collectible != ingredient) return false;
            }
            var sauce = SauceRecipe.BlendPot(__0, slots, __instance.MaxServingSize);
            if (sauce == null) return false;
            var perish = sauce.Collectible.TransitionableProps?.FirstOrDefault(p => p.Type == EnumTransitionType.Perish);
            if (perish != null) CollectibleObject.CarryOverFreshness(__0.Api, slots, [sauce], perish);
            // A returned bowl must never displace the liquid, even if it was in slot 0.
            var returns = slots.Where(s => !s.Empty && !SauceRecipe.IsMash(s.Itemstack))
                .Select(s => SauceRecipe.ReturnFor(__0,s.Itemstack)).Where(s => s != null).ToArray();
            slots[0].Itemstack = sauce;
            for (int i = 1; i < slots.Length; i++) slots[i].Itemstack = i <= returns.Length ? returns[i-1] : null;
            foreach (var slot in slots) slot.MarkDirty();
            __2.MarkDirty();
            return false;
        }

        private static void DescribeContents(BlockLiquidContainerBase __instance, ItemSlot __0, StringBuilder __1, IWorldAccessor __2)
        {
            if (__0?.Itemstack == null || __instance is BlockSauceBottle) return;
            var contents = __instance.GetContent(__0.Itemstack);
            if (SauceRecipe.IsSauce(contents)) ItemPepperSauce.Describe(contents, __1, __2);
        }

        private readonly record struct Sip(ItemStack Container, int StackSize, int Count, float Heat);
        private static void StartDrink(BlockLiquidContainerBase __instance, float __0, ItemSlot __1, EntityAgent __2, out Sip __state)
        {
            __state = default;
            if (__0 < .95f || __2 is not EntityPlayer || __2.World.Side != EnumAppSide.Server || __1?.Itemstack == null) return;
            var content = __instance.GetContent(__1.Itemstack);
            if (SauceRecipe.IsSauce(content))
                __state = new Sip(__1.Itemstack, __1.StackSize, content.StackSize, SauceRecipe.Heat(content));
        }

        private static void FinishDrink(BlockLiquidContainerBase __instance, EntityAgent __2, Sip __state)
        {
            if (__state.Heat <= 0 || __2 is not EntityPlayer p) return;
            // The vanilla drink action splits a single bottle out of a stack and
            // gives the changed bottle back separately. The other bottles stay full.
            int expected = Math.Max(1, (int)(__instance.DrinkPortionSize * SauceRecipe.PerLitre));
            int used = __state.StackSize > 1 && __state.Container.StackSize < __state.StackSize
                ? Math.Min(expected, __state.Count)
                : __state.Count - (__instance.GetContent(__state.Container)?.StackSize ?? 0);
            if (used > 0) PepperSpiceSystem.AddSpice(p, __state.Heat * Math.Min(used, expected) / SauceRecipe.Dose);
        }
    }
}
