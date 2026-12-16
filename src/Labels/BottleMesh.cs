using System;
using System.Collections.Generic;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace PepperMod
{
    public partial class BlockSauceBottle : IContainedMeshSource
    {
        private readonly record struct ModelKey(AssetLocation Liquid, int Units, int Color, long Design);
        private readonly SauceMeshCache<ModelKey> bottleRefs = new(96);

        public override string GetHeldItemName(ItemStack itemStack)
        {
            var title = itemStack?.Attributes?.GetTreeAttribute(BottleLabel.Key)?.GetString("name");
            return string.IsNullOrEmpty(title) ? base.GetHeldItemName(itemStack) : BottleLabel.Clean(title);
        }

        string IContainedMeshSource.GetMeshCacheKey(ItemSlot slot)
        {
            var contents = GetContent(slot.Itemstack);
            return $"peppermod:bottle:{contents?.Collectible?.Code}:{contents?.StackSize}:{SauceRecipe.Color(contents)}:{BottleLabel.DesignId(slot.Itemstack):X16}";
        }

        MeshData IContainedMeshSource.GenMesh(ItemSlot slot, ITextureAtlasAPI targetAtlas, BlockPos pos)
        {
            var client = (ICoreClientAPI)api;
            return BottleModel(client, GetContent(slot.Itemstack), BottleLabel.Read(slot.Itemstack), Ink(client), targetAtlas);
        }

        private TextureAtlasPosition Ink(ICoreClientAPI client) => client.Tesselator.GetTextureSource(this)["ink"];

        public override void OnBeforeRender(ICoreClientAPI client, ItemStack stack, EnumItemRenderTarget target, ref ItemRenderInfo renderinfo)
        {
            var ink = Ink(client);
            if (ink == null) return;
            var contents = GetContent(stack);
            var key = new ModelKey(contents?.Collectible?.Code, contents?.StackSize ?? 0, SauceRecipe.Color(contents), BottleLabel.DesignId(stack));
            if (!bottleRefs.Find(ink, key, out var mesh))
                mesh = bottleRefs.Upload(client, key, BottleModel(client, contents, BottleLabel.Read(stack), ink));
            renderinfo.ModelRef = mesh;
            renderinfo.AlphaTest = .01f;
        }

        public override void OnUnloaded(ICoreAPI api)
        {
            bottleRefs.Clear();
            base.OnUnloaded(api);
        }

        private MeshData BottleModel(ICoreClientAPI client, ItemStack contents, BottleLabel label,
            TextureAtlasPosition ink, ITextureAtlasAPI atlas = null)
        {
            var model = base.GenMesh(client, null, null);
            if (contents == null && label.Empty) return model;
            int color = SauceRecipe.Color(contents);
            float fill = 0;
            if (contents != null && GetContainableProps(contents) is { ItemsPerLitre: > 0 } props)
            {
                fill = Math.Clamp(contents.StackSize / (props.ItemsPerLitre * CapacityLitres), 0, 1);
                if (!SauceRecipe.IsSauce(contents))
                {
                    var tex = props.Texture?.Base == null ? null : client.BlockTextureAtlas[props.Texture.Base];
                    int avg = tex?.AvgColor ?? 0;
                    color = (avg & 0xffffff) == 0 ? 0x6490a2 : (avg & 255) << 16 | avg & 0xff00 | avg >> 16 & 255;
                }
            }
            var painted = Details(ink, label, color, fill, atlas);
            // Held-item rendering writes depth in submission order. Draw the
            // opaque contents first so the clear walls cannot hide the sauce.
            painted.AddMeshData(model);
            model.Dispose();
            return painted;
        }

        private static int Dim(int rgb, float factor) =>
            (int)((rgb>>16&255)*factor)<<16 | (int)((rgb>>8&255)*factor)<<8 | (int)((rgb&255)*factor);

        // Chunk meshes use their vertex colors for lighting. Put the artwork and
        // sauce in the block atlas, keyed separately so every dose reuses them.
        private static TextureAtlasPosition Print(ITextureAtlasAPI atlas, string path, int size, System.Func<int,int,int> rgb)
        {
            return atlas.GetOrInsertTexture(new AssetLocation("peppermod", path), out _, out var texture, () => {
                var image = new BitmapExternal(size, size);
                var pixels = new SkiaSharp.SKColor[size * size];
                for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    pixels[y * size + x] = new SkiaSharp.SKColor(0xff000000u | (uint)rgb(x, y));
                image.bmp.Pixels = pixels;
                return image;
            }) ? texture : null;
        }

        internal static MeshData Details(TextureAtlasPosition ink, BottleLabel label, int color, float fill, ITextureAtlasAPI atlas = null)
        {
            var mesh = new MeshData(64, 96, false, true, true, true).WithXyzFaces().WithColorMaps().WithRenderpasses();
            void Quad(BlockFacing face, int rgb, float x, float y, float z, float dx, float dz, float dy,
                TextureAtlasPosition texture = null, float v1 = 0, float v2 = 1, float depth = 0)
            {
                if (texture != null) rgb = 0xffffff;
                texture ??= ink;
                if (texture == null) return;
                float left = texture.x1, right = texture.x2, h = texture.y2 - texture.y1;
                float top = texture.y1 + h * v1, bottom = texture.y1 + h * v2;
                int start = mesh.VerticesCount;
                int rgba = unchecked((int)0xff000000) | (rgb & 255) << 16 | rgb & 0xff00 | rgb >> 16 & 255;
                int flags = VertexFlags.PackNormal(face.Normali);
                mesh.AddVertexWithFlags(x/16,y/16,z/16,left,bottom,rgba,flags);
                mesh.AddVertexWithFlags((x+dx)/16,y/16,(z+dz)/16,right,bottom,rgba,flags);
                mesh.AddVertexWithFlags((x+dx)/16,(y+dy)/16,(z+dz+depth)/16,right,top,rgba,flags);
                mesh.AddVertexWithFlags(x/16,(y+dy)/16,(z+depth)/16,left,top,rgba,flags);
                mesh.AddIndices(start,start+1,start+2,start,start+2,start+3);
                mesh.AddTextureId(texture.atlasTextureId);
                mesh.AddXyzFace(face.MeshDataIndex);
                mesh.AddColorMapIndex(0,0);
                mesh.AddRenderPass((short)EnumChunkRenderPass.Opaque);
            }
            if (fill > 0)
            {
                int baseColor = Dim(color, .72f), rim = Dim(color, .88f);
                var liquid = atlas == null ? null : Print(atlas, $"bottle/liquid-{color:x6}", 16,
                    (_, y) => y < 4 ? rim : y >= 12 ? baseColor : color);
                void Band(float y, float h, int tint, float v1, float v2) {
                    Quad(BlockFacing.SOUTH,tint,5.74f,y,9.98f,4.52f,0,h,liquid,v1,v2);
                    Quad(BlockFacing.NORTH,tint,10.26f,y,6.02f,-4.52f,0,h,liquid,v1,v2);
                    Quad(BlockFacing.WEST,Dim(tint,.85f),5.74f,y,6.02f,0,3.96f,h,liquid,v1,v2);
                    Quad(BlockFacing.EAST,Dim(tint,.85f),10.26f,y,9.98f,0,-3.96f,h,liquid,v1,v2);
                }
                const float floor = .55f;
                float height = Math.Max(.14f, fill*5.79f);
                Band(floor,height*.11f,baseColor,.81f,.94f);
                Band(floor+height*.11f,height*.84f,color,.31f,.69f);
                Band(floor+height*.95f,height*.05f,rim,.06f,.19f);
                Quad(BlockFacing.UP,color,5.74f,floor+height,9.98f,4.52f,0,0,liquid,.31f,.69f,-3.96f);
                Quad(BlockFacing.DOWN,baseColor,5.74f,floor,6.02f,4.52f,0,0,liquid,.81f,.94f,3.96f);
            }
            if (!label.Empty)
            {
                const float p = .133f, front = 10.205f, back = 5.795f;
                // Pad the top and bottom edges for mipmaps. A placed design costs
                // two faces regardless of how many different pixels it contains.
                if (atlas != null && Print(atlas, $"bottle/label-{label.Fingerprint():x16}", 32,
                    (x,y) => label.Visible(Math.Clamp(y-4,0,23)*32+x)) is { } design)
                {
                    float y = 3.59f - 12*p;
                    Quad(BlockFacing.SOUTH,0,8-16*p,y,front,32*p,0,24*p,design,.125f,.875f);
                    Quad(BlockFacing.NORTH,0,8+16*p,y,back,-32*p,0,24*p,design,.125f,.875f);
                    return mesh;
                }
                // Held bottles use vertex tinting without allocating atlas space
                // for designs that never get placed. Coalesce adjacent pixels.
                for (int i=0; i<BottleLabel.Count;)
                {
                    int x=i%32, y=i/32, rgb=label.Visible(i), end=i+1;
                    while (end<(y+1)*32 && label.Visible(end)==rgb) end++;
                    int height=1;
                    if (x==0 && end-i==32)
                    {
                        while (end+32 <= BottleLabel.Count)
                        {
                            int n=0;
                            while (n<32 && label.Visible(end+n)==rgb) n++;
                            if (n!=32) break;
                            height++; end+=32;
                        }
                    }
                    float width=(height>1?32:end-i)*p, bottom=3.59f+(12-y-height)*p;
                    Quad(BlockFacing.SOUTH,rgb,8+(x-16)*p,bottom,front,width,0,height*p);
                    Quad(BlockFacing.NORTH,rgb,8-(x-16)*p,bottom,back,-width,0,height*p);
                    i=end;
                }
            }
            return mesh;
        }
    }

    // A client may encounter arbitrary player art. Bound GPU allocations and
    // discard stale UVs if the texture atlas is rebuilt.
    internal sealed class SauceMeshCache<TKey>(int capacity)
    {
        private readonly Dictionary<TKey, MultiTextureMeshRef> meshes = new();
        private readonly Queue<TKey> order = new();
        private int atlas = -1;
        private short iteration = -1;

        internal bool Find(TextureAtlasPosition ink, TKey key, out MultiTextureMeshRef mesh)
        {
            if (ink.atlasTextureId != atlas || ink.reloadIteration != iteration)
            {
                Clear();
                atlas = ink.atlasTextureId;
                iteration = ink.reloadIteration;
            }
            return meshes.TryGetValue(key, out mesh) && !mesh.Disposed;
        }

        internal MultiTextureMeshRef Upload(ICoreClientAPI client, TKey key, MeshData model)
        {
            try
            {
                if (!meshes.ContainsKey(key))
                {
                    if (meshes.Count >= capacity && meshes.Remove(order.Dequeue(), out var oldest)) oldest.Dispose();
                    order.Enqueue(key);
                }
                return meshes[key] = client.Render.UploadMultiTextureMesh(model);
            }
            finally { model.Dispose(); }
        }

        internal void Clear()
        {
            foreach (var mesh in meshes.Values) mesh.Dispose();
            meshes.Clear();
            order.Clear();
        }
    }
}
