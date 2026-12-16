using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace PepperMod
{
    public class PepperSpiceSystem : ModSystem
    {
        public const string AttributeKey = "peppermodSpiceState";
        private ICoreServerAPI server;
        private ICoreClientAPI client;
        private long serverTick;
        private long clientTick;
        private SpiceHud hud;
        private SpiceBlur blur;

        public override void StartServerSide(ICoreServerAPI api)
        {
            server = api;
            serverTick = api.Event.RegisterGameTickListener(OnServerTick, 250);
            api.Event.PlayerDeath += OnPlayerDeath;
        }

        public override void StartClientSide(ICoreClientAPI api)
        {
            client = api;
            api.Event.LevelFinalize += OnLevelReady;
            api.Event.LeaveWorld += OnLeaveWorld;
        }

        private void OnLevelReady()
        {
            OnLeaveWorld();
            hud = new SpiceHud(client);
            blur = new SpiceBlur(client, client.ModLoader.IsModEnabled("vspt"));
            if (blur.PathTracing) client.Event.RegisterRenderer(blur, EnumRenderStage.AfterFinalComposition, "peppermod-heat-lens");
            client.Event.RegisterRenderer(blur, EnumRenderStage.AfterBlit, "peppermod-heat-blur");
            clientTick = client.Event.RegisterGameTickListener(OnClientTick, 100);
        }

        private void OnClientTick(float dt)
        {
            EntityPlayer player = client.World.Player?.Entity;
            if (player?.Alive != true || client.World.Player.WorldData.CurrentGameMode == EnumGameMode.Spectator)
                player = null;
            var state = ReadState(player);
            hud?.Update(state, player);
            blur?.SetLevel(state.Level);
        }

        private void OnServerTick(float dt)
        {
            foreach (IPlayer player in server.World.AllOnlinePlayers) TickPlayer(player.Entity, dt);
        }

        public static SpiceState ReadState(Entity player)
        {
            ITreeAttribute tree = player?.WatchedAttributes?.GetTreeAttribute(AttributeKey);
            return tree == null ? default : new SpiceState(tree.GetFloat("heat"), tree.GetFloat("coolingDelay"));
        }

        public static void AddSpice(EntityPlayer player, float amount)
        {
            if (player?.World?.Side != EnumAppSide.Server || !player.Alive) return;
            SpiceState before = ReadState(player);
            SpiceState after = before.Add(amount);
            if (after.Heat != before.Heat || after.CoolingDelay != before.CoolingDelay) WriteState(player, after);
        }

        public static void TickPlayer(EntityPlayer player, float dt)
        {
            if (player?.World?.Side != EnumAppSide.Server) return;
            SpiceState state = ReadState(player);
            if (!player.Alive) { ClearEffects(player); return; }
            if (!float.IsFinite(dt) || dt <= 0) return;
            InternalWarmth.Tick(player, dt);
            SeasoningDelay.Check(player);
            if (state.Heat <= 0) return;
            SpiceState after = state.Cool(dt);
            // Only the part of this tick spent at Hot or Extreme supplies warmth.
            float warmSeconds = state.WarmSeconds(dt);
            var temperature = warmSeconds > 0 ? player.GetBehavior<EntityBehaviorBodyTemperature>() : null;
            if (temperature != null && state.Level >= SpiceLevel.Hot)
            {
                float current = temperature.CurBodyTemperature;
                float warmed = state.WarmBody(current, temperature.NormalBodyTemperature, warmSeconds);
                if (warmed != current) temperature.CurBodyTemperature = warmed;
            }
            float hungerDrain = state.HungerDrain(dt);
            if (hungerDrain > 0)
            {
                EnumGameMode mode = player.Player?.WorldData?.CurrentGameMode ?? EnumGameMode.Survival;
                var hunger = player.GetBehavior<EntityBehaviorHunger>();
                if (hunger != null && mode != EnumGameMode.Creative && mode != EnumGameMode.Spectator)
                {
                    float current = hunger.Saturation;
                    if (float.IsFinite(current) && current > 0) hunger.Saturation = Math.Max(0, current - hungerDrain);
                }
            }
            HydrateOrDiedrateCompatibility.Drain(player, state.HydrationDrain(dt));
            if (after.Heat != state.Heat || after.CoolingDelay != state.CoolingDelay)
            {
                // Pepper satiety returns as soon as heat falls below the cap, before the next visible needle step.
                bool changed = (state.Heat == SpiceState.MaximumHeat && after.Heat < state.Heat)
                    || after.Level != state.Level || MathF.Round(after.Heat * 2) != MathF.Round(state.Heat * 2);
                WriteState(player, after, changed);
            }
        }

        private static void WriteState(Entity player, SpiceState state, bool sync = true)
        {
            if (state.Heat <= 0) { ClearState(player); return; }
            var tree = player.WatchedAttributes.GetOrAddTreeAttribute(AttributeKey);
            tree.SetFloat("heat", state.Heat);
            tree.SetFloat("coolingDelay", state.CoolingDelay);
            if (sync) player.WatchedAttributes.MarkPathDirty(AttributeKey);
        }

        public static void ClearState(Entity player)
        {
            if (player?.WatchedAttributes?.HasAttribute(AttributeKey) != true) return;
            player.WatchedAttributes.RemoveAttribute(AttributeKey);
            player.WatchedAttributes.MarkPathDirty(AttributeKey);
        }

        private static void ClearEffects(EntityPlayer player)
        {
            ClearState(player);
            InternalWarmth.Clear(player);
            SeasoningDelay.Clear(player);
        }

        private void OnPlayerDeath(IServerPlayer player, DamageSource source) => ClearEffects(player.Entity);

        private void OnLeaveWorld()
        {
            if (clientTick != 0) client.Event.UnregisterGameTickListener(clientTick);
            clientTick = 0;
            if (blur != null)
            {
                if (blur.PathTracing) client.Event.UnregisterRenderer(blur, EnumRenderStage.AfterFinalComposition);
                client.Event.UnregisterRenderer(blur, EnumRenderStage.AfterBlit);
                blur.Dispose();
                blur = null;
            }
            hud?.Dispose();
            hud = null;
        }

        public override void Dispose()
        {
            if (server != null)
            {
                server.Event.UnregisterGameTickListener(serverTick);
                server.Event.PlayerDeath -= OnPlayerDeath;
            }
            if (client != null)
            {
                client.Event.LevelFinalize -= OnLevelReady;
                client.Event.LeaveWorld -= OnLeaveWorld;
                OnLeaveWorld();
            }
            base.Dispose();
        }
    }
}
