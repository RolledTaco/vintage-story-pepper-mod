using System;
using Cairo;

namespace PepperMod
{
    internal enum MealIcon { Ember, Bowl, Bottle }

    internal static class MealBuffArt
    {
        internal const int Pixels = 12;
        internal const int Size = 24;

        private static readonly string[][] Sprites = {
            [
                "     #      ",
                "    #r#     ",
                "    #or# #  ",
                " # #ror##r# ",
                " #r#oyo#or# ",
                "#roroyyoyr# ",
                "#royywyoyor#",
                "#rooywwyyor#",
                " #oywwwyor# ",
                " #royyyorr# ",
                "  ##rrdr##  ",
                "    ####    "
            ],
            [
                "        ### ",
                "       #ab# ",
                "      #ab#  ",
                "   ####b### ",
                " ##ygrorgy##",
                "#ayroygyyraa",
                "#caaaaaaaaa#",
                "#accbbbbbbb#",
                " #acccbbbb# ",
                "  #ccbbbb#  ",
                "   #aaaa#   ",
                "    ####    "
            ],
            [
                "    ####    ",
                "    #ab#    ",
                "    #cb#    ",
                "    #tg#    ",
                "   #cggg#   ",
                "  #torrrd#  ",
                "  #worrdd#  ",
                "  #caaaab#  ",
                "  #cagggb#  ",
                "  #worrrd#  ",
                "  #grrddg#  ",
                "   ######   "
            ]
        };

        internal static int Shade(float remaining, float total) => total > 0 && float.IsFinite(remaining)
            ? Math.Clamp((int)((1 - remaining / total) * Pixels), 0, Pixels - 1) : 0;

        // Generate only when another row has elapsed, not on every frame.
        internal static ImageSurface Draw(MealIcon icon, int shade)
        {
            var surface = new ImageSurface(Format.Argb32, Pixels, Pixels);
            using var ctx = new Context(surface);
            ctx.Antialias = Antialias.None;
            var rows = Sprites[(int)icon];
            for (int y = 0; y < Pixels; y++)
            for (int x = 0; x < Pixels; x++)
            {
                char symbol = rows[y][x];
                if (symbol == ' ') continue;
                int rgb = symbol switch {
                    'r' => 0xc44926, 'o' => 0xf47d33, 'y' => 0xffc34b, 'w' => 0xffedad,
                    'd' => 0x802c22, 'a' => 0xe2bc81, 'b' => 0x784833, 'c' => 0xffe8bc,
                    't' => 0xb9d6ad, 'g' => 0x73834d, _ => 0x231d18
                };
                double k = (y < shade && symbol != '#' ? .39 : 1) / 255;
                ctx.SetSourceRGB((rgb >> 16) * k, ((rgb >> 8) & 255) * k, (rgb & 255) * k);
                ctx.Rectangle(x, y, 1, 1);
                ctx.Fill();
            }
            surface.Flush();
            return surface;
        }
    }
}
