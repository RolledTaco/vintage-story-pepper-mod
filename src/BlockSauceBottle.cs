using System;
using System.Text;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.GameContent;

namespace PepperMod
{
    public partial class BlockSauceBottle : BlockLiquidContainerTopOpened
    {
        public override void OnLoaded(ICoreAPI api)
        {
            base.OnLoaded(api);
            HeldPriorityInteract = true;
        }

        public override float DrinkPortionSize => (float)SauceRecipe.Dose / SauceRecipe.PerLitre;

        public override float GetContainingTransitionModifierContained(IWorldAccessor world, ItemSlot inSlot, EnumTransitionType type)
        {
            if (type == EnumTransitionType.Perish && inSlot?.Itemstack != null
                && SauceRecipe.IsSauce(GetContent(inSlot.Itemstack))) return 0;
            return base.GetContainingTransitionModifierContained(world, inSlot, type);
        }

        public override ItemStack[] GetContents(IWorldAccessor world, ItemStack container)
        {
            var contents = base.GetContents(world, container);
            // Native transfer and drinking can read the liquid directly, with no inventory
            // tick after loading a shelf. Advance only the clock, never the elapsed age.
            if (contents is { Length: > 0 } && SauceRecipe.IsSauce(contents[0])
                && contents[0].Attributes.GetTreeAttribute("transitionstate") is { } timer
                && world?.Calendar is { } calendar && timer.GetDouble("lastUpdatedTotalHours") < calendar.TotalHours)
                timer.SetDouble("lastUpdatedTotalHours", calendar.TotalHours);
            return contents;
        }

        public override int TryPutLiquid(ItemStack containerStack, ItemStack liquidStack, float desiredLitres)
        {
            if (!SauceRecipe.IsSauce(liquidStack)) return base.TryPutLiquid(containerStack, liquidStack, desiredLitres);
            if (!(desiredLitres > 0) || liquidStack.StackSize < 1) return 0;
            // The base empty-container path returns the requested amount even for
            // a smaller source. Never charge a partial bottle for a full one.
            float request = Math.Min(Math.Min(desiredLitres, CapacityLitres), (float)liquidStack.StackSize / SauceRecipe.PerLitre);
            return base.TryPutLiquid(containerStack, liquidStack, request);
        }

        public override void GetHeldItemInfo(ItemSlot slot, StringBuilder dsc, IWorldAccessor world, bool withDebugInfo)
        {
            // The default food tooltip quotes the entire bottle as one bite. The
            // native drinking code actually takes one dose, or the remaining liquid.
            if (SauceRecipe.IsSauce(GetContent(slot.Itemstack)) && !withDebugInfo)
            {
                GetContentInfo(slot, dsc, world);
                dsc.AppendLine(Lang.Get("peppermod:sauce-season-hint", MealSeasoning.Sauce.Description));
            }
            else base.GetHeldItemInfo(slot, dsc, world, withDebugInfo);
            dsc.AppendLine(Lang.Get("peppermod:label-hint"));
        }

        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot)
        {
            var help = base.GetHeldInteractionHelp(inSlot);
            foreach (var action in help)
            {
                if (action.HotKeyCode != "ctrl" || action.ActionLangCode != "heldhelp-empty") continue;
                action.ActionLangCode = "peppermod:label-open";
                action.ShouldApply = null;
            }
            return help;
        }

        public override void GetContentInfo(ItemSlot inSlot, StringBuilder dsc, IWorldAccessor world)
        {
            var content = GetContent(inSlot.Itemstack);
            if (!SauceRecipe.IsSauce(content))
            {
                base.GetContentInfo(inSlot, dsc, world);
                return;
            }
            string key = content.StackSize == SauceRecipe.Dose ? "peppermod:sauce-in-bottle-one" : "peppermod:sauce-in-bottle";
            dsc.AppendLine(Lang.Get(key, content.StackSize * 10, content.StackSize / (double)SauceRecipe.Dose));
            ItemPepperSauce.Describe(content, dsc, world);
        }

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel,
            EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            // Consume Ctrl on both sides before the liquid container can spill or drink.
            if (byEntity.Controls.CtrlKey)
            {
                handling = EnumHandHandling.PreventDefault;
                byEntity.Attributes.SetBool(MealSeasoning.Interacting, true);
                if (firstEvent && byEntity.Api is ICoreClientAPI client)
                    client.ModLoader.GetModSystem<LabelSystem>()?.RequestEdit(client);
                return;
            }
            if (MealSeasoning.TryInteract(slot, byEntity, blockSel, ref handling)) return;
            base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
        }

        public override bool OnHeldInteractStep(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            return !byEntity.Attributes.GetBool(MealSeasoning.Interacting) && base.OnHeldInteractStep(secondsUsed, slot, byEntity, blockSel, entitySel);
        }

        public override void OnHeldInteractStop(float secondsUsed, ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel, EntitySelection entitySel)
        {
            if (!byEntity.Attributes.GetBool(MealSeasoning.Interacting)) base.OnHeldInteractStop(secondsUsed, slot, byEntity, blockSel, entitySel);
            byEntity.Attributes.RemoveAttribute(MealSeasoning.Interacting);
        }
    }
}
