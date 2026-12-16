using System;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace PepperMod
{
    public class ItemPepperSeeds : Item
    {
        public override WorldInteraction[] GetHeldInteractionHelp(ItemSlot inSlot) =>
            new[] { new WorldInteraction { ActionLangCode = "peppermod:help-plant", MouseButton = EnumMouseButton.Right } }
                .Concat(base.GetHeldInteractionHelp(inSlot) ?? Array.Empty<WorldInteraction>()).ToArray();

        public override void OnHeldInteractStart(ItemSlot slot, EntityAgent byEntity, BlockSelection blockSel,
            EntitySelection entitySel, bool firstEvent, ref EnumHandHandling handling)
        {
            // GroundStorable uses the remappable interaction modifier, not the movement action Sneak.
            if (blockSel?.Position == null || byEntity is not EntityPlayer player || player.Controls?.ShiftKey == true)
            {
                base.OnHeldInteractStart(slot, byEntity, blockSel, entitySel, firstEvent, ref handling);
                return;
            }

            handling = EnumHandHandling.PreventDefault;
            if (!firstEvent || player.World.Side != EnumAppSide.Server || player.Player == null) return;
            if (!TryPlant(player.World, player.Player, slot, blockSel, out string reason)
                && reason != null && reason != "claimed" && player.Player is IServerPlayer serverPlayer)
            {
                string key = "peppermod:plant-" + reason;
                serverPlayer.SendIngameError(key, Lang.GetL(serverPlayer.LanguageCode, key));
            }
        }

        public bool TryPlant(IWorldAccessor world, IPlayer player, ItemSlot slot, BlockSelection ground, out string reason)
        {
            reason = null;
            if (world.Side != EnumAppSide.Server || player == null || ground?.Position == null || slot?.Empty != false
                || slot.Itemstack.Item != this || !Code.Path.StartsWith("seeds-", StringComparison.Ordinal)) return false;
            if (ground.Face != BlockFacing.UP) { reason = "face"; return false; }

            if (!world.Claims.TryAccess(player, ground.Position, EnumBlockAccessFlags.BuildOrBreak))
            {
                reason = "claimed";
                return false;
            }

            string type = PepperVarieties.PlantFor(Code.Path.Substring("seeds-".Length), world.Rand);
            if (world.GetBlock(new AssetLocation(Code.Domain, "crop-" + type + "-1")) is not BlockPerennialPepperPlant plant
                || plant.BlockId == 0) { reason = "missing"; return false; }

            var selection = ground.Clone();
            selection.Position = ground.Position.UpCopy();
            selection.DidOffset = true;
            if (!plant.TryPlaceBlock(world, player, slot.Itemstack, selection, ref reason)
                || world.BlockAccessor.GetBlock(selection.Position).BlockId != plant.BlockId)
            {
                if (reason is not ("ground" or "fluid" or "claimed")) reason = "space";
                return false;
            }

            if (player.WorldData.CurrentGameMode != EnumGameMode.Creative)
            {
                slot.TakeOut(1);
                slot.MarkDirty();
            }

            world.BlockAccessor.TriggerNeighbourBlockUpdate(selection.Position);
            if (plant.Sounds?.Place != null) world.PlaySoundAt(plant.Sounds.Place, selection.Position, 0);
            return true;
        }
    }
}
