using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection.Emit;
using HarmonyLib;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace PepperMod
{
    internal static class MealSeasoning
    {
        internal const string Interacting = "peppermodSeasoning";
        private const string FlakeCode = "flakes";
        private const string Prefix = "crushedpepper-";

        internal readonly record struct Bonus(int Food, int Delay)
        {
            internal float SatietyMultiplier => 1 + Food / 100f;
            internal float DelayMultiplier => 1 + Delay / 100f;
            internal string Description => Lang.Get("peppermod:seasoning-benefit", Food, Delay);
        }

        internal static readonly Bonus Flakes = new(10, 15);
        internal static readonly Bonus Sauce = new(15, 20);

        internal static bool IsFlakes(CollectibleObject item) => item is ItemPepperFood
            && item.Code is { Domain: "peppermod" } code
            && code.Path.StartsWith(Prefix, StringComparison.Ordinal)
            && PepperVarieties.Fruits.Contains(code.Path.Substring(Prefix.Length));

        // Sauce profiles predate the flakes tag. In a legacy dish with both, use
        // the stronger bonus once, without losing either ingredient's nutrition.
        internal static Bonus For(ItemStack[] contents) => For(contents, out _);

        internal static Bonus For(ItemStack[] contents, out ITreeAttribute dressing)
        {
            dressing = null;
            if (contents == null) return default;
            bool cookedFlakes = false;
            foreach (var stack in contents)
            {
                if (stack == null || stack.StackSize <= 0) continue;
                dressing = stack.Attributes.GetTreeAttribute(SauceRecipe.Dressing);
                if (dressing != null) break;
                cookedFlakes |= IsFlakes(stack.Collectible);
            }
            if (dressing == null && !cookedFlakes) return default;
            if (MealMeshCache.ContentsRotten(contents)) return default;
            return dressing != null && !dressing.HasAttribute(FlakeCode) ? Sauce : Flakes;
        }

        private static ITreeAttribute FlakeProfile(ItemStack stack)
        {
            if (!IsFlakes(stack?.Collectible)) return null;
            var attrs = stack.Collectible.Attributes;
            var food = attrs?["nutritionPropsWhenInMeal"].AsObject<FoodNutritionProperties>();
            if (food == null) return null;
            var profile = new TreeAttribute();
            profile.SetString(FlakeCode, stack.Collectible.Code.Path);
            profile.SetFloat("heat", attrs["peppermodMealSpice"].AsFloat());
            profile.SetFloat("sat", food.Satiety);
            profile.SetFloat("health", food.Health);
            profile.SetInt("category", (int)food.FoodCategory);
            return profile;
        }

        // When a placed bowl gets first refusal, leave it in place so the held
        // seasoning receives the normal item interaction instead of picking up food.
        internal static bool DeferToSeasoning(Block __instance, IWorldAccessor __0, IPlayer __1, BlockSelection __2, ref bool __result)
        {
            var held = __1?.InventoryManager?.ActiveHotbarSlot?.Itemstack;
            if (!IsFlakes(held?.Collectible)
                && (held?.Block is not BlockSauceBottle bottle || !SauceRecipe.IsSauce(bottle.GetContent(held)))) return true;
            if (__instance is BlockPie) return true;
            if (__instance is BlockGroundStorage && (__2 == null
                || __0.BlockAccessor.GetBlockEntity(__2.Position) is not BlockEntityGroundStorage storage
                || storage.GetSlotAt(__2) is not { StackSize: 1, Itemstack.Block: (BlockMeal and not BlockPie) or BlockCookedContainer })) return true;
            __result = false;
            return false;
        }

        // A single ingredient tag follows the dish through native serving, crocks
        // and partial bites. Collect payment only once the entire dish qualifies.
        internal static bool Dress(ItemStack[] contents, float servings, ItemStack seasoning, System.Func<int, bool> take)
        {
            if (contents == null || !(servings > 0 && servings <= 64) || seasoning == null
                || contents.FirstOrDefault(s => s?.StackSize > 0) is not { } first
                || MealMeshCache.ContentsRotten(contents) || For(contents) != default) return false;
            bool sauce = SauceRecipe.IsSauce(seasoning);
            int units = (int)Math.Ceiling(servings) * (sauce ? SauceRecipe.Dose : 1);
            if (seasoning.StackSize < units) return false;
            var profile = sauce ? SauceRecipe.Profile(seasoning)?.Clone() : FlakeProfile(seasoning);
            if (profile == null || !take(units)) return false;
            first.Attributes[SauceRecipe.Dressing] = profile;
            return true;
        }

        internal static bool TryInteract(ItemSlot slot, EntityAgent user, BlockSelection selection, ref EnumHandHandling handling)
        {
            user.Attributes.RemoveAttribute(Interacting);
            if (selection == null || user is not EntityPlayer { Player: { } player }) return false;
            if (slot.Itemstack?.Block is BlockSauceBottle bottle && !SauceRecipe.IsSauce(bottle.GetContent(slot.Itemstack))) return false;
            if (!Season(slot, player, selection)) return false;
            user.Attributes.SetBool(Interacting, true);
            handling = EnumHandHandling.PreventDefault;
            return true;
        }

        internal static bool Season(ItemSlot held, IPlayer player, BlockSelection selection)
        {
            var user = player.Entity;
            var world = user.World;
            if (selection == null || world.BlockAccessor.GetBlockEntity(selection.Position) is not { } entity) return false;
            ItemSlot bowl = (entity as BlockEntityGroundStorage)?.GetSlotAt(selection);
            ItemStack[] contents;
            float servings;
            if (bowl?.Itemstack?.Block is IBlockMealContainer dish && bowl.StackSize == 1
                && bowl.Itemstack.Block is (BlockMeal and not BlockPie) or BlockCookedContainer)
            {
                contents = dish.GetContents(world, bowl.Itemstack);
                servings = dish.GetQuantityServings(world, bowl.Itemstack);
            }
            else if (entity is IBlockEntityMealContainer placed && entity is BlockEntityMeal or BlockEntityCookedContainer
                && entity.Block is not BlockPie)
            {
                contents = placed.GetNonEmptyContentStacks(false);
                servings = placed.QuantityServings;
            }
            else return false;
            if (!world.Claims.TryAccess(player, selection.Position, EnumBlockAccessFlags.Use)) return true;
            if (world.Side != EnumAppSide.Server) return true;
            var bottle = held.Itemstack?.Block as BlockSauceBottle;
            var seasoning = bottle == null ? held.Itemstack : bottle.GetContent(held.Itemstack);
            if (bottle == null && IsFlakes(seasoning?.Collectible))
            {
                seasoning.Collectible.UpdateAndGetTransitionState(world, held, EnumTransitionType.Perish);
                if (held.Itemstack != seasoning || !IsFlakes(seasoning.Collectible)) return true;
            }

            bool Take(int units)
            {
                if (bottle == null) return held.TakeOut(units)?.StackSize == units;
                if (held.StackSize == 1) return bottle.TryTakeContent(held.Itemstack, units)?.StackSize == units;
                return bottle.SplitStackAndPerformAction(user, held, container =>
                    bottle.TryTakeContent(container, units)?.StackSize ?? 0) == units;
            }

            if (!Dress(contents, servings, seasoning, Take))
            {
                string message = bottle == null ? "peppermod:flakes-cant-season" : "peppermod:sauce-cant-season";
                (player as Vintagestory.API.Server.IServerPlayer)?.SendIngameError("peppermod-seasoning", Lang.Get(message));
                return true;
            }
            if (bowl != null) bowl.MarkDirty();
            if (entity is BlockEntityGroundStorage ground) ground.MarkMeshesDirty();
            if (entity is IBlockEntityMealContainer meal)
                foreach (var slot in meal.inventory) if (!slot.Empty) slot.MarkDirty();
            held.MarkDirty();
            entity.MarkDirty(true);
            world.PlaySoundAt(new AssetLocation(bottle == null ? "game:sounds/block/sand" : "game:sounds/effect/water-pour"), user, null, true, 12, .4f);
            return true;
        }

        internal static string Description(IWorldAccessor world, ItemStack[] contents)
        {
            var bonus = For(contents, out var dressing);
            if (bonus == default) return "";
            string name = "";
            if (dressing != null && world != null)
                name = bonus == Sauce
                    ? Lang.Get("peppermod:sauce-seasoned", SauceRecipe.Ingredients(world, dressing, false))
                    : Lang.Get("peppermod:flakes-seasoned", Lang.Get("peppermod:item-" + dressing.GetString(FlakeCode)));
            return (name.Length > 0 ? name + ": " : "") + bonus.Description + "\n";
        }

        internal static void SeasonedNutrition(ItemStack[] __2, float __5, float __6, ref FoodNutritionProperties[] __result)
        {
            if (__result == null || __result.Length == 0) return;
            var bonus = For(__2, out var dressing);
            if (bonus == default) return;
            if (dressing != null)
            {
                var food = ItemPepperSauce.Nutrition(dressing, bonus == Sauce ? SauceRecipe.Dose : 1);
                food.Satiety *= __5;
                food.Health *= __6;
                __result = [.. __result, food];
            }
            // BlockMeal has already cloned each entry and applied spoilage and
            // serving modifiers. Don't amplify health, alcohol or other effects.
            foreach (var food in __result)
                if (food?.Satiety > 0) food.Satiety *= bonus.SatietyMultiplier;
        }

        // Vanilla computes the delay inline in BlockMeal.Consume, ignoring the
        // food's SaturationLossDelay. Intercept only this one meal-specific call.
        internal static IEnumerable<CodeInstruction> ExtendDelay(IEnumerable<CodeInstruction> instructions)
        {
            var target = AccessTools.Method(typeof(EntityAgent), nameof(EntityAgent.ReceiveSaturation),
                [typeof(float), typeof(EnumFoodCategory), typeof(float), typeof(float)]);
            foreach (var instruction in instructions)
            {
                if (!instruction.Calls(target)) { yield return instruction; continue; }
                yield return new CodeInstruction(OpCodes.Ldarg_S, (byte)4).MoveLabelsFrom(instruction);
                yield return CodeInstruction.Call(typeof(MealSeasoning), nameof(Feed)).MoveBlocksFrom(instruction);
            }
        }

        private static void Feed(EntityAgent eater, float amount, EnumFoodCategory category, float delay,
            float nutritionMultiplier, ItemStack[] contents)
        {
            var bonus = For(contents);
            if (bonus != default && amount > 0 && delay > 0)
            {
                // 1.22 adds 60 seconds per 70 satiety to a portion-dependent base.
                // Remove the part already gained from extra satiety before scaling.
                float extra = amount - amount / bonus.SatietyMultiplier;
                delay = Math.Max(0, delay - extra * (60f / 70)) * bonus.DelayMultiplier;
            }
            var player = eater as EntityPlayer;
            bool track = player?.World?.Side == EnumAppSide.Server && amount > 0 && delay > 0;
            float before = track ? SeasoningDelay.Longest(player) : 0;
            eater.ReceiveSaturation(amount, category, delay, nutritionMultiplier);
            if (track) SeasoningDelay.Record(player, bonus, before);
        }
    }
}
