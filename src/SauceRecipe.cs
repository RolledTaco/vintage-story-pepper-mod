using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace PepperMod
{
    // A batch is described by food IDs and proportions, not references to the input stacks.
    // Normalizing the recipe lets equivalent batches made at different scales pour together.
    internal static class SauceRecipe
    {
        internal const int PerLitre = 100, Bottle = 30, Dose = 5;
        internal const string Blend = "peppermodBlend", Dressing = "peppermodDressing";
        internal static readonly AssetLocation Code = new("peppermod", "sauceportion");

        internal static bool IsMash(ItemStack stack) => stack?.Collectible?.Code is { Domain: "peppermod" } code
            && code.Path.StartsWith("peppermash-", StringComparison.Ordinal);

        internal static bool IsSauce(ItemStack stack) => stack?.Collectible is ItemPepperSauce;
        internal static ITreeAttribute Profile(ItemStack stack) => stack?.Attributes?.GetTreeAttribute(Blend);
        internal static float Heat(ItemStack stack) => Profile(stack)?.GetFloat("heat") ?? 0;
        internal static int Color(ItemStack stack) => Profile(stack)?.GetInt("rgb", 0xb83b1b) ?? 0xb83b1b;

        private static int IngredientColor(string path, EnumFoodCategory category)
        {
            // Texture atlas pixels are client-only. Use the same palette on both sides,
            // including category fallbacks for ingredients from other mods.
            if (path.Contains("mushroom")) return 0x96704c;
            if (path.Contains("blueber") || path.Contains("blackcurrant") || path.Contains("plum")) return 0x593862;
            if (path.Contains("honey") || path.Contains("yellow") || path.Contains("banana")) return 0xe3ac29;
            if (path.Contains("garlic") || path.Contains("onion")) return 0xe6cea5;
            if (path.Contains("habanero") || path.Contains("orange") || path.Contains("carrot") || path.Contains("pumpkin")) return 0xe27219;
            if (path.Contains("ghost-pepper")) return 0xae3221;
            if (path.Contains("cayenne") || path.Contains("-red") || path.Contains("tomato")) return 0xcc3b21;
            if (path.Contains("poblano")) return 0x42582d;
            if (path.Contains("serrano")) return 0x709733;
            if (path.Contains("jalapeno") || path.Contains("bell-pepper")) return 0x577926;
            return category switch {
                EnumFoodCategory.Fruit => 0xb74046, EnumFoodCategory.Dairy => 0xf6e1ba,
                EnumFoodCategory.Protein => 0x955034, EnumFoodCategory.Grain => 0xc0985d,
                EnumFoodCategory.Vegetable => 0x89a04a, _ => 0xc68848
            };
        }

        internal static ItemStack ReturnFor(IWorldAccessor world, ItemStack stack)
        {
            if (stack.Block is BlockMeal meal && meal.Attributes?["eatenBlock"].AsString() is { Length: > 0 } code)
            {
                var empty = world.GetBlock(new AssetLocation(code));
                return empty == null ? null : new ItemStack(empty, stack.StackSize);
            }
            var returned = stack.Collectible.NutritionProps?.EatenStack?.ResolvedItemstack?.Clone();
            if (returned != null) returned.StackSize *= stack.StackSize;
            return returned;
        }

        // Vanilla bowls and pie slices have no fixed nutrition on the block.
        // Evaluate the same ingredients and serving fraction used when eating them.
        private static bool DescribeMeal(IWorldAccessor world, ItemStack stack, BlockMeal meal,
            out FoodNutritionProperties food, out float portions, out float weight, out float spice, out int rgb)
        {
            food = null;
            portions = weight = spice = 0;
            rgb = 0;
            bool pie = meal is BlockPie;
            if (pie && (stack.Attributes.GetAsInt("pieSize") != 1 || meal.Code.Path.EndsWith("-raw", StringComparison.Ordinal))) return false;
            if (!pie && ReturnFor(world,stack) == null) return false;
            float servings = meal.GetQuantityServings(world,stack);
            if (!(servings > 0 && servings <= 64)) return false;
            var copy = stack.Clone();
            var contents = meal.GetNonEmptyContents(world,copy);
            if (contents == null || contents.Length == 0 || MealMeshCache.ContentsRotten(contents)) return false;
            bool count = string.IsNullOrEmpty(meal.GetRecipeCode(world,copy));
            var facts = meal.GetContentNutritionProperties(world,new DummySlot(copy),null);
            if (facts == null || facts.Length == 0) return false;
            var main = facts.MaxBy(n => n.Satiety);
            food = new FoodNutritionProperties {
                // Seasoning benefits apply when eaten, not when recycling a meal into a new sauce.
                FoodCategory = main.FoodCategory, Satiety = facts.Sum(n => n.Satiety) / MealSeasoning.For(contents).SatietyMultiplier,
                Health = facts.Sum(n => n.Health), Intoxication = facts.Sum(n => n.Intoxication),
                Psychedelic = facts.Sum(n => n.Psychedelic)
            };
            portions = servings * stack.StackSize;
            weight = portions * 4;
            spice = PepperCookingSystem.MealHeat(contents,count)/4;
            rgb = IngredientColor(contents[0].Collectible.Code.Path, main.FoodCategory);
            return float.IsFinite(food.Satiety) && float.IsFinite(food.Health) && float.IsFinite(spice);
        }

        private static bool Describe(IWorldAccessor world, ItemStack stack, out FoodNutritionProperties food,
            out float quantity, out float weight, out float spice, out int rgb)
        {
            food = null;
            quantity = weight = spice = 0;
            rgb = 0;
            if (stack?.Collectible is not { Code: { } code } obj || stack.StackSize <= 0
                || code.Path == "rot" || obj is ItemPepperBundle or BlockLiquidContainerBase) return false;
            if (obj is BlockMeal meal) return DescribeMeal(world,stack,meal,out food,out quantity,out weight,out spice,out rgb);
            spice = IsSauce(stack) ? Heat(stack) : obj.Attributes?["peppermodSpice"].AsFloat() ?? 0;
            if (!float.IsFinite(spice)) return false;
            if (IsMash(stack))
            {
                string type = code.Path.Substring("peppermash-".Length);
                var raw = world.GetItem(new AssetLocation("peppermod", "vegetable-" + type));
                food = raw?.NutritionProps;
                weight = quantity = 4 * stack.StackSize;
                spice *= .75f;
                rgb = IngredientColor(code.Path, EnumFoodCategory.Vegetable);
                return food != null;
            }

            if (obj.Attributes?["waterTightContainerProps"].Exists == true)
            {
                var props = BlockLiquidContainerBase.GetContainableProps(stack);
                if (props == null || !(props.ItemsPerLitre > 0)) return false;
                float litres = stack.StackSize / props.ItemsPerLitre;
                food = props.NutritionPropsPerLitre ?? props.NutritionPropsPerLitreWhenInMeal;
                quantity = litres;
                weight = litres * 4;
            }
            if (food == null)
            {
                food = obj.GetNutritionProperties(world, stack, null)
                    ?? obj.Attributes?["nutritionPropsWhenInMeal"].AsObject<FoodNutritionProperties>();
                if (food == null && obj.GetCombustibleProperties(world, stack, null)?.SmeltedStack?.ResolvedItemstack is { } cooked)
                    food = cooked.Collectible.GetNutritionProperties(world, cooked, null);
                quantity = stack.StackSize;
                if (weight == 0) weight = quantity;
            }
            if (food == null) return false;
            rgb = IsSauce(stack) ? Color(stack) : IngredientColor(code.Path, food.FoodCategory);
            return float.IsFinite(food.Satiety) && float.IsFinite(food.Health)
                && float.IsFinite(weight) && weight > 0;
        }

        internal static bool CanBlend(IWorldAccessor world, ItemSlot[] slots, int limit)
        {
            int portions = 0;
            foreach (var slot in slots)
            {
                if (slot?.Itemstack is not { } stack) continue;
                if (!Describe(world, stack, out _, out _, out _, out _, out _)) return false;
                if (IsMash(stack)) portions += stack.StackSize;
            }
            return portions > 0 && portions <= limit;
        }

        private static int Gcd(int a, int b)
        {
            while (b > 0) (a, b) = (b, a % b);
            return a;
        }

        internal static ItemStack BlendPot(IWorldAccessor world, ItemSlot[] slots, int limit)
        {
            if (!CanBlend(world, slots, limit) || world.GetItem(Code) is not ItemPepperSauce item) return null;
            var ingredients = slots.Where(s => s?.Itemstack != null).Select(s => s.Itemstack)
                .GroupBy(s => (s.Class, s.Collectible.Code))
                .OrderByDescending(g => IsMash(g.First())).ThenBy(g => g.Key.Code.ToString(), StringComparer.Ordinal).ToArray();
            var result = new ItemStack(item, 0);
            var batch = new TreeAttribute();
            int count = 0, gcd = 0;
            double red = 0, green = 0, blue = 0, heat = 0, mass = 0, sat = 0, health = 0, alcohol = 0, psychedelic = 0;
            var categories = new Dictionary<EnumFoodCategory, double>();
            foreach (var group in ingredients)
            {
                int amount = 0;
                foreach (var stack in group)
                {
                    if (!Describe(world, stack, out var food, out float n, out float weight, out float spice, out int rgb)) return null;
                    if (IsMash(stack)) result.StackSize += stack.StackSize * Bottle;
                    amount += stack.StackSize;
                    red += weight * (rgb >> 16 & 255);
                    green += weight * (rgb >> 8 & 255);
                    blue += weight * (rgb & 255);
                    heat += weight * spice;
                    mass += weight;
                    double energy = n * food.Satiety;
                    categories[food.FoodCategory] = categories.GetValueOrDefault(food.FoodCategory) + energy;
                    sat += energy;
                    health += n * food.Health;
                    alcohol += n * food.Intoxication;
                    psychedelic += n * food.Psychedelic;
                }
                gcd = Gcd(gcd, amount);
                batch.SetString("id" + count, group.Key.Code.ToString());
                batch.SetBool("block" + count, group.Key.Class == EnumItemClass.Block);
                batch.SetInt("n" + count, amount);
                count++;
            }
            batch.SetInt("count", count);
            for (int i = 0; i < count; i++) batch.SetInt("n" + i, batch.GetInt("n" + i) / gcd);
            int Channel(double value) => Math.Clamp((int)Math.Round(value / mass), 0, 255);
            float Rate(double value) => double.IsFinite(value) ? (float)Math.Round(value / result.StackSize, 6) : 0;
            batch.SetInt("rgb", Channel(red) << 16 | Channel(green) << 8 | Channel(blue));
            batch.SetFloat("heat", (float)Math.Round(Math.Clamp(heat / mass, 0, 100), 2));
            batch.SetFloat("sat", Rate(sat * .75));
            batch.SetFloat("health", Rate(health));
            batch.SetFloat("alcohol", Rate(alcohol));
            batch.SetFloat("psy", Rate(psychedelic));
            batch.SetInt("category", (int)categories.MaxBy(pair => pair.Value).Key);
            result.Attributes[Blend] = batch;
            return result;
        }

        internal static string Ingredients(IWorldAccessor world, ITreeAttribute batch, bool amounts)
        {
            if (batch == null) return "";
            var names = new List<string>();
            for (int i = 0; i < Math.Min(4, batch.GetInt("count")); i++)
            {
                string id = batch.GetString("id" + i);
                if (string.IsNullOrWhiteSpace(id)) continue;
                var code = new AssetLocation(id);
                bool block = batch.GetBool("block" + i);
                if (!amounts && code.Domain == "peppermod" && code.Path.StartsWith("peppermash-", StringComparison.Ordinal))
                    code = new AssetLocation("peppermod", "vegetable-" + code.Path.Substring("peppermash-".Length));
                CollectibleObject food = block ? world.GetBlock(code) : world.GetItem(code);
                string name = food is BlockPie ? Lang.Get("peppermod:sauce-pie") : food is BlockMeal ? Lang.Get("peppermod:sauce-meal")
                    : food == null || food is ItemPepperSauce ? Lang.Get(code.Domain + ":" + (block ? "block-" : "item-") + code.Path)
                    : new ItemStack(food).GetName();
                if (amounts)
                {
                    int n = batch.GetInt("n" + i);
                    float perLitre = food?.Attributes?["waterTightContainerProps"]["itemsPerLitre"].AsFloat() ?? 0;
                    name = perLitre > 0 ? Lang.Get("peppermod:sauce-liquid", Math.Round(1000d*n/perLitre, 1), name)
                        : n + "x " + name;
                }
                names.Add(name);
            }
            return string.Join(amounts ? ", " : " + ", names);
        }
    }
}
