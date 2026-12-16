using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace PepperMod
{
    internal static class BottleStorage
    {
        // Ground storage normally returns one centered box for the whole block.
        // Match the same offsets and Y rotation its display mesh uses instead.
        private static readonly ConditionalWeakTable<BlockEntityGroundStorage, Layout> Boxes = new();
        private sealed record Layout(float Angle, EnumGroundStorageLayout Mode,
            CollectibleObject A, CollectibleObject B, CollectibleObject C, CollectibleObject D,
            Cuboidf[] Bounds);

        internal static void AlignBoxes(BlockEntityGroundStorage __instance, ref Cuboidf[] __result)
        {
            if (__instance.StorageProps?.Layout is not (EnumGroundStorageLayout.Quadrants or EnumGroundStorageLayout.SingleCenter)) return;
            var mode = __instance.StorageProps.Layout;
            var inventory = __instance.Inventory;
            int count = mode == EnumGroundStorageLayout.Quadrants ? 4 : 1;
            if (inventory == null || inventory.Count < count) return;
            CollectibleObject Item(int i) => i < count ? inventory[i]?.Itemstack?.Collectible : null;
            var a = Item(0); var b = Item(1); var c = Item(2); var d = Item(3);
            if (a is not BlockSauceBottle && b is not BlockSauceBottle && c is not BlockSauceBottle && d is not BlockSauceBottle) return;

            float angle = __instance.MeshAngle;
            if (Boxes.TryGetValue(__instance, out var cached) && cached.Mode == mode && cached.Angle == angle
                && cached.A == a && cached.B == b && cached.C == c && cached.D == d)
            {
                __result = cached.Bounds;
                return;
            }

            var offsets = new Vec3f[count];
            __instance.GetLayoutOffset(offsets);
            var (s, cY) = MathF.SinCos(angle);
            var boxes = new List<Cuboidf>(count * 2);
            float cos = Math.Abs(cY), sin = Math.Abs(s);
            for (int i = 0; i < count; i++)
            {
                if (Item(i) is not { } item) continue;
                var offset = offsets[i];
                float x = .5f + cY * offset.X + s * offset.Z;
                float z = .5f + cY * offset.Z - s * offset.X;
                void Part(float width, float depth, float y1, float y2)
                {
                    float rx = (cos * width + sin * depth) / 2, rz = (cos * depth + sin * width) / 2;
                    boxes.Add(new Cuboidf(x - rx, y1, z - rz, x + rx, y2, z + rz));
                }
                if (item is BlockSauceBottle)
                {
                    Part(.266f, .244f, 0, .4f);
                    Part(.14f, .14f, .4f, .615f);
                }
                else
                {
                    // A bowl or another ground-storable can share the four positions.
                    var props = item.GetBehavior<CollectibleBehaviorGroundStorable>()?.StorageProps;
                    var box = props?.SelectionBox ?? props?.CollisionBox;
                    if (box == null) Part(.48f, .48f, 0, .375f);
                    else Part(Math.Min(.5f, box.XSize), Math.Min(.5f, box.ZSize), box.Y1, box.Y2);
                }
            }
            __result = boxes.ToArray();
            Boxes.AddOrUpdate(__instance, new Layout(angle, mode, a, b, c, d, __result));
        }
    }
}
