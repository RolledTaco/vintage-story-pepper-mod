using System;
using Vintagestory.API.Client;

namespace PepperMod
{
    // AfterBlit reads the finished world, before the crosshair, dialogs and HUD are drawn.
    internal sealed class SpiceBlur : IRenderer
    {
        private const int NeutralLens = 1;
        private const int DoubleVisionLens = 2;
        private readonly ICoreClientAPI api;
        private IShaderProgram shader;
        private MeshRef triangle;
        private bool extreme, disabled;
        private float phase;
        private float amount;
        private DefaultShaderUniforms lens;
        private int previousEffect;
        private float previousIntensity, appliedIntensity;
        public bool PathTracing { get; }
        public double RenderOrder => .01;
        public int RenderRange => 1;

        public SpiceBlur(ICoreClientAPI api, bool pathTracing)
        {
            this.api = api;
            PathTracing = pathTracing;
        }

        public void SetLevel(SpiceLevel level)
        {
            extreme = level == SpiceLevel.Extreme;
            if (!extreme)
            {
                RestoreLens();
                amount = phase = 0;
            }
        }

        // VSPT presents its own scene instead of the vanilla color buffer. It samples the
        // game's lens uniforms at AfterFinalComposition order 1. Never change player stats.
        private void ApplyLens()
        {
            var u = api.Render.ShaderUniforms;
            // VS 1.22 initializes the neutral lens with intensity 1, not zero.
            if (u == null || u.PerceptionEffectId is not (0 or NeutralLens or DoubleVisionLens)) return;
            appliedIntensity = .42f * amount;
            if (u.PerceptionEffectId == DoubleVisionLens && u.PerceptionEffectIntensity >= appliedIntensity) return;
            lens = u;
            previousEffect = u.PerceptionEffectId;
            previousIntensity = u.PerceptionEffectIntensity;
            u.PerceptionEffectId = DoubleVisionLens;
            u.PerceptionEffectIntensity = appliedIntensity;
        }

        private void RestoreLens()
        {
            if (lens == null) return;
            if (lens.PerceptionEffectId == DoubleVisionLens && lens.PerceptionEffectIntensity == appliedIntensity)
            {
                lens.PerceptionEffectId = previousEffect;
                lens.PerceptionEffectIntensity = previousIntensity;
            }
            lens = null;
        }

        public void OnRenderFrame(float dt, EnumRenderStage stage)
        {
            RestoreLens();
            if (!extreme || disabled || api.IsGamePaused || !float.IsFinite(dt) || dt <= 0) return;
            if (stage == (PathTracing ? EnumRenderStage.AfterFinalComposition : EnumRenderStage.AfterBlit))
            {
                phase = (phase + Math.Min(dt, .1f)) % 5f;
                float t = Math.Clamp((phase - .35f) / 1.6f, 0, 1);
                float wave = MathF.Sin(MathF.PI * t);
                amount = wave * wave;
            }
            if (amount < .005f) return;
            try
            {
                if (stage == EnumRenderStage.AfterFinalComposition && PathTracing)
                {
                    ApplyLens();
                    return;
                }
                if (stage != EnumRenderStage.AfterBlit) return;
                var render = api.Render;
                var buffers = render.FrameBuffers;
                if (buffers == null || buffers.Count <= (int)EnumFrameBuffer.Primary) return;
                var source = buffers[(int)EnumFrameBuffer.Primary];
                if (source?.ColorTextureIds is not { Length: > 0 } || source.ColorTextureIds[0] <= 0
                    || source.Width < 160 || source.Height < 90 || render.CurrentFrameBuffer == source) return;
                if (shader == null || shader.Disposed) Compile();
                if (triangle == null || triangle.Disposed)
                {
                    var mesh = new MeshData(3, 3, false, false, false, false);
                    mesh.SetXyz(new float[] { -1, -1, 0, 3, -1, 0, -1, 3, 0 });
                    mesh.SetVerticesCount(3);
                    mesh.SetIndices(new[] { 0, 1, 2 });
                    mesh.SetIndicesCount(3);
                    triangle = render.UploadMesh(mesh);
                }

                var previous = render.CurrentActiveShader;
                previous?.Stop();
                render.GLDepthMask(false);
                try
                {
                    shader.Use();
                    shader.BindTexture2D("pepperScene", source.ColorTextureIds[0], 0);
                    shader.Uniform("pulse", amount);
                    shader.Uniform("pathTracing", PathTracing ? 1 : 0);
                    render.RenderMesh(triangle);
                }
                finally
                {
                    render.GLDepthMask(true);
                    shader.Stop();
                    previous?.Use();
                }
            }
            catch (Exception e)
            {
                disabled = true;
                api.Logger.Warning("Pepper Mod: skipping the vision effect for this world: {0}", e.Message);
            }
        }

        private void Compile()
        {
            shader = api.Shader.NewShaderProgram();
            shader.VertexShader = api.Shader.NewShader(EnumShaderType.VertexShader);
            shader.VertexShader.Code = """
                #version 330 core
                layout(location = 0) in vec3 position;
                out vec2 uv;
                void main() {
                    uv = position.xy * 0.5 + 0.5;
                    gl_Position = vec4(position.xy, 0.0, 1.0);
                }
                """;
            shader.FragmentShader = api.Shader.NewShader(EnumShaderType.FragmentShader);
            shader.FragmentShader.Code = """
                #version 330 core
                in vec2 uv;
                out vec4 outColor;
                uniform sampler2D pepperScene;
                uniform float pulse;
                uniform bool pathTracing;

                vec3 tap(vec2 coord, vec2 inset) {
                    return texture(pepperScene, clamp(coord, inset, 1.0 - inset)).rgb;
                }

                void main() {
                    vec2 resolution = vec2(textureSize(pepperScene, 0));
                    vec2 inset = 0.5 / resolution;
                    float edge = smoothstep(0.04, 0.5, length(uv - 0.5));
                    // VSPT also applies a lens effect, so keep its blur pass lighter.
                    float radius = pathTracing
                        ? clamp(resolution.y / 180.0, 3.0, 12.0) * mix(0.55, 1.0, edge)
                        : clamp(resolution.y / 120.0, 4.5, 18.0) * mix(0.70, 1.0, edge);
                    float weight = pathTracing ? 1.5 : 0.85;
                    vec3 sum = tap(uv, inset) * weight;
                    vec2 stepDir = vec2(1.0, 0.0);
                    for (int i = 0; i < 16; ++i) {
                        float r2 = (float(i) + 0.5) / 16.0;
                        float w = 1.0 - 0.7 * r2;
                        vec2 offset = stepDir * sqrt(r2) * radius / resolution;
                        sum += tap(uv + offset, inset) * w;
                        weight += w;
                        stepDir = mat2(-0.73737, 0.67549, -0.67549, -0.73737) * stepDir;
                    }
                    float opacity = pathTracing ? mix(0.77, 0.97, edge) : mix(0.90, 1.0, edge);
                    outColor = vec4(sum / weight, pulse * opacity);
                }
                """;
            api.Shader.RegisterMemoryShaderProgram("peppermodheatblur", shader);
            if (!shader.Compile()) throw new InvalidOperationException("Heat blur shader failed to compile.");
        }

        public void Dispose()
        {
            RestoreLens();
            disabled = true;
            triangle?.Dispose();
            triangle = null;
            shader?.Dispose();
            shader = null;
        }
    }
}
