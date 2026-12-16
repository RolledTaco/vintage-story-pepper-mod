using System;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace PepperMod
{
    // Stage progress is a fraction so changing the calendar does not delete or create progress.
    public readonly struct PepperSeason
    {
        public readonly int Flowering, Ripe, Bare, Picked, Regrowing;
        public readonly double Initial, Fruiting, MaturityMonths, Regrowth, ColdDelay, WinterDeathChance;
        public readonly int HarvestMin, HarvestMax;
        public readonly float Minimum, Maximum, Wake;

        public PepperSeason(JsonObject config, string fruit = null)
        {
            // Color belongs to the crop ID; all bells grow like the same seed variety.
            var variety = fruit == null ? null : config?["varieties"][PepperVarieties.SeedFor(fruit)];
            JsonObject Setting(string key) => variety?[key].Exists == true ? variety[key] : config?[key];
            double Positive(string name, double fallback)
            {
                double n = Setting(name)?.AsDouble(fallback) ?? fallback;
                return double.IsFinite(n) && n > 0 ? n : fallback;
            }
            Flowering = config?["floweringStage"].AsInt(5) ?? 5;
            Ripe = config?["harvestStage"].AsInt(8) ?? 8;
            Bare = config?["dormantStage"].AsInt(9) ?? 9;
            Picked = config?["postHarvestStage"].AsInt(10) ?? 10;
            Regrowing = config?["matureRegrowthStage"].AsInt(11) ?? 11;
            Initial = Positive("initialHoursPerStage", 31);
            Fruiting = Positive("fruitingHoursPerStage", 24);
            MaturityMonths = Positive("maturityMonths", 1);
            Regrowth = Positive("regrowthHours", 48);
            ColdDelay = Positive("coldHoursBeforeDormancy", 24);
            HarvestMin = Math.Clamp(Setting("harvestPepperMin")?.AsInt(6) ?? 6, 1, 64);
            HarvestMax = Math.Clamp(Setting("harvestPepperMax")?.AsInt(8) ?? 8, HarvestMin, 64);
            double chance = Setting("winterDeathChance")?.AsDouble(.30) ?? .30;
            WinterDeathChance = double.IsFinite(chance) ? Math.Clamp(chance, 0, 1) : .30;
            Minimum = Setting("growTemperature")?.AsFloat(8) ?? 8;
            Maximum = Setting("heatStopTemperature")?.AsFloat(38) ?? 38;
            Wake = Math.Clamp(Setting("wakeTemperature")?.AsFloat(10) ?? 10, Minimum, Math.Max(Minimum, Maximum));
        }

        public bool Suitable(float temperature) => temperature >= Minimum && temperature <= Maximum;

        public bool AtRisk(int worldSeed, BlockPos pos, int winter)
        {
            // Use a stable roll so reloading or retrying a stage exchange cannot change the outcome.
            int salt = GameMath.MurmurHash3(worldSeed, winter, pos.dimension);
            uint roll = (uint)GameMath.MurmurHash3(pos.X, pos.Y ^ salt, pos.Z);
            return roll < WinterDeathChance * (1L << 32);
        }

        public double StageHours(int stage, double monthHours, bool legacy)
        {
            if (stage == Picked || stage == Regrowing) return legacy ? Fruiting : Regrowth / 2;
            double weight = stage < Flowering ? Initial : Fruiting;
            double total = (Flowering - 1) * Initial + (Ripe - Flowering) * Fruiting;
            return legacy || total <= 0 ? weight : monthHours * MaturityMonths * weight / total;
        }
    }

    // GetSeason only reports today. Catch-up also needs local winter dates for earlier hours.
    internal readonly struct PepperWinterCalendar
    {
        private readonly double yearHours;
        private readonly bool southern;
        private readonly bool? fixedWinter;

        public PepperWinterCalendar(IGameCalendar calendar, BlockPos pos)
        {
            yearHours = calendar.HoursPerDay * (double)calendar.DaysPerYear;
            southern = calendar.GetHemisphere(pos) == EnumHemisphere.South;
            fixedWinter = calendar.SeasonOverride.HasValue ? calendar.GetSeason(pos) == EnumSeason.Winter : null;
        }

        public int? WinterAt(double hour)
        {
            if (fixedWinter.HasValue) return fixedWinter.Value ? -1 : null;
            if (yearHours <= 0) return null;
            double year = hour / yearHours + (southern ? .5 : 0);
            int index = (int)Math.Floor(year);
            float fraction = (float)(year - index);
            // VS 1.22 GetSeason boundaries. December and January belong to the same winter.
            if (fraction >= .9726f) return index + 1;
            return fraction < .2164f ? index : null;
        }
    }

    public struct PepperGrowth
    {
        public int Stage;
        public double Progress;
        public double ColdHours;
        public int WakeStage;
        public bool Dormant => WakeStage > 0;

        public void Advance(in PepperSeason season, double hours, float temperature, double monthHours, bool legacy = false,
            bool winter = false)
        {
            if (!double.IsFinite(hours) || hours <= 0 || !float.IsFinite(temperature)
                || !double.IsFinite(monthHours) || monthHours <= 0) return;
            if (winter || temperature < season.Minimum)
            {
                if (Dormant) return;
                ColdHours = Math.Min(season.ColdDelay, ColdHours + hours);
                if (ColdHours >= season.ColdDelay)
                {
                    WakeStage = Stage;
                    if (Stage >= season.Flowering)
                    {
                        // A winter may cost the current fruit, never a juvenile's height or partial growth.
                        if (Stage == season.Ripe) { WakeStage = season.Picked; Progress = 0; }
                        Stage = season.Bare;
                    }
                }
                return;
            }

            ColdHours = 0;
            if (!season.Suitable(temperature)) return;
            if (Dormant)
            {
                if (temperature < season.Wake) return;
                Stage = WakeStage;
                WakeStage = 0;
            }

            for (int i = 0; i < 12 && hours > 0 && Stage != season.Ripe; i++)
            {
                if (Stage < 1 || Stage >= season.Ripe && Stage != season.Picked && Stage != season.Regrowing) return;
                double duration = season.StageHours(Stage, monthHours, legacy);
                double needed = duration * (1 - Progress);
                if (hours + 1e-8 < needed)
                {
                    Progress += hours / duration;
                    return;
                }

                hours -= needed;
                Progress = 0;
                legacy = false;
                Stage = Stage == season.Picked ? season.Regrowing : Stage == season.Regrowing ? season.Ripe : Stage + 1;
            }
        }
    }
}
