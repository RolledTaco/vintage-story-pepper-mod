using System;
using Cairo;
using Vintagestory.API.Client;
using Vintagestory.API.Config;
using Vintagestory.API.Common;

namespace PepperMod
{
    internal sealed class LabelPanel : GuiElement
    {
        internal const int Width = 614, Height = 414, Grid = 12, Left = 4, Top = 49, Side = 406;
        private readonly LabelCanvas canvas;
        private readonly Action<int> library;
        private readonly Action nameChanged;
        private LoadedTexture texture;
        private bool dirty = true, painting, grid = true;
        private int hover = -1, slider = -1, toolTip = -1;
        internal BottleLabel Selected;
        internal string Position;
        internal bool ConfirmDelete;
        internal static readonly int[] Palette = [
            0x201810, 0x794322, 0xa37449, 0xd69946, 0xf2d598, 0xfff4cf, 0xffffff, 0x968975,
            0x742e22, 0xc84125, 0xea6d24, 0xfcb342, 0xffe073, 0x869338, 0x426330, 0x1c3825,
            0x17343b, 0x2f7e77, 0x68a7b4, 0x345d8b, 0x36335c, 0x754275, 0xae4b6a, 0xf19384
        ];
        private static readonly string[] Tools = ["draw","erase","fill","pick","letter","undo","redo","clear"];
        private static readonly string[] Symbols = [
            ".......##/......###/.....##.#/....##.#./...####../..####.../.####..../.###...../##.......",
            "....##.../...####../..######./.#######./##.####../.##.##.../..###..../...#...../...######",
            "..#....../...#...../..###..../.##.##.../#######../.#####.#./..###..#./...#..###/.......#.",
            ".....##../....####./.....####/...###.#./..#.##.../.#.##..../.###...../##......./#........",
            "#########/#########/#..###..#/...###.../...###.../...###.../...###.../...###.../..#####..",
            "...#...../..##...../.#######./#########/ .####..##/..##...##/...#...##/......##./...####..",
            ".....#.../.....##../.#######./#########/##..####./##...##../##...#.../.##....../..####...",
            "...###.../.#######./........./.#######./.#.#.#.#./.#.#.#.#./.#.#.#.#./.#######./..#####.."
        ];

        internal LabelPanel(ICoreClientAPI client, ElementBounds bounds, LabelCanvas model,
            Action<int> libraryAction, Action onNameChanged) : base(client, bounds)
        {
            canvas = model; library = libraryAction; nameChanged = onNameChanged;
            texture = new LoadedTexture(client);
        }

        internal void Refresh() => dirty = true;
        public override void ComposeElements(Context ctx, ImageSurface surface) => Bounds.CalcWorldBounds();
        private (int x, int y) Point(MouseEvent e) => ((int)Math.Floor((e.X - Bounds.absX) * Width / Bounds.InnerWidth),
            (int)Math.Floor((e.Y - Bounds.absY) * Height / Bounds.InnerHeight));
        internal static int Cell(int x, int y) => x >= Left && x < Left + 32*Grid && y >= Top && y < Top + 24*Grid
            ? (x - Left) / Grid + (y - Top) / Grid * 32 : -1;
        private static int ToolAt(int x, int y) => x >= 1 && x < 391 && y >= 2 && y < 38 && (x-1)%49 < 45
            ? (x-1)/49 : -1;
        private void MoveSlider(int x, bool start)
        {
            int value = Math.Clamp((int)Math.Round((x-Side-23)*255/175d), 0, 255);
            int shift = (2-slider)*8;
            canvas.SetColor((canvas.ActiveColor & ~(255 << shift)) | value << shift, start);
        }

