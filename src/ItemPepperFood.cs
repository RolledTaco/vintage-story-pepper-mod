using System;
using System.Globalization;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace PepperMod
{
    public class ItemPepperFood : Item, IBakeableCallback
    {
        public override void OnLoaded(ICoreAPI api)
        {
            PepperCookingSystem.ConfigureFood(this);
            base.OnLoaded(api);
            if (MealSeasoning.IsFlakes(this)) HeldPriorityInteract = true;
        }

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel,
            EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            if (MealSeasoning.IsFlakes(this) && MealSeasoning.TryInteract(slot, byEntity, blockSel, ref handling)) return;
            base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
        }

        public override bool OnHeldInteractStep(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            if (MealSeasoning.IsFlakes(this) && byEntity.Attributes.GetBool(MealSeasoning.Interacting)) return false;
            return base.OnHeldInteractStep(secondsUsed, slot, byEntity, blockSel, entitySel);
        }

        public override void OnHeldInteractStop(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            if (MealSeasoning.IsFlakes(this) && byEntity.Attributes.GetBool(MealSeasoning.Interacting))
            {
                byEntity.Attributes.RemoveAttribute(MealSeasoning.Interacting);
                return;
            }
            base.OnHeldInteractStop(secondsUsed, slot, byEntity, blockSel, entitySel);
        }

        public void OnBaked(ItemStack oldStack, ItemStack newStack)
        {
            if (api?.Side != EnumAppSide.Server || oldStack?.Collectible != this || newStack?.Collectible is not ItemPepperFood) return;
            var slot = new DummySlot(oldStack);
            var state = UpdateAndGetTransitionState(api.World, slot, EnumTransitionType.Perish);
            if (slot.Itemstack?.Collectible == this) PepperFreshness.Transfer(state, newStack);
        }

        public override void TryMergeStacks(ItemStackMergeOperation op)
        {
            if (op.World?.Side != EnumAppSide.Server || op.SourceSlot?.Itemstack?.Collectible != this
                || op.SinkSlot?.Itemstack?.Collectible != this)
            {
                base.TryMergeStacks(op);
                return;
            }
            var incoming = UpdateAndGetTransitionState(op.World, op.SourceSlot, EnumTransitionType.Perish);
            var current = UpdateAndGetTransitionState(op.World, op.SinkSlot, EnumTransitionType.Perish);
            if (op.SourceSlot.Itemstack?.Collectible != this || op.SinkSlot.Itemstack?.Collectible != this) return;
            var oldest = PepperFreshness.Age(incoming) > PepperFreshness.Age(current) ? op.SourceSlot : op.SinkSlot;
            var timer = oldest.Itemstack.Attributes.GetTreeAttribute("transitionstate")?.Clone();
            base.TryMergeStacks(op);
            if (op.MovedQuantity > 0 && timer != null && op.SinkSlot.Itemstack?.Collectible == this)
                op.SinkSlot.Itemstack.Attributes["transitionstate"] = timer;
        }

        public override bool MatchesForCrafting(ItemStack inputStack, IRecipeBase recipe, IRecipeIngredient ingredient)
        {
            if (!base.MatchesForCrafting(inputStack, recipe, ingredient)) return false;
            if (recipe is BarrelRecipe barrel && barrel.Output?.Code?.Domain == "peppermod"
                && (barrel.Output.Code.Path.StartsWith("pickledpepper-", StringComparison.Ordinal)
                    || barrel.Output.Code.Path.StartsWith("peppermash-", StringComparison.Ordinal)))
            {
                // Matching also runs on sealed barrels. A dummy slot would incorrectly age
                // their contents at normal speed, especially when loading an old chunk.
                var timer = inputStack.Attributes.GetTreeAttribute("transitionstate");
                if (timer == null) return true;
                return timer["freshHours"] is FloatArrayAttribute fresh && fresh.value.Length == 1
                    && timer["transitionedHours"] is FloatArrayAttribute elapsed && elapsed.value.Length == 1
                    && elapsed.value[0] < fresh.value[0];
            }
            if (recipe?.Name?.Domain != "peppermod") return true;
            bool seed = recipe.Name.Path.StartsWith("save-seed-", StringComparison.Ordinal);
            if (!seed && !recipe.Name.Path.StartsWith("bundle-", StringComparison.Ordinal)) return true;
            if (inputStack?.Collectible != this) return false;
            if (seed && Code.Path != "vegetable-" + recipe.Name.Path.Substring("save-seed-".Length)) return false;

            // The preview must not turn a player's real stack into rot while testing a recipe.
            var sample = new DummySlot(inputStack.Clone());
            var state = UpdateAndGetTransitionState(api.World, sample, EnumTransitionType.Perish);
            if (sample.Itemstack?.Collectible != this || state == null) return false;
            return seed ? state.TransitionLevel == 0 && state.TransitionedHours < state.FreshHours
                : state.TransitionedHours < state.FreshHours + state.TransitionHours;
        }

        public override GrindingProperties GetGrindingProperties(IWorldAccessor world, ItemStack stack)
        {
            var properties = base.GetGrindingProperties(world, stack);
            if (properties?.GroundStack?.ResolvedItemstack == null || !PepperCookingSystem.IsDriedPepper(stack)) return properties;

            // This is also the path for a batch ejected from a full quern.
            properties = properties.Clone();
            var ground = properties.GroundStack.ResolvedItemstack;
            var timer = stack.Attributes.GetTreeAttribute("transitionstate");
            if (timer?.Clone() is ITreeAttribute copy)
            {
                PepperFreshness.ExtendFlakeTimer(copy, ground.Collectible);
                ground.Attributes["transitionstate"] = copy;
            }
            return properties;
        }

        public override TransitionState[] UpdateAndGetTransitionStates(IWorldAccessor world, ItemSlot inslot)
        {
            if (MealSeasoning.IsFlakes(this) && inslot?.Itemstack?.Collectible == this)
                PepperFreshness.ExtendFlakeTimer(inslot.Itemstack.Attributes.GetTreeAttribute("transitionstate"), this);
            return base.UpdateAndGetTransitionStates(world, inslot);
        }

        public override void GetHeldItemInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            if (Attributes?["peppermodScoville"].Exists == true)
            {
                string shu = Math.Max(0, Attributes["peppermodScoville"].AsInt()).ToString("N0", CultureInfo.InvariantCulture);
                int count = Attributes["peppermodBundleCount"].AsInt();
                if (count > 0) dsc.AppendLine(Lang.Get("peppermod:bundle-heat", count, shu));
                else
                {
                    double heat = Math.Round(Attributes["peppermodSpice"].AsFloat(), 2);
                    double meal = Math.Round(Attributes["peppermodMealSpice"].AsFloat((float)heat), 2);
                    if (heat == 0 && meal == 0) dsc.AppendLine(Lang.Get("peppermod:scoville-units", shu));
                    else if (heat == meal) dsc.AppendLine(Lang.Get("peppermod:food-heat", shu, heat));
                    else dsc.AppendLine(Lang.Get("peppermod:food-meal-heat", shu, heat, meal));
                }
            }
            if (Code?.Path.StartsWith("vegetable-", StringComparison.Ordinal) == true)
                dsc.AppendLine(Lang.Get("peppermod:save-seed"));
            if (MealSeasoning.IsFlakes(this))
                dsc.AppendLine(Lang.Get("peppermod:cooking-seasoning", MealSeasoning.Flakes.Description));
            base.GetHeldItemInfo(inSlot, dsc, world, withDebugInfo);
        }

        public override void OnCreatedByCrafting(ItemSlot[] allInputSlots, ItemSlot outputSlot, IRecipeBase byRecipe)
        {
            base.OnCreatedByCrafting(allInputSlots, outputSlot, byRecipe);
            if (byRecipe.Name?.Domain != "peppermod" || !byRecipe.Name.Path.StartsWith("bundle-", StringComparison.Ordinal)
                || outputSlot?.Itemstack == null) return;

            // Tying is not cooking: retain the oldest pepper's exact perish timer,
            // without vanilla crafting's freshness bonus or a new random lifetime.
            ITreeAttribute oldestTimer = null;
            float oldestAge = -1;
            float temperature = 20;
            foreach (var input in allInputSlots)
            {
                if (input?.Itemstack?.Collectible is not ItemPepperFood pepper) continue;
                var state = pepper.UpdateAndGetTransitionState(api.World, input, EnumTransitionType.Perish);
                var timer = input.Itemstack?.Attributes.GetTreeAttribute("transitionstate");
                if (state == null || timer == null) continue;
                float age = PepperFreshness.Age(state);
                if (float.IsFinite(age) && age > oldestAge) { oldestAge = age; oldestTimer = timer; }
                temperature = Math.Max(temperature, pepper.GetTemperature(api.World, input.Itemstack));
            }
            if (oldestTimer != null)
            {
                outputSlot.Itemstack.Attributes["transitionstate"] = oldestTimer.Clone();
                outputSlot.Itemstack.Collectible.SetTemperature(api.World, outputSlot.Itemstack, temperature, false);
            }
        }

        public override FoodNutritionProperties GetNutritionProperties(IWorldAccessor world, ItemStack itemstack, Entity forEntity)
        {
            var nutrition = base.GetNutritionProperties(world, itemstack, forEntity);
            if (nutrition == null || nutrition.Satiety <= 0 || forEntity is not EntityPlayer player
                || this is ItemPepperBundle || Code?.Domain != "peppermod"
                || PepperSpiceSystem.ReadState(player).Heat < SpiceState.MaximumHeat) return nutrition;

            // Vanilla checks this before the bite adds heat. Meals use nutritionPropsWhenInMeal.
            var capped = nutrition.Clone();
            capped.Satiety = 0;
            capped.SaturationLossDelay = 0;
            return capped;
        }

        protected override void tryEatStop(float secondsUsed, ItemSlot slot, EntityAgent byEntity)
        {
            if (slot?.Itemstack == null || byEntity == null) return;
            ItemStack before = slot.Itemstack;
            int count = before.StackSize;
            float heat = before.Collectible.Attributes?["peppermodSpice"].AsFloat(0) ?? 0;

            // Let vanilla decide whether eating completed and apply normal food/spoilage effects.
            base.tryEatStop(secondsUsed, slot, byEntity);

            int remaining = slot.Itemstack?.Collectible == before.Collectible ? slot.Itemstack.StackSize : 0;
            if (byEntity.World.Side == EnumAppSide.Server && remaining < count && byEntity is EntityPlayer player)
            {
                PepperSpiceSystem.AddSpice(player, heat);
            }
        }
    }
}
