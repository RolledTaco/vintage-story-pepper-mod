using System;

namespace PepperMod
{
    internal static class PepperVarieties
    {
        // The original unqualified ID remains green so existing plants, fruit and recipes still resolve.
        private const string Bell = "bell-pepper";
        private static readonly string[] Bells = { Bell, "bell-pepper-red", "bell-pepper-orange", "bell-pepper-yellow" };
        internal static readonly string[] Fruits = [
            "jalapeno", "habanero", "serrano", "cayenne", "poblano", "banana-pepper", "ghost-pepper", .. Bells
        ];

        internal static string SeedFor(string fruit) => Array.IndexOf(Bells, fruit) >= 0 ? Bell : fruit;

        public static string PlantFor(string seed, Random random) => seed == Bell ? Bells[random.Next(Bells.Length)] : seed;
    }
}