        public override void OnMouseDownOnElement(ICoreClientAPI api, MouseEvent e)
        {
            var (x,y) = Point(e);
            if (e.Button is not (EnumMouseButton.Left or EnumMouseButton.Right)) return;
            int cell = Cell(x,y);
            e.Handled = dirty = true;
            if (cell >= 0)
            {
                canvas.Begin(cell%32,cell/32,e.Button == EnumMouseButton.Right);
                painting = true;
                return;
            }
            int tool = ToolAt(x,y);
            if (tool >= 0)
            {
                if (tool < 5) { canvas.Tool = (LabelTool)tool; canvas.PaperMode = false; }
                if (tool is 5 or 6) { canvas.StepHistory(tool == 6); nameChanged(); }
                if (tool == 7) canvas.Clear();
            }
            if (x >= Side && x < Side+206)
            {
                int sx = x-Side;
                if (y >= 2 && y < 38) canvas.PaperMode = sx >= 105;
                if (y >= 77 && y < 152 && sx >= 18)
                {
                    slider = (y-77)/25;
                    MoveSlider(x, true);
                }
                if (y >= 160 && y < 235 && sx < 200 && sx%25 < 23 && (y-160)%25 < 23)
                    canvas.SetColor(Palette[sx/25+(y-160)/25*8]);
                if (y >= 274 && y < 342 && (sx < 35 || sx >= 171)) library(sx < 35 ? 1 : 2);
                if (y >= 374 && y < 408) library(sx < 102 ? 3 : 4);
            }
            if (y >= 372 && y < 408)
            {
                if (x >= 121 && x < 204) grid = !grid;
                if (x >= 215 && x < 389) library(0);
            }
        }

        public override void OnMouseMove(ICoreClientAPI api, MouseEvent e)
        {
            var (x, y) = Point(e);
            int cell = Cell(x, y), tool = ToolAt(x,y);
            if (slider >= 0) { MoveSlider(x, false); dirty = true; }
            if (cell == hover && tool == toolTip) return;
            hover = cell; toolTip = tool;
            if (painting && cell >= 0) canvas.Drag(cell%32,cell/32);
            dirty = true;
        }

        public override void OnMouseUp(ICoreClientAPI api, MouseEvent e)
        {
            if (painting || slider != -1) e.Handled = true;
            painting = false; slider = -1; canvas.End();
        }

        public override void RenderInteractiveElements(float dt)
        {
            if (dirty)
            {
                using var surface = Draw(canvas, Selected, Position, ConfirmDelete, grid, hover, toolTip,
                    GuiStyle.StandardFontName, Math.Clamp(Bounds.InnerWidth/Width, .5, 3), key => Lang.Get("peppermod:label-"+key));
                generateTexture(surface, ref texture, linearMag: false);
                dirty = false;
            }
            if (texture.TextureId != 0) api.Render.Render2DTexturePremultipliedAlpha(texture.TextureId, Bounds);
        }

        public override void Dispose()
        {
            texture?.Dispose();
            texture = null;
            base.Dispose();
        }

