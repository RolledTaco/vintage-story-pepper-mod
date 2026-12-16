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
            return BottleModel(client, GetContent(slot.Itemstack), BottleLabel.Read(slot.Itemstack), Ink(client));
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
        }

        public override void OnUnloaded(ICoreAPI api)
        {
            bottleRefs.Clear();
            base.OnUnloaded(api);
        }

        private MeshData BottleModel(ICoreClientAPI client, ItemStack contents, BottleLabel label, TextureAtlasPosition ink)
        {
            // Reuse the native empty container mesh. Both held items and shelf storage
            // get the same label and liquid level without allocating per-design textures.
            var model = base.GenMesh(client, null, null);
            if (ink == null) return model;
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
            var painted = Details(ink, label, color, fill);
            model.AddMeshData(painted);
            painted.Dispose();
            return model;
        }

        internal static MeshData Details(TextureAtlasPosition ink, BottleLabel label, int color, float fill)
        {
            var mesh = new MeshData(384, 576, false, true, true, true).WithXyzFaces().WithColorMaps().WithRenderpasses();
            float u = (ink.x1+ink.x2)/2, v = (ink.y1+ink.y2)/2;
            void Quad(BlockFacing face, int rgb, float x, float y, float z, float dx, float dz, float dy)
            {
                int start = mesh.VerticesCount;
                int rgba = unchecked((int)0xff000000) | (rgb & 255) << 16 | rgb & 0xff00 | rgb >> 16 & 255;
                int flags = VertexFlags.PackNormal(face.Normali);
                mesh.AddVertexWithFlags(x/16,y/16,z/16,u,v,rgba,flags);
                mesh.AddVertexWithFlags((x+dx)/16,y/16,(z+dz)/16,u,v,rgba,flags);
                mesh.AddVertexWithFlags((x+dx)/16,(y+dy)/16,(z+dz)/16,u,v,rgba,flags);
                mesh.AddVertexWithFlags(x/16,(y+dy)/16,z/16,u,v,rgba,flags);
                mesh.AddIndices(start,start+1,start+2,start,start+2,start+3);
                mesh.AddTextureId(ink.atlasTextureId);
                mesh.AddXyzFace(face.MeshDataIndex);
                mesh.AddColorMapIndex(0,0);
                mesh.AddRenderPass((short)EnumChunkRenderPass.Opaque);
            }
            if (fill > 0)
            {
                int Dim(int rgb, float factor) => (int)((rgb>>16&255)*factor)<<16 | (int)((rgb>>8&255)*factor)<<8 | (int)((rgb&255)*factor);
                void Band(float y, float h, int tint) {
                    Quad(BlockFacing.SOUTH,tint,5.74f,y,9.98f,4.52f,0,h);
                    Quad(BlockFacing.NORTH,tint,10.26f,y,6.02f,-4.52f,0,h);
                    Quad(BlockFacing.WEST,Dim(tint,.85f),5.74f,y,6.02f,0,3.96f,h);
                    Quad(BlockFacing.EAST,Dim(tint,.85f),10.26f,y,9.98f,0,-3.96f,h);
                }
                float height = Math.Max(.14f, fill*5.48f);
                Band(.86f,height*.11f,Dim(color,.72f));
                Band(.86f+height*.11f,height*.84f,color);
                Band(.86f+height*.95f,height*.05f,Dim(color,.88f));
            }
            if (!label.Empty)
            {
                // Coalesce runs; an entire single-color design costs just two quads.
                const float p = .133f;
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
                    Quad(BlockFacing.SOUTH,rgb,8+(x-16)*p,bottom,10.169f,width,0,height*p);
                    Quad(BlockFacing.NORTH,rgb,8-(x-16)*p,bottom,5.831f,-width,0,height*p);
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
