using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace PepperMod
{
    public class SpiceHud : HudElement
    {
        private SpiceState state;
        private GuiElementSpiceGauge gauge;
        private readonly MealBuffHud buffs;
        private LoadedTexture vignetteTexture;
        private LoadedTexture sweatTexture;
        private float sweatTime;
        private float redOpacity;

        private readonly Vec4f tint = new Vec4f(1, 1, 1, 0);
        private readonly Vec4f beadTint = new Vec4f(1, 1, 1, 0);
        public override bool Focusable => false;
        public override bool ShouldReceiveMouseEvents() => false;
        public override bool ShouldReceiveKeyboardEvents() => false;

        public SpiceHud(ICoreClientAPI api) : base(api) => buffs = new MealBuffHud(api);

        public void Update(SpiceState value, EntityPlayer player = null)
        {
            buffs.Update(player);
            if (value.Level != SpiceLevel.Extreme) sweatTime = redOpacity = 0;
            state = value;
            if (state.Level == SpiceLevel.None && !buffs.Active)
            {
                redOpacity = 0;
                gauge?.SetState(default);
                if (IsOpened()) TryClose();
                return;
            }
            if (SingleComposer == null) ComposeMeter();
            gauge.SetState(state);
            if (!IsOpened()) TryOpen();
        }

        private void ComposeMeter()
        {
            var bounds = ElementBounds.Fixed(0, 0, GuiElementSpiceGauge.Width, GuiElementSpiceGauge.Height)
                .WithAlignment(EnumDialogArea.RightBottom).WithFixedAlignmentOffset(-24, -145);
            SingleComposer = capi.Gui.CreateCompo("peppermod-spice", bounds);
            gauge = new GuiElementSpiceGauge(capi, ElementBounds.Fixed(0, 0, GuiElementSpiceGauge.Width, GuiElementSpiceGauge.Height));
            gauge.SetState(state);
            SingleComposer.AddInteractiveElement(gauge, "spice-gauge").Compose(false);
        }

        public override void OnRenderGUI(float dt)
        {
            if (capi.World.Player?.Entity?.Alive != true
                || capi.World.Player.WorldData.CurrentGameMode == EnumGameMode.Spectator) return;

            float frameTime = capi.IsGamePaused || !float.IsFinite(dt) ? 0 : Math.Clamp(dt, 0, .1f);
            if (state.Level == SpiceLevel.Extreme) sweatTime += frameTime;

            float target = state.RedIntensity * .20f;
            redOpacity += (target - redOpacity) * Math.Min(1, frameTime * 3);
            if (redOpacity > .001f)
            {
                if (vignetteTexture == null) CreateVignette();
                tint.A = redOpacity;
                RenderVignette();
            }
            if (state.Level != SpiceLevel.None) base.OnRenderGUI(dt);
            buffs.Render(dt);
        }

        private void CreateVignette()
        {
            const int size = 256;
            int[] rgba = new int[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float dx = (x + .5f) / size * 2 - 1;
                float dy = (y + .5f) / size * 2 - 1;
                float edge = Math.Clamp((MathF.Sqrt(dx * dx + dy * dy) - .5f) / .65f, 0, 1);
                int alpha = (int)(255 * edge * edge * (3 - 2 * edge));
                rgba[y * size + x] = (alpha << 24) | (12 << 16) | (16 << 8) | 190;
            }
            vignetteTexture = new LoadedTexture(capi, 0, size, size);
            capi.Render.LoadOrUpdateTextureFromRgba(rgba, true, 0, ref vignetteTexture);
        }

        private void RenderVignette()
        {
            // Transparent overlay pixels must not occlude the HUD drawn afterward.
            capi.Render.GLDepthMask(false);
            try
            {
                capi.Render.Render2DTexture(vignetteTexture.TextureId, 0, 0, capi.Render.FrameWidth, capi.Render.FrameHeight, 50, tint);
                if (state.Level == SpiceLevel.Extreme && sweatTime > 0)
                {
                    if (sweatTexture == null) CreateBead();
                    DrawBead(.068f, .13f, 0, 4.7f, 1);
                    DrawBead(.904f, .25f, .74f, 5.6f, .83f);
                    DrawBead(.142f, .31f, 2.15f, 6.2f, .74f);
                    DrawBead(.959f, .08f, 3.3f, 5.1f, 1.08f);
                }
            }
            finally
            {
                capi.Render.GLDepthMask(true);
            }
        }

        private void CreateBead()
        {
            // A stepped highlight and a thin dark rim stay legible over both sky and soil.
            string[] rows = {
                "   .   ", "   .   ", "   +.  ", "  .+.  ", "  .o+. ",
                " .#oo. ", " .#oo+.", ".##oo+.", ".#ooo+.", ".ooo++. ",
                " .++#. ", "  ...  "
            };
            const int width = 7;
            var pixels = new int[width * rows.Length];
            for (int y = 0; y < rows.Length; y++)
            for (int x = 0; x < width; x++)
                pixels[y * width + x] = unchecked((int)(rows[y][x] switch {
                    '.' => 0x9C343429u, '+' => 0xB8AB9A7Cu,
                    'o' => 0x73DFD9BDu, '#' => 0xFFF6FFF7u, _ => 0u
                }));
            sweatTexture = new LoadedTexture(capi, 0, width, rows.Length);
            capi.Render.LoadOrUpdateTextureFromRgba(pixels, false, 0, ref sweatTexture);
        }

        private void DrawBead(float x, float y, float delay, float period, float size)
        {
            if (sweatTime < delay) return;
            float t = ((sweatTime - delay) % period) / 2.4f;
            if (t >= 1) return;
            var render = capi.Render;
            float pixel = Math.Max(2, MathF.Round(Math.Min(render.FrameWidth, render.FrameHeight) * size / 235));
            float fall = t * t;
            beadTint.A = .64f * Math.Min(1, Math.Min(t * 6, (1 - t) * 3.5f));
            render.Render2DTexture(sweatTexture.TextureId, MathF.Round(x * render.FrameWidth - 3 * pixel),
                MathF.Round((y + .23f * fall) * render.FrameHeight), 7 * pixel, 12 * pixel, 51, beadTint);
        }

        public override void Dispose()
        {
            if (IsOpened()) TryClose();
            buffs.Dispose();
            sweatTexture?.Dispose();
            sweatTexture = null;
            vignetteTexture?.Dispose();
            vignetteTexture = null;
            gauge = null;
            base.Dispose();
        }
    }
}