        internal static ImageSurface Draw(LabelCanvas canvas, BottleLabel saved, string index, bool confirm,
            bool grid, int hover, int toolTip, string font, double scale, System.Func<string,string> t)
        {
            var surface = new ImageSurface(Format.Argb32, (int)Math.Ceiling(Width*scale), (int)Math.Ceiling(Height*scale));
            using var c = new Context(surface);
            c.Scale(scale, scale);
            c.SelectFontFace(font, FontSlant.Normal, FontWeight.Normal);
            const int ink = 0xf6e7c7, muted = 0xc5b08a, edge = 0x231d16, brass = 0xdab578;
            void Color(int rgb, double opacity=1) => c.SetSourceRGBA((rgb>>16&255)/255d, (rgb>>8&255)/255d, (rgb&255)/255d, opacity);
            void Rect(double x, double y, double w, double h, int rgb, double opacity=1) {
                Color(rgb,opacity); c.Rectangle(x,y,w,h); c.Fill();
            }
            void Text(string value, double x, double mid, int max, int size=14, int color=ink) {
                if (string.IsNullOrEmpty(value)) return;
                c.Antialias = Antialias.Gray;
                c.SetFontSize(size);
                var ext = c.TextExtents(value);
                for (int n = value.Length - 1; ext.Width > max && n > 0; n--) {
                    value = value.Substring(0,n)+"...";
                    ext = c.TextExtents(value);
                }
                Color(color);
                c.MoveTo(Math.Round(x-ext.Width/2-ext.XBearing),Math.Round(mid-ext.Height/2-ext.YBearing));
                c.ShowText(value);
                c.Antialias = Antialias.None;
            }
            void Button(int x, int y, int w, int h, string label, bool on=false, bool disabled=false)
            {
                Rect(x,y,w,h,edge);
                Rect(x+1,y+1,w-2,h-2,on ? brass : 0x837253);
                Rect(x+2,y+2,w-4,h-4,on ? 0x795632 : 0x4a3c2b);
                Rect(x+2,y+h-4,w-4,2,on ? 0x513827 : 0x35291f);
                Text(label,x+w*.5,y+h*.5,w-8,14,disabled ? 0xa08e74 : ink);
            }
            void Print(BottleLabel label, int x, int y, int step) {
                Rect(x-2,y-2,32*step+4,24*step+4,edge);
                Rect(x,y,32*step,24*step,label.Background);
                for (int i=0; i<label.Pixels.Length; i++)
                    if(label.Pixels[i] >= 0) Rect(x+i%32*step,y+i/32*step,step,step,label.Pixels[i]);
            }
            c.Antialias = Antialias.None;
            var label = canvas.Label;
            for (int i=0;i<8;i++)
            {
                Button(1+49*i,2,45,36,null,i==(int)canvas.Tool || i == toolTip);
                var lines=Symbols[i].Split('/');
                bool inactive = i==5 && !canvas.CanUndo || i==6 && !canvas.CanRedo;
                for(int r=0;r<lines.Length;r++)
                for(int col=0;col<lines[r].Length;col++)
                    if(lines[r][col]=='#') Rect(14+i*49+col*2,11+r*2,2,2,inactive ? 0x867963 : ink);
            }
            Print(label,Left,Top,Grid);
            if (hover is >=0 and < BottleLabel.Count && canvas.Tool == LabelTool.Text)
                foreach (int i in canvas.StampIndices(hover%32,hover/32))
                    Rect(Left+i%32*Grid,Top+i/32*Grid,Grid,Grid,canvas.Ink,.85);
            if (grid)
            {
                for (int i=1;i<32;i++) Rect(Left+i*Grid,Top,1,288,edge,i%8==0?.34:.14);
                for (int i=1;i<24;i++) Rect(Left,Top+i*Grid,384,1,edge,i%8==0?.34:.14);
            }
            if (hover is >=0 and < BottleLabel.Count)
            {
                double x=Left+hover%32*Grid, y=Top+hover/32*Grid;
                c.LineWidth = 2; Color(0xffffff); c.Rectangle(x+1,y+1,10,10); c.Stroke();
                c.LineWidth = 1; Color(0x1d1411); c.Rectangle(x+2,y+2,8,8); c.Stroke();
            }
            Print(label,4,355,2);
            Text(t(Tools[toolTip<0 ? (int)canvas.Tool : toolTip]),136,355,124,14,brass);
            Text(hover >= 0 ? $"{hover%32+1}, {hover/32+1}" : "32 x 24",302,355,147,13,muted);
            Button(121,372,83,36,t("grid"),grid);
            Button(215,372,174,36,t("save"));
            Button(Side,2,99,36,t("ink"),!canvas.PaperMode);
            Button(Side+105,2,99,36,t("paper"),canvas.PaperMode);
            Rect(Side,46,204,24,edge);
            Rect(Side+2,48,95,20,canvas.ActiveColor);
            Text("#"+canvas.ActiveColor.ToString("X6"),Side+151,58,96,14);
            for(int j=0;j<3;j++)
            {
                int shift=(2-j)*8, y=89+j*25;
                Text("RGB"[j].ToString(),Side+7,y,14);
                Rect(Side+21,y-7,179,14,edge);
                for(int i=0;i<175;i++) Rect(Side+23+i,y-5,1,10,(canvas.ActiveColor & ~(255<<shift)) | (i*255/174)<<shift);
                int left=Side+23+(canvas.ActiveColor>>shift & 255)*175/255;
                Rect(left-3,y-10,7,20,edge);Rect(left-2,y-9,5,18,ink);
            }
            for(int i=0;i<Palette.Length;i++)
            {
                int x=Side+i%8*25, y=160+i/8*25;
                Rect(x,y,23,23,canvas.ActiveColor==Palette[i]?0xffffff:edge);
                Rect(x+2,y+2,19,19,Palette[i]);
            }
            Rect(Side,242,204,1,0x957947);
            Text(t("library"),Side+71,257,142,14,brass);
            Text(index,Side+177,257,53,12,muted);
            Button(Side,274,35,68,"<",false,saved == null);
            Button(Side+171,274,35,68,">",false,saved == null);
            if(saved != null) Print(saved,Side+55,272,3);
            else Text(t("empty"),Side+103,308,130,12,muted);
            Text(saved?.Name,Side+103,359,202,13);
            Button(Side,374,99,34,t("load"),false,saved==null);
            Button(Side+106,374,99,34,t(confirm?"confirm":"delete"),confirm,saved==null);
            surface.Flush();
            return surface;
        }
    }
}
