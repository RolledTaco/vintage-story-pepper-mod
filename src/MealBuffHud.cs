using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace PepperMod
{
    // Draw in the existing spice HUD, but anchor to the actual food bar. No
    // mouse capture, separate dialog, or continuously ticking client timer.
    internal sealed class MealBuffHud(ICoreClientAPI api) : IDisposable
    {
        private readonly LoadedTexture[] icons = new LoadedTexture[3];
        private readonly int[] shades = [-1, -1, -1];
        private ElementBounds hunger;
        private InternalWarmth warmth;
        private SeasoningDelay seasoning;
        private bool inventoryOpen;
        private bool thirstBar;
        private GuiElementHoverText tooltip;
        private string lastTip;
        private float tipScale;
        internal bool Active => warmth.Remaining > 0 || seasoning.Remaining > 0;

        internal void Update(EntityPlayer player)
        {
            warmth = InternalWarmth.Read(player);
            seasoning = SeasoningDelay.Read(player);
            if (!Active) return;
            hunger = null;
            inventoryOpen = false;
            foreach (var dialog in api.Gui.OpenedGuis)
            {
                if (dialog.ToggleKeyCombinationCode == "inventorydialog") inventoryOpen = true;
                if (dialog.Composers.ContainsKey("statbar"))
                    hunger = dialog.Composers["statbar"]?.GetElement("saturationstatbar")?.Bounds;
            }
            thirstBar = api.ModLoader.IsModEnabled("hydrateordiedrate");
        }

        internal static (int X, int Y, int Size) Position(int width, int height, float scale,
            ElementBounds bar, bool thirstBar, int count)
        {
            int size = Math.Max(1, (int)MathF.Round(MealBuffArt.Size * scale));
            int gap = Math.Max(1, size / 6);
            int left = (int)Math.Round(bar == null ? width / 2d + 76 * scale : bar.renderX);
            int top = (int)Math.Round(bar?.renderY ?? height - 110 * scale);
            int row = count * size + (count - 1) * gap;
            int x = Math.Clamp(left + gap, gap, Math.Max(gap, width - row - gap));
            int y = Math.Clamp(top - size - gap - (thirstBar ? size : 0), gap, Math.Max(gap, height - size - gap));
            int dialLeft = width - (int)Math.Ceiling((24 + GuiElementSpiceGauge.Width) * scale);
            if (x + row + gap > dialLeft && y < height - 145 * scale)
                x = Math.Max(gap, dialLeft - row - gap);
            return (x, y, size);
        }

        internal void Render(float dt)
        {
            if (!Active) return;
            int count = warmth.Remaining > 0 && seasoning.Remaining > 0 ? 2 : 1;
            var (x, y, size) = Position(api.Render.FrameWidth, api.Render.FrameHeight, RuntimeEnv.GUIScale,
                hunger, thirstBar, count);
            if (warmth.Remaining > 0)
            {
                Draw(MealIcon.Ember, x, y, size, warmth.Remaining, warmth.Duration, dt);
                x += size + Math.Max(1, size / 6);
            }
            if (seasoning.Remaining > 0)
                Draw(seasoning.Bonus == MealSeasoning.Sauce ? MealIcon.Bottle : MealIcon.Bowl,
                    x, y, size, seasoning.Remaining, seasoning.Start, dt);
        }

        private void Draw(MealIcon icon, int x, int y, int size, float remaining, float total, float dt)
        {
            int index = (int)icon;
            int shade = MealBuffArt.Shade(remaining, total);
            if (shade != shades[index])
            {
                icons[index] ??= new LoadedTexture(api);
                using var image = MealBuffArt.Draw(icon, shade);
                api.Gui.LoadOrUpdateCairoTexture(image, false, ref icons[index]);
                shades[index] = shade;
            }
            api.Render.Render2DTexture(icons[index].TextureId, x, y, size, size, -100);
            if (!inventoryOpen || api.Input.MouseGrabbed || api.Input.MouseX < x || api.Input.MouseX >= x + size
                || api.Input.MouseY < y || api.Input.MouseY >= y + size) return;
            string text = icon == MealIcon.Ember
                ? Lang.Get("peppermod:buff-warmth", warmth.Percent, Clock(remaining))
                : SeasoningTip(api.World.Player.Entity, seasoning);
            if (tooltip == null || tipScale != RuntimeEnv.GUIScale)
            {
                tooltip?.Dispose();
                tooltip = new GuiElementHoverText(api, text, CairoFont.WhiteSmallText(), 300,
                    ElementBounds.Fixed(0, 0, 1, 1).WithParent(api.Gui.WindowBounds));
                tooltip.SetAutoDisplay(false);
                tooltip.SetFollowMouse(true);
                tooltip.SetVisible(true);
                tipScale = RuntimeEnv.GUIScale;
                lastTip = text;
            }
            if (lastTip != text) { tooltip.SetNewText(text); lastTip = text; }
            tooltip.RenderInteractiveElements(dt);
        }

        internal static string Clock(float seconds)
        {
            int total = (int)MathF.Ceiling(seconds);
            return $"{total / 60}:{total % 60:00}";
        }

        private static string SeasoningTip(EntityPlayer player, SeasoningDelay delay)
        {
            // Native delays are hunger units, not seconds. This is the time at
            // walking pace, not a promise that the current pace will continue.
            var calendar = player.World.Calendar;
            float rate = .96f * GlobalConstants.HungerSpeedModifier * player.Stats.GetBlended("hungerrate")
                * calendar.SpeedOfTime * calendar.CalendarSpeedMul / 30f;
            string time = rate > 0 && float.IsFinite(rate)
                ? Lang.Get("peppermod:buff-walking", Clock(delay.Remaining / rate))
                : Lang.Get("peppermod:buff-paused");
            string name = Lang.Get(delay.Bonus == MealSeasoning.Sauce ? "peppermod:buff-sauce" : "peppermod:buff-flakes");
            return Lang.Get("peppermod:buff-seasoning", name, delay.Bonus.Delay, time);
        }

        public void Dispose()
        {
            foreach (var texture in icons) texture?.Dispose();
            tooltip?.Dispose();
        }
    }
}
