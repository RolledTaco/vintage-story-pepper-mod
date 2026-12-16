using System;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace PepperMod
{
    public class BlockEntityHangingPepperBundle : BlockEntity
    {
        private ItemStack contents;
        private double lastCheckHour;
        private bool checkSupport = true;

        public override void Initialize(ICoreAPI api)
        {
            base.Initialize(api);
            if (api.Side == EnumAppSide.Server) RegisterGameTickListener(OnTick, 10000, api.World.Rand.Next(10000));
        }

        public override void OnBlockPlaced(ItemStack byItemStack = null)
        {
            base.OnBlockPlaced(byItemStack);
            if (byItemStack?.Item is not ItemPepperBundle) return;
            contents = byItemStack.Clone();
            contents.StackSize = 1;
            lastCheckHour = Api.World.Calendar.TotalHours;
            MarkDirty(true);
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            base.FromTreeAttributes(tree, worldAccessForResolve);
            contents = tree.GetItemstack("bundle");
            if (contents?.ResolveBlockOrItem(worldAccessForResolve) == false) contents = null;
            lastCheckHour = tree.GetDouble("lastCheckHour", worldAccessForResolve.Calendar.TotalHours);
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetItemstack("bundle", contents);
            tree.SetDouble("lastCheckHour", lastCheckHour);
        }

        private void UpdateContents()
        {
            if (Api?.Side != EnumAppSide.Server || contents == null) return;
            double now = Api.World.Calendar.TotalHours;
            if (!double.IsFinite(now)) return;
            if (!double.IsFinite(lastCheckHour) || now < lastCheckHour) lastCheckHour = now;
            double hours = now - lastCheckHour;
            if (hours <= 0) return;
            var previous = contents.Item;
            contents = ItemPepperBundle.AdvanceHanging(Api, contents, hours);
            lastCheckHour = now;
            // The client derives the countdown from the last authoritative timestamp.
            // The saved timestamp also replays elapsed time on reload, including unloaded hours.
            if (contents?.Item is ItemPepperBundle item && previous != item)
            {
                var block = Api.World.GetBlock(new AssetLocation(item.Code.Domain, "hanging" + item.Code.Path));
                if (block?.Id > 0 && block.Id != Block.Id)
                {
                    Api.World.BlockAccessor.ExchangeBlock(block.Id, Pos);
                }
            }
        }

        private void OnTick(float dt)
        {
            if (Api?.Side != EnumAppSide.Server) return;
            // Neighbour changes handle a removed beam immediately. Also verify once on chunk load.
            if (checkSupport)
            {
                checkSupport = false;
                if (Block is BlockHangingPepperBundle hanging && !hanging.CanStayAt(Api.World, Pos))
                {
                    Api.World.BlockAccessor.BreakBlock(Pos, null);
                    return;
                }
            }
            if (contents?.Item is ItemPepperBundle item)
            {
                double elapsed = Api.World.Calendar.TotalHours - lastCheckHour;
                double interval = item.Variant["state"] == "dried" ? 6 : 1;
                if (elapsed >= 0 && elapsed < interval && (item.Variant["state"] == "dried"
                    || elapsed + contents.Attributes.GetDouble(ItemPepperBundle.ProgressKey) < item.DryingHours)) return;
            }
            UpdateContents();
            if (contents?.Item is not ItemPepperBundle) DropAndRemove();
        }

        public ItemStack GetContents()
        {
            UpdateContents();
            return contents?.Clone();
        }

        public bool TryTake(IPlayer player)
        {
            if (Api.Side != EnumAppSide.Server || !Api.World.Claims.TryAccess(player, Pos, EnumBlockAccessFlags.BuildOrBreak)) return false;
            UpdateContents();
            if (contents == null) return false;
            var taken = contents;
            contents = null;
            Api.World.BlockAccessor.SetBlock(0, Pos);
            if (!player.InventoryManager.TryGiveItemstack(taken)) SpawnDrop(taken);
            return true;
        }

        private void DropAndRemove()
        {
            var dropped = contents;
            contents = null;
            Api.World.BlockAccessor.SetBlock(0, Pos);
            if (dropped != null) SpawnDrop(dropped);
        }

        private void SpawnDrop(ItemStack stack) => Api.World.SpawnItemEntity(stack,
            new Vec3d(Pos.X + .5, Pos.Y + .5, Pos.Z + .5), new Vec3d(0, -.02, 0));

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
        {
            base.GetBlockInfo(forPlayer, dsc);
            if (contents?.Item is not ItemPepperBundle item || item.Variant["state"] == "dried") return;
            double elapsed = Math.Max(0, Api.World.Calendar.TotalHours - lastCheckHour);
            var sample = new DummySlot(contents.Clone());
            sample.Itemstack.Attributes.GetTreeAttribute("transitionstate")?.SetDouble("lastUpdatedTotalHours", Api.World.Calendar.TotalHours);
            var state = item.UpdateAndGetTransitionState(Api.World, sample, EnumTransitionType.Perish);
            double rate = Math.Max(0, item.GetTransitionRateMul(Api.World, sample, EnumTransitionType.Perish)) * .5;
            if (sample.Itemstack?.Item != item || state != null && state.TransitionedHours + elapsed * rate >= state.FreshHours)
            {
                dsc.AppendLine(Lang.Get("peppermod:bundle-spoiling"));
                return;
            }
            double remaining = Math.Max(0, item.DryingHours - contents.Attributes.GetDouble(ItemPepperBundle.ProgressKey) - elapsed);
            if (state != null && state.TransitionedHours + (elapsed + remaining) * rate >= state.FreshHours)
                dsc.AppendLine(Lang.Get("peppermod:bundle-risk"));
            dsc.AppendLine(Lang.Get("peppermod:bundle-drying-hours", Math.Ceiling(remaining)));
        }
    }
}
