using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace PepperMod
{
    public class PepperCookingSystem : ModSystem
    {
        private const string PatchId = "peppermod.cooking";
        private static readonly object PatchLock = new object();
        private static int activeInstances;
        private Harmony harmony;

        public override void Start(ICoreAPI api)
        {
            lock (PatchLock)
            {
                if (harmony != null) return;
                harmony = new Harmony(PatchId);
                if (activeInstances++ > 0) return;
                InstallPatches(api?.Logger);
            }
        }

        private void InstallPatches(ILogger logger)
        {
            void Install(Type owner, string name, Type result, Type[] signature, HarmonyMethod after,
                HarmonyMethod before = null, HarmonyMethod transpiler = null)
            {
                try
                {
                    var method = AccessTools.DeclaredMethod(owner, name, signature);
                    if (method == null || method.ReturnType != result || method.IsStatic || method.ContainsGenericParameters)
                    {
                        logger?.Warning("Pepper Mod: {0}.{1} changed; skipping that cooking integration.", owner.Name, name);
                        return;
                    }
                    harmony.Patch(method, prefix: before, postfix: after, transpiler: transpiler);
                }
                catch (Exception ex)
                {
                    logger?.Warning("Pepper Mod: skipped {0}.{1}: {2}", owner.Name, name, ex.Message);
                }
            }

            Install(typeof(GridRecipe), nameof(GridRecipe.Matches), typeof(bool),
                new[] { typeof(IPlayer), typeof(IWorldAccessor), typeof(ItemSlot[]), typeof(int) },
                new HarmonyMethod(typeof(PepperCookingSystem), nameof(RequireSingleInput)));
            Install(typeof(BlockEntityOven), "IncrementallyBake", typeof(void),
                new[] { typeof(float), typeof(int) }, null,
                new HarmonyMethod(typeof(PepperCookingSystem), nameof(CheckOvenInput)));
            Install(typeof(BlockMeal), nameof(BlockMeal.Consume), typeof(float),
                new[] { typeof(IWorldAccessor), typeof(IPlayer), typeof(ItemSlot), typeof(ItemStack[]), typeof(float), typeof(bool) },
                new HarmonyMethod(typeof(PepperCookingSystem), nameof(AfterMealConsumed)),
                transpiler: new HarmonyMethod(typeof(MealSeasoning), nameof(MealSeasoning.ExtendDelay)));
            Install(typeof(BlockMeal), nameof(BlockMeal.GetContentNutritionFacts), typeof(string),
                new[] { typeof(IWorldAccessor), typeof(ItemSlot), typeof(ItemStack[]), typeof(EntityAgent), typeof(bool), typeof(float), typeof(float) },
                new HarmonyMethod(typeof(PepperCookingSystem), nameof(AppendMealSpice)));
            Install(typeof(EntityBehaviorBodyTemperature), "updateBodyTemperature", typeof(void), Type.EmptyTypes,
                null, transpiler: new HarmonyMethod(typeof(InternalWarmth), nameof(InternalWarmth.AdjustColdLoss)));
            Install(typeof(BlockEntityQuern), "grindInput", typeof(void), Type.EmptyTypes,
                new HarmonyMethod(typeof(PepperGrindingPatch), nameof(PepperGrindingPatch.After)),
                new HarmonyMethod(typeof(PepperGrindingPatch), nameof(PepperGrindingPatch.Before)));
            foreach (string method in new[] { nameof(BlockEntityGroundStorage.GetSelectionBoxes), nameof(BlockEntityGroundStorage.GetCollisionBoxes) })
                Install(typeof(BlockEntityGroundStorage), method, typeof(Cuboidf[]), Type.EmptyTypes,
                    new HarmonyMethod(typeof(BottleStorage), nameof(BottleStorage.AlignBoxes)));
            SauceCooking.Install(harmony, logger);
        }

        // Shapeless matching coalesces stacks by code before checking their age. Only narrow
        // already successful matches, so other mods' recipe vetoes are always respected.
        private static void RequireSingleInput(GridRecipe __instance, ItemSlot[] __2, ref bool __result)
        {
            if (!__result || __instance.Name?.Domain != "peppermod") return;
            string name = __instance.Name.Path;
            if (!name.StartsWith("save-seed-", StringComparison.Ordinal)
                && !name.StartsWith("bundle-untie-", StringComparison.Ordinal)) return;
            int count = 0;
            foreach (var slot in __2)
                if (slot?.Empty == false) count++;
            __result = count == 1;
        }

        // The oven calculates its result before CarryOverFreshness can replace an expired
        // input with rot. Resolve elapsed perish time first, only for pepper slots.
        private static bool CheckOvenInput(BlockEntityOven __instance, int __1)
        {
            var slot = __instance.Inventory[__1];
            if (slot?.Itemstack?.Collectible is not ItemPepperFood food || __instance.Api?.Side != EnumAppSide.Server)
                return true;
            var world = __instance.Api.World;
            var timer = slot.Itemstack.Attributes.GetTreeAttribute("transitionstate");
            if (timer != null && world.Calendar.TotalHours - timer.GetDouble("lastUpdatedTotalHours") < .05) return true;
            food.UpdateAndGetTransitionState(world, slot, EnumTransitionType.Perish);
            return slot.Itemstack?.Collectible == food;
        }

        private static readonly string[] Preparations = { "vegetable-", "preparedpepper-baked-", "preparedpepper-dried-", "pickledpepper-" };

        public override void AssetsFinalize(ICoreAPI api)
        {
            if (api.Side != EnumAppSide.Server) return;
            foreach (var recipe in api.GetCookingRecipes()) AddVegetables(recipe, api.World);
        }

        private static string Filling(string path)
        {
            if (path.StartsWith("preparedpepper-baked-", StringComparison.Ordinal)) return "charred";
            if (path.EndsWith("-bell-pepper-orange", StringComparison.Ordinal)) return "orange";
            if (path.EndsWith("-banana-pepper", StringComparison.Ordinal) || path.EndsWith("-bell-pepper-yellow", StringComparison.Ordinal)) return "yellow";
            if (path.EndsWith("-habanero", StringComparison.Ordinal) || path.EndsWith("-ghost-pepper", StringComparison.Ordinal)
                || path.EndsWith("-cayenne", StringComparison.Ordinal) || path.EndsWith("-bell-pepper-red", StringComparison.Ordinal)) return "red";
            return "green";
        }

        // Recipes are already resolved here. Match native slots, not array indexes that other patches can shift.
        public static void AddVegetables(CookingRecipe recipe, IWorldAccessor world)
        {
            if (recipe?.Ingredients == null || recipe.Code is not
                ("meatystew" or "vegetablestew" or "soup" or "scrambledeggs" or "porridge")) return;
            foreach (var slot in recipe.Ingredients)
            {
                if (slot?.Code is not ("vegetable-base" or "vegetable-base2" or "vegetable-base3" or "vegetable-base4"
                    or "vegetable-extra" or "vegetable-extra2")) continue;
                string element = slot.ValidStacks?.FirstOrDefault(s => s?.Code?.Domain == "game"
                    && s.Code.Path == "vegetable-carrot" && s.Type == EnumItemClass.Item)?.ShapeElement;
                if (string.IsNullOrEmpty(element)) continue;

                var stacks = new List<CookingRecipeStack>(slot.ValidStacks);
                foreach (string prefix in Preparations)
                foreach (string type in PepperVarieties.Fruits)
                {
                    var code = new AssetLocation("peppermod", prefix + type);
                    if (stacks.Any(s => s.Code == code) || world.GetItem(code) is not ItemPepperFood item) continue;
                    stacks.Add(new CookingRecipeStack {
                        Code = code, Type = EnumItemClass.Item, StackSize = 1, ResolvedItemstack = new ItemStack(item),
                        ShapeElement = element, TextureMapping = new[] { "vegetable", "peppermod-" + Filling(code.Path) }
                    });
                }
                if (stacks.Count != slot.ValidStacks.Length) slot.ValidStacks = stacks.ToArray();
            }
        }

        public static void ConfigureFood(ItemPepperFood food)
        {
            if (food.Code?.Domain != "peppermod") return;
            string path = food.Code.Path;
            if (!Preparations.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal)
                && PepperVarieties.Fruits.Contains(path.Substring(prefix.Length)))) return;

            food.Attributes = food.Attributes?.Clone() ?? new JsonObject(new JObject());
            bool dilute = path.StartsWith("vegetable-", StringComparison.Ordinal)
                || path.StartsWith("pickledpepper-", StringComparison.Ordinal);
            food.Attributes.Token["peppermodMealSpice"] = food.Attributes["peppermodSpice"].AsFloat() * (dilute ? .5f : 1);
            food.Attributes.Token["inPieProperties"] = new JObject {
                ["texture"] = "peppermod:block/food/pie/pepper-" + Filling(path),
                ["partType"] = "Filling", ["mixingCodes"] = new JArray("potpie")
            };
        }

        public static bool IsDriedPepper(ItemStack stack) => stack?.Collectible is ItemPepperFood
            && stack.Collectible.Code?.Domain == "peppermod"
            && stack.Collectible.Code.Path.StartsWith("preparedpepper-dried-", StringComparison.Ordinal)
            && PepperVarieties.Fruits.Contains(stack.Collectible.Code.Path.Substring("preparedpepper-dried-".Length));

        public static float MealHeat(ItemStack[] contents, bool useStackSize)
        {
            if (contents == null || MealMeshCache.ContentsRotten(contents)) return 0;
            MealSeasoning.For(contents, out var dressing);
            double heat = dressing?.GetFloat("heat") ?? 0;
            foreach (var stack in contents)
            {
                if (stack?.Collectible is not ItemPepperFood food || stack.StackSize <= 0) continue;
                float dose = food.Attributes?["peppermodMealSpice"].AsFloat(0) ?? 0;
                if (float.IsFinite(dose) && dose > 0) heat += dose * (useStackSize ? (double)stack.StackSize : 1);
            }
            return (float)Math.Min(heat, float.MaxValue);
        }

        public static float ConsumedHeat(float heatPerServing, float before, float after)
        {
            if (!float.IsFinite(heatPerServing) || !float.IsFinite(before) || !float.IsFinite(after)
                || heatPerServing <= 0 || before <= 0 || after < 0 || after >= before) return 0;
            return heatPerServing * Math.Min(1, before - after);
        }

        public static void AfterMealConsumed(BlockMeal __instance, IWorldAccessor world, IPlayer eatingPlayer,
            ItemStack[] contentStacks, float remainingServings, bool mulwithStackSize, float __result)
        {
            if (world.Side != EnumAppSide.Server || eatingPlayer?.Entity == null) return;
            float total = MealHeat(contentStacks, mulwithStackSize);
            float heat = ConsumedHeat(total, remainingServings, __result);
            if (heat <= 0) return;
            PepperSpiceSystem.AddSpice(eatingPlayer.Entity, heat);
            // Vanilla measures a pie in whole pies, but serves a quarter at a time.
            float serving = __instance is BlockPie ? .25f : 1;
            InternalWarmth.FromMeal(total * serving, (remainingServings - __result) / serving).Apply(eatingPlayer.Entity);
        }

        public static void AppendMealSpice(IWorldAccessor __0, ItemSlot inSlotorFirstSlot, ItemStack[] contentStacks, bool mulWithStacksize, float nutritionMul, ref string __result)
        {
            __result += MealSeasoning.Description(__0, contentStacks);
            float heat = MealHeat(contentStacks, mulWithStacksize);
            bool pie = inSlotorFirstSlot?.Itemstack?.Collectible is BlockPie;
            if (heat > 0 && float.IsFinite(nutritionMul) && nutritionMul > 0)
            {
                float perServing = heat * (pie ? .25f : 1);
                string spice = Lang.Get(pie ? "peppermod:pie-spice" : "peppermod:meal-spice", Math.Round(perServing, 2));
                var warmth = InternalWarmth.FromMeal(perServing, 1);
                __result += (warmth.Percent > 0
                    ? Lang.Get("peppermod:meal-warmth", spice, warmth.Percent, warmth.Duration / 60) : spice) + "\n";
            }
        }

        public override void Dispose()
        {
            lock (PatchLock)
            {
                if (harmony != null && --activeInstances == 0) harmony.UnpatchAll(PatchId);
                harmony = null;
            }
            base.Dispose();
        }
    }

    public static class PepperGrindingPatch
    {
        public sealed class Snapshot
        {
            public ItemStack Input;
            public int InputCount;
            public ItemStack Output;
            public int OutputCount;
            public ITreeAttribute OldestTimer;
        }

        public static bool Before(BlockEntityQuern __instance, out Snapshot __state)
        {
            __state = null;
            var input = __instance.InputSlot;
            if (!PepperCookingSystem.IsDriedPepper(input?.Itemstack)) return true;
            var world = __instance.Api?.World;
            if (world?.Side != EnumAppSide.Server) return true;
            var inputState = input.Itemstack.Collectible.UpdateAndGetTransitionState(world, input, EnumTransitionType.Perish);
            if (!PepperCookingSystem.IsDriedPepper(input.Itemstack)) return false;

            var output = __instance.OutputSlot;
            ITreeAttribute timer = input.Itemstack.Attributes.GetTreeAttribute("transitionstate");
            if (output.Itemstack?.Collectible.Code == input.Itemstack.Collectible.GrindingProps?.GroundStack?.Code)
            {
                var outputState = output.Itemstack.Collectible.UpdateAndGetTransitionState(world, output, EnumTransitionType.Perish);
                if (output.Itemstack?.Collectible.Code == input.Itemstack.Collectible.GrindingProps?.GroundStack?.Code
                    && PepperFreshness.Age(outputState) > PepperFreshness.Age(inputState))
                    timer = output.Itemstack?.Attributes.GetTreeAttribute("transitionstate");
            }
            // 1.22's quern merges a full batch even if only part of it fits.
            if (output.Itemstack?.Collectible.Code == input.Itemstack.Collectible.GrindingProps?.GroundStack?.Code)
            {
                int remaining = output.Itemstack.Collectible.MaxStackSize - output.StackSize;
                if (remaining > 0 && remaining < input.Itemstack.Collectible.GrindingProps.GroundStack.StackSize) return false;
            }
            __state = new Snapshot {
                Input = input.Itemstack, InputCount = input.StackSize,
                Output = output.Itemstack, OutputCount = output.StackSize,
                OldestTimer = timer?.Clone() as ITreeAttribute
            };
            return true;
        }

        public static void After(BlockEntityQuern __instance, Snapshot __state)
        {
            if (__state == null || __state.OldestTimer == null) return;
            int left = ReferenceEquals(__instance.InputSlot.Itemstack, __state.Input) ? __instance.InputSlot.StackSize : 0;
            var output = __instance.OutputSlot;
            if (left >= __state.InputCount || output.Itemstack == null) return;
            if (output.Itemstack.Collectible.Code != __state.Input.Collectible.GrindingProps?.GroundStack?.Code) return;
            // No output growth means the quern ejected this batch; its timer was copied by GetGrindingProperties.
            if (ReferenceEquals(output.Itemstack, __state.Output) && output.StackSize <= __state.OutputCount) return;
            PepperFreshness.ExtendFlakeTimer(__state.OldestTimer, output.Itemstack.Collectible);
            output.Itemstack.Attributes["transitionstate"] = __state.OldestTimer;
            output.MarkDirty();
        }

    }
}
