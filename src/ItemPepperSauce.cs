using System;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace PepperMod
{
    public class ItemPepperSauce : Item
    {
        private readonly SauceMeshCache<int> icons = new(32);

        public override void OnBeforeRender(ICoreClientAPI client, ItemStack stack, EnumItemRenderTarget target, ref ItemRenderInfo info)
        {
            base.OnBeforeRender(client, stack, target, ref info);
            var ink = client.ItemTextureAtlas[FirstTexture.Base];
            if (ink == null) return;
            int color = SauceRecipe.Color(stack);
            if (!icons.Find(ink, color, out var mesh))
            {
                client.Tesselator.TesselateItem(this, out var model);
                for (int i = 0; i < model.VerticesCount * 4; i += 4)
                {
                    model.Rgba[i] = (byte)(color >> 16);
                    model.Rgba[i+1] = (byte)(color >> 8);
                    model.Rgba[i+2] = (byte)color;
                }
                mesh = icons.Upload(client, color, model);
            }
            info.ModelRef = mesh;
        }

        public override void OnUnloaded(ICoreAPI api)
        {
            icons.Clear();
            base.OnUnloaded(api);
        }

        public override string GetHeldItemName(ItemStack stack)
        {
            var profile = SauceRecipe.Profile(stack);
            return profile == null || api?.World == null ? base.GetHeldItemName(stack)
                : Lang.Get("peppermod:sauce-name", SauceRecipe.Ingredients(api.World, profile, false));
        }

        internal static FoodNutritionProperties Nutrition(ITreeAttribute batch, float units)
        {
            if (batch == null) return null;
            return new FoodNutritionProperties {
                FoodCategory = (EnumFoodCategory)batch.GetInt("category"),
                Satiety = batch.GetFloat("sat") * units,
                Health = batch.GetFloat("health") * units,
                Intoxication = batch.GetFloat("alcohol") * units,
                Psychedelic = batch.GetFloat("psy") * units
            };
        }

        public override FoodNutritionProperties GetNutritionProperties(IWorldAccessor world, ItemStack stack, Entity forEntity)
        {
            var food = Nutrition(SauceRecipe.Profile(stack), 1);
            if (food != null && forEntity is EntityPlayer p && PepperSpiceSystem.ReadState(p).Heat >= SpiceState.MaximumHeat)
                food.Satiety = 0;
            return food;
        }

        internal static void Describe(ItemStack stack, StringBuilder info, IWorldAccessor world)
        {
            if (SauceRecipe.Profile(stack) is not { } batch) return;
            info.AppendLine(Lang.Get("peppermod:sauce-recipe", SauceRecipe.Ingredients(world, batch, true)));
            info.Append(Lang.Get("peppermod:sauce-help-dose", Math.Round(SauceRecipe.Heat(stack), 2),
                Math.Round(batch.GetFloat("sat") * SauceRecipe.Dose, 1)));
            float health = batch.GetFloat("health") * SauceRecipe.Dose;
            if (health != 0) info.Append(Lang.Get("peppermod:sauce-health", health.ToString("+0.##;-0.##;0")));
            info.AppendLine();
        }

        public override void GetHeldItemInfo(ItemSlot slot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            base.GetHeldItemInfo(slot, dsc, world, withDebugInfo);
            Describe(slot.Itemstack, dsc, world);
        }
    }
}
