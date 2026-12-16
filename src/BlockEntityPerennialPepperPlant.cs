using System;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace PepperMod
{
    public class BlockEntityPerennialPepperPlant : BlockEntity
    {
        private const int SampleBudget = 24;
        private PepperGrowth growth;
        private PepperSeason season;
        private bool configured;
        private double lastGrowthHour = double.NaN;
        private int lastWinter = int.MinValue;
        private bool legacy;
        private double cachedHour = double.NaN;
        private float cachedTemperature;
        private long nextGreenhouseHint;
        private bool greenhouseHint;
        internal int CropNumber { get; private set; }
        private JsonObject Config => Block.Attributes?["perennialPepperPlant"];
        private BlockPerennialPepperPlant Plant => Block as BlockPerennialPepperPlant;

        public override void Initialize(ICoreAPI api)
        {
            base.Initialize(api);
            Configure();
            if (api.Side != EnumAppSide.Server) return;
            if (!double.IsFinite(lastGrowthHour)) lastGrowthHour = api.World.Calendar.TotalHours;
            RegisterGameTickListener(OnGameTick, 10000, api.World.Rand.Next(10000));
        }

        private void Configure()
        {
            if (configured || Plant == null) return;
            configured = true;
            season = new PepperSeason(Config, Plant.PepperType);
            growth.Stage = Plant.Stage;
            if (legacy && growth.Stage != season.Bare) growth.WakeStage = 0;
            if (growth.Stage == season.Bare && (growth.WakeStage <= 0 || growth.WakeStage == season.Bare))
                growth.WakeStage = season.Picked;
        }

        public override void FromTreeAttributes(ITreeAttribute tree, IWorldAccessor worldAccessForResolve)
        {
            base.FromTreeAttributes(tree, worldAccessForResolve);
            configured = false;
            lastGrowthHour = tree.GetDouble("lastGrowthHour", double.NaN);
            lastWinter = tree.GetInt("pepperLastWinter", int.MinValue);
            legacy = !tree.HasAttribute("pepperProgress") || tree.GetBool("pepperLegacyInterval");
            double fraction = tree.GetDouble("pepperProgress");
            double cold = tree.GetDouble("pepperColdHours");
            growth = new PepperGrowth {
                Progress = double.IsFinite(fraction) ? Math.Clamp(fraction, 0, 1) : 0,
                ColdHours = double.IsFinite(cold) ? Math.Max(0, cold) : 0,
                WakeStage = Math.Clamp(tree.GetInt("stageBeforeDormancy"), 0, 11)
            };
        }

        public override void ToTreeAttributes(ITreeAttribute tree)
        {
            base.ToTreeAttributes(tree);
            tree.SetDouble("lastGrowthHour", lastGrowthHour);
            if (lastWinter != int.MinValue) tree.SetInt("pepperLastWinter", lastWinter);
            tree.SetInt("stageBeforeDormancy", growth.WakeStage);
            tree.SetDouble("pepperProgress", growth.Progress);
            tree.SetDouble("pepperColdHours", growth.ColdHours);
            tree.SetBool("pepperLegacyInterval", legacy);
        }

        private float CurrentTemperature()
        {
            double now = Api.World.Calendar.TotalHours;
            if (Api.Side == EnumAppSide.Server || !double.IsFinite(cachedHour) || Math.Abs(now - cachedHour) >= .05)
            {
                cachedHour = now;
                cachedTemperature = Api.World.BlockAccessor.GetClimateAt(Pos, EnumGetClimateMode.NowValues)?.Temperature ?? float.NaN;
            }
            return cachedTemperature;
        }

        public bool CanPickNow()
        {
            if (Api?.World.Calendar == null || Plant == null) return false;
            Configure();
            // Temperature pauses growth, not picking fruit that is already ripe.
            return Plant.Stage == season.Ripe && !growth.Dormant;
        }

        public override void GetBlockInfo(IPlayer forPlayer, StringBuilder dsc)
        {
            base.GetBlockInfo(forPlayer, dsc);
            if (Plant == null || Api?.World.Calendar == null) return;
            Configure();
            string key = growth.Dormant || Plant.Stage == season.Bare ? "dormant"
                : Plant.Stage == season.Ripe ? "ripe"
                : Api.World.Calendar.GetSeason(Pos) == EnumSeason.Winter ? "winter"
                : !season.Suitable(CurrentTemperature()) ? "paused"
                : null;
            if (key != null) dsc.AppendLine(Lang.Get("peppermod:plant-" + key, season.Minimum, season.Maximum, season.Wake));
            if (Api.Side == EnumAppSide.Client)
            {
                // Only inspect the selected bush. Winter survival always uses fresh server room data.
                long now = Api.World.ElapsedMilliseconds;
                if (now >= nextGreenhouseHint)
                {
                    nextGreenhouseHint = now + 2000;
                    greenhouseHint = HasGreenhouse() == true;
                }
                if (greenhouseHint) dsc.AppendLine(Lang.Get("peppermod:plant-greenhouse"));
            }
        }

        public bool TryHarvest(IPlayer byPlayer)
        {
            if (Api?.Side != EnumAppSide.Server || byPlayer == null || Plant == null || Api.World.Calendar == null) return false;
            var world = Api.World;
            if (world.BlockAccessor.GetBlockEntity(Pos) != this || !world.Claims.TryAccess(byPlayer, Pos, EnumBlockAccessFlags.Use))
                return false;
            int crop = CropNumber;
            if (!CatchUp(world.Calendar.TotalHours) || crop != CropNumber || !CanPickNow()
                || world.BlockAccessor.GetBlock(Pos).BlockId != Plant.BlockId) return false;

            var config = Config;
            string type = Plant.PepperType;
            Item fruit = world.GetItem(new AssetLocation("peppermod", "vegetable-" + type));
            if (fruit == null || season.Picked == season.Ripe) return false;
            int quantity = world.Rand.Next(season.HarvestMin, season.HarvestMax + 1);
            bool bonus = world.Rand.NextDouble() < (config?["seedChanceOnHarvest"].AsDouble(.15) ?? .15);
            Item seeds = bonus ? world.GetItem(new AssetLocation("peppermod", "seeds-" + PepperVarieties.SeedFor(type))) : null;
            if (bonus && seeds == null) return false;

            // Claim the crop before producing any item entities. A failed exchange leaves it pickable.
            if (!TrySetStage(season.Picked)) return false;
            CropNumber++;
            // Harvesting does not interrupt a run of cold hours toward dormancy.
            growth.Stage = season.Picked;
            growth.Progress = 0;
            lastGrowthHour = world.Calendar.TotalHours;
            legacy = false;
            SpawnItemDrops(fruit, quantity);
            if (seeds != null) SpawnItemDrops(seeds, 1);
            return true;
        }

        private void OnGameTick(float dt)
        {
            if (Api?.Side != EnumAppSide.Server || Api.World.Calendar == null || Plant == null) return;
            double now = Api.World.Calendar.TotalHours;
            if (now - lastGrowthHour >= 1 || now < lastGrowthHour || !double.IsFinite(lastGrowthHour)) CatchUp(now);
        }

        private bool CatchUp(double now)
        {
            Configure();
            if (!double.IsFinite(now)) return false;
            if (!double.IsFinite(lastGrowthHour) || now < lastGrowthHour)
            {
                lastGrowthHour = now;
                legacy = false;
            }
            if (now <= lastGrowthHour) return true;
            var calendar = Api.World.Calendar;
            double day = calendar.HoursPerDay;
            double month = day * calendar.DaysPerMonth;
            if (!(day > 0 && month > 0)) return false;

            var next = growth;
            if (next.Stage == season.Bare && next.WakeStage > 0 && next.WakeStage < season.Flowering)
                next.Stage = next.WakeStage;
            int oldNumber = CropNumber;
            var winters = new PepperWinterCalendar(calendar, Pos);
            int checkedWinter = lastWinter;
            double cursor = lastGrowthHour;
            bool oldInterval = legacy && !next.Dormant && next.Stage != season.Ripe;
            double oldEnd = oldInterval ? cursor + season.StageHours(next.Stage, month, true) * (1 - next.Progress) : cursor;
            ClimateCondition climate = null;
            // Bound work per callback. Long skips use sub-day samples, retaining any backlog for the next tick.
            double stride = now - cursor > 240 ? 6 : now - cursor > 48 ? 3 : 1;
            for (int i = 0; i < SampleBudget && cursor < now; i++)
            {
                double end = Math.Min(now, cursor + stride);
                if (oldInterval) end = Math.Min(end, oldEnd);
                double date = (cursor + end) / (2 * day);
                climate = climate == null
                    ? Api.World.BlockAccessor.GetClimateAt(Pos, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, date)
                    : Api.World.BlockAccessor.GetClimateAt(Pos, climate, EnumGetClimateMode.ForSuppliedDate_TemperatureOnly, date);
                if (climate == null || !float.IsFinite(climate.Temperature)) break;
                int previous = next.Stage;
                int? winter = winters.WinterAt((cursor + end) / 2);
                next.Advance(season, end - cursor, climate.Temperature, month, oldInterval, winter.HasValue);
                if (winter is int year && next.Dormant && checkedWinter != year)
                {
                    if (season.AtRisk(Api.World.Seed, Pos, year) && HasGreenhouse() == false)
                    {
                        ReplaceWithDeadCrop();
                        return false;
                    }
                    checkedWinter = year;
                }
                if (previous == season.Ripe && next.Stage != season.Ripe) oldNumber++;
                cursor = end;
                oldInterval &= cursor < oldEnd && next.Stage == previous && !next.Dormant;
            }

            bool changed = next.Stage != growth.Stage;
            if (changed && !TrySetStage(next.Stage)) return false;
            bool sleepingChanged = next.Dormant != growth.Dormant;
            bool winterChanged = checkedWinter != lastWinter;
            lastWinter = checkedWinter;
            growth = next;
            CropNumber = oldNumber;
            lastGrowthHour = cursor;
            legacy = oldInterval && cursor < now;
            // ExchangeBlock already syncs the visible change. Intermediate hours are replayable on load.
            if (!changed && (sleepingChanged || winterChanged)) MarkDirty(false);
            return cursor >= now;
        }

        private bool? HasGreenhouse() => GreenhouseStatus(Api.ModLoader.GetModSystem<RoomRegistry>()?.GetRoomForPosition(Pos));

        // Match vanilla farmland at crop height. Never kill a plant on incomplete room data.
        private static bool? GreenhouseStatus(Room room) => room == null || room.AnyChunkUnloaded != 0
            ? null : room.ExitCount == 0 && room.SkylightCount > room.NonSkylightCount;

        private void ReplaceWithDeadCrop()
        {
            var world = Api.World;
            var blocks = world.BlockAccessor;
            if (blocks.GetBlockEntity(Pos) != this || blocks.GetBlock(Pos).BlockId != Plant.BlockId) return;
            var dead = world.GetBlock(new AssetLocation("game", "deadcrop"));
            if (dead == null || dead.BlockId == 0) return;
            // SetBlock retires the pepper entity and its tick listener, unlike ExchangeBlock.
            blocks.SetBlock(dead.BlockId, Pos);
            if (blocks.GetBlockEntity(Pos) is BlockEntityDeadCrop remains)
            {
                remains.deathReason = EnumCropStressType.TooCold;
                remains.MarkDirty();
            }
        }

        private bool TrySetStage(int stage)
        {
            var world = Api.World;
            var current = Plant;
            if (current == null || current.Stage == stage || world.BlockAccessor.GetBlock(Pos).BlockId != current.BlockId) return false;
            var code = new AssetLocation("peppermod", "crop-" + current.PepperType + "-" + stage);
            var replacement = world.GetBlock(code);
            if (replacement == null || replacement.BlockId == 0 || replacement.BlockId == current.BlockId) return false;
            world.BlockAccessor.ExchangeBlock(replacement.BlockId, Pos);
            return world.BlockAccessor.GetBlock(Pos).BlockId == replacement.BlockId;
        }

        private void SpawnItemDrops(Item item, int quantity)
        {
            int remaining = quantity;
            int maxStackSize = Math.Max(1, Config?["harvestDropStackSize"].AsInt(4) ?? 4);

            while (remaining > 0)
            {
                int stackSize = Math.Min(maxStackSize, remaining);
                remaining -= stackSize;

                double angle = Api.World.Rand.NextDouble() * Math.PI * 2;
                double radius = 0.1 + Api.World.Rand.NextDouble() * 0.2;

                Vec3d spawnPos = new Vec3d(
                    Pos.X + 0.5 + Math.Cos(angle) * radius,
                    Pos.Y + 0.65 + Api.World.Rand.NextDouble() * 0.15,
                    Pos.Z + 0.5 + Math.Sin(angle) * radius
                );

                Vec3d velocity = new Vec3d(0, -0.005, 0);

                Api.World.SpawnItemEntity(new ItemStack(item, stackSize), spawnPos, velocity);
            }
        }

    }
}
