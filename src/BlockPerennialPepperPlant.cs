using System;
using System.Runtime.CompilerServices;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace PepperMod
{
    public class BlockPerennialPepperPlant : Block
    {
        private const float DefaultHarvestHoldSeconds = 1.5f;
        private static readonly AssetLocation PickingSound = new AssetLocation("game", "sounds/block/leafy-picking");
        private sealed record Hold(BlockPos Position, WeakReference<BlockEntityPerennialPepperPlant> Plant, int Crop);
        private static readonly ConditionalWeakTable<IPlayer, Hold> Holds = new();

        internal int Stage => Code != null && int.TryParse(Code.Path.AsSpan(Code.Path.LastIndexOf('-') + 1), out int stage) ? stage : 1;
        internal int HarvestStage => Attributes?["perennialPepperPlant"]["harvestStage"].AsInt(8) ?? 8;
        internal string PepperType => Code.Path.Substring(5, Code.Path.LastIndexOf('-') - 5);

        public override WorldInteraction[] GetPlacedBlockInteractionHelp(IWorldAccessor world, BlockSelection selection, IPlayer player)
        {
            if (Stage != HarvestStage || selection?.Position == null
                || world.BlockAccessor.GetBlockEntity(selection.Position) is not BlockEntityPerennialPepperPlant plant
                || !plant.CanPickNow()) return Array.Empty<WorldInteraction>();
            return new[] { new WorldInteraction { ActionLangCode = "peppermod:help-harvest", MouseButton = EnumMouseButton.Right } };
        }

        public override bool OnBlockInteractStart(IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            if (byPlayer?.PlayerUID == null) return false;
            ClearHarvest(byPlayer);
            if (!IsRipeAt(world, blockSel) || !world.Claims.TryAccess(byPlayer, blockSel.Position, EnumBlockAccessFlags.Use))
                return false;

            var plant = world.BlockAccessor.GetBlockEntity(blockSel.Position) as BlockEntityPerennialPepperPlant;
            if (plant == null && world.Side == EnumAppSide.Server)
            {
                world.BlockAccessor.SpawnBlockEntity("PerennialPepperPlant", blockSel.Position);
                plant = world.BlockAccessor.GetBlockEntity(blockSel.Position) as BlockEntityPerennialPepperPlant;
            }
            if (plant == null || !plant.CanPickNow()) return false;
            Holds.AddOrUpdate(byPlayer, new Hold(blockSel.Position.Copy(), new(plant), plant.CropNumber));
            world.PlaySoundAt(PickingSound, blockSel.Position, 0, byPlayer);
            return true;
        }

        public override bool OnBlockInteractStep(float secondsUsed, IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            if (HeldPlant(world, byPlayer, blockSel) == null)
            {
                ClearHarvest(byPlayer);
                return false;
            }

            (byPlayer as IClientPlayer)?.TriggerFpAnimation(EnumHandInteract.HeldItemAttack);
            return world.Side == EnumAppSide.Client || secondsUsed < HarvestHoldSeconds();
        }

        public override void OnBlockInteractStop(float secondsUsed, IWorldAccessor world, IPlayer byPlayer, BlockSelection blockSel)
        {
            var plant = HeldPlant(world, byPlayer, blockSel);
            ClearHarvest(byPlayer);
            if (world.Side == EnumAppSide.Server && plant != null && float.IsFinite(secondsUsed) && secondsUsed >= HarvestHoldSeconds())
                plant.TryHarvest(byPlayer);
        }

        public override bool OnBlockInteractCancel(float secondsUsed, IWorldAccessor world, IPlayer byPlayer,
            BlockSelection blockSel, EnumItemUseCancelReason cancelReason)
        {
            ClearHarvest(byPlayer);
            return true;
        }

        private BlockEntityPerennialPepperPlant HeldPlant(IWorldAccessor world, IPlayer player, BlockSelection selection)
        {
            if (player == null || selection?.Position == null || !Holds.TryGetValue(player, out var hold)
                || !hold.Position.Equals(selection.Position) || !IsRipeAt(world, selection)
                || !hold.Plant.TryGetTarget(out var plant) || hold.Crop != plant.CropNumber
                || world.BlockAccessor.GetBlockEntity(selection.Position) != plant) return null;
            return plant;
        }

        private bool IsRipeAt(IWorldAccessor world, BlockSelection selection) =>
            selection?.Position != null && Stage == HarvestStage && world.BlockAccessor.GetBlock(selection.Position).BlockId == BlockId;

        internal static void ClearHarvest(IPlayer player)
        {
            if (player != null) Holds.Remove(player);
        }

        private float HarvestHoldSeconds()
        {
            float seconds = Attributes?["perennialPepperPlant"]["harvestHoldSeconds"].AsFloat(DefaultHarvestHoldSeconds)
                ?? DefaultHarvestHoldSeconds;
            return seconds > 0 && float.IsFinite(seconds) ? seconds : DefaultHarvestHoldSeconds;
        }

        public override bool CanPlaceBlock(IWorldAccessor world, IPlayer byPlayer, BlockSelection selection, ref string failureCode)
        {
            if (selection.Face != BlockFacing.UP || !CanPlantOn(world.BlockAccessor, selection.Position.DownCopy()))
            {
                failureCode = "ground";
                return false;
            }
            if (world.BlockAccessor.GetBlock(selection.Position, BlockLayersAccess.Fluid).IsLiquid())
            {
                failureCode = "fluid";
                return false;
            }
            return base.CanPlaceBlock(world, byPlayer, selection, ref failureCode);
        }

        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)
        {
            base.OnNeighbourBlockChange(world, pos, neibpos);
            if (world.Side == EnumAppSide.Server && neibpos.X == pos.X && neibpos.Z == pos.Z && neibpos.Y == pos.Y - 1
                && world.BlockAccessor.GetBlock(pos).BlockId == BlockId && !CanPlantOn(world.BlockAccessor, neibpos))
                world.BlockAccessor.BreakBlock(pos, null);
        }

        public override bool TryPlaceBlockForWorldGen(IBlockAccessor blockAccessor, BlockPos pos,
            BlockFacing onBlockFace, IRandom worldGenRand, BlockPatchAttributes attributes = null)
        {
            if (!CanPlantOn(blockAccessor, pos.DownCopy()) ||
                blockAccessor.GetBlock(pos, BlockLayersAccess.Fluid).IsLiquid()) return false;
            return base.TryPlaceBlockForWorldGen(blockAccessor, pos, onBlockFace, worldGenRand, attributes);
        }

        private static bool CanPlantOn(IBlockAccessor blocks, BlockPos pos) =>
            blocks.GetBlock(pos)?.Code?.FirstCodePart() is "soil" or "farmland" or "compost";
    }
}
