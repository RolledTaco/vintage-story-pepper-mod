using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.Datastructures;

namespace PepperMod
{
    internal sealed class BottleLabel
    {
        internal const int Width = 32, Height = 24, Count = Width * Height;
        internal const int Blank = -1, Paper = 0xf2d598, MaxName = 32;
        internal const string Key = "peppermodLabel";
        public string Name { get; set; } = "";
        public int Background { get; set; } = Paper;
        public int[] Pixels { get; set; } = Enumerable.Repeat(Blank, Count).ToArray();

        internal static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var result = new StringBuilder();
            foreach (char c in text)
            {
                if (result.Length == MaxName) break;
                if (!char.IsControl(c) && !char.IsSurrogate(c) && c is not ('<' or '>' or '&' or '{' or '}')
                    && char.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.Format) result.Append(c);
            }
            return result.ToString().Trim();
        }

        internal bool Valid => Name != null && Name.Length <= MaxName && Name == Clean(Name)
            && Background is >= 0 and <= 0xffffff && Pixels is { Length: Count }
            && Array.TrueForAll(Pixels, c => c is >= Blank and <= 0xffffff);
        internal bool Empty => Background == Paper && Name.Length == 0 && Array.TrueForAll(Pixels, c => c == Blank);
        internal int Visible(int i) => Pixels[i] == Blank ? Background : Pixels[i];
        internal BottleLabel Clone() => new() { Name = Name, Background = Background, Pixels = (int[])Pixels.Clone() };

        internal static BottleLabel Read(ItemStack stack)
        {
            if (stack?.Attributes.GetTreeAttribute(Key) is not { } data) return new BottleLabel();
            var design = new BottleLabel {
                Name = data.GetString("name", ""), Background = data.GetInt("paper", Paper),
                Pixels = (data["pixels"] as IntArrayAttribute)?.value
            };
            return design.Valid ? design.Clone() : new BottleLabel();
        }

        internal void Apply(ItemStack stack)
        {
            if (!Valid || stack?.Block is not BlockSauceBottle || stack.StackSize != 1) return;
            if (Empty) { stack.Attributes.RemoveAttribute(Key); return; }
            var tree = new TreeAttribute();
            tree.SetString("name", Name);
            tree.SetInt("paper", Background);
            // The server replaces the whole design on each edit. Hash it once;
            // inventory rendering must not re-read 768 pixels per bottle per frame.
            tree.SetLong("design", unchecked((long)Fingerprint()));
            tree["pixels"] = new IntArrayAttribute((int[])Pixels.Clone());
            stack.Attributes[Key] = tree;
        }

        internal static long DesignId(ItemStack stack)
        {
            if (stack?.Attributes.GetTreeAttribute(Key) is not { } data) return 0;
            return data.HasAttribute("design") ? data.GetLong("design") : unchecked((long)Read(stack).Fingerprint());
        }

        internal ulong Fingerprint()
        {
            unchecked
            {
                ulong hash = 14695981039346656037UL;
                void Mix(uint value) => hash = (hash ^ value) * 1099511628211UL;
                Mix((uint)Background);
                foreach (int pixel in Pixels) Mix((uint)pixel);
                foreach (char c in Name) Mix(c);
                return hash;
            }
        }
    }

    internal enum LabelTool { Pencil, Erase, Fill, Picker, Text }

    internal sealed class LabelCanvas
    {
        private const int W = BottleLabel.Width, H = BottleLabel.Height;
        private readonly List<BottleLabel> past = new(), future = new();
        private int last = -1;
        internal BottleLabel Label { get; private set; }
        internal int Ink = 0x742e22;
        internal bool PaperMode;
        internal LabelTool Tool;
        internal string Stamp = "";
        internal int ActiveColor => PaperMode ? Label.Background : Ink;
        internal bool CanUndo => past.Count != 0;
        internal bool CanRedo => future.Count != 0;
        internal LabelCanvas(BottleLabel label) { Label = label.Clone(); }

        internal void Remember()
        {
            if (past.Count >= 64) past.RemoveAt(0);
            past.Add(Label.Clone());
            future.Clear();
        }

        internal void SetColor(int color, bool begin = true)
        {
            if (color is < 0 or > 0xffffff) return;
            if (PaperMode)
            {
                if (begin) Remember();
                Label.Background = color;
            }
            else Ink = color;
        }

        internal void StepHistory(bool redo)
        {
            End();
            var take = redo ? future : past;
            if (take.Count == 0) return;
            (redo ? past : future).Add(Label);
            Label = take[^1];
            take.RemoveAt(take.Count - 1);
        }

        internal void Replace(BottleLabel next)
        {
            if (!next.Valid) return;
            End(); Remember();
            Label = next.Clone();
        }

        internal void Clear()
        {
            End(); Remember();
            Array.Fill(Label.Pixels, BottleLabel.Blank);
        }

        internal void Begin(int x, int y, bool erase = false)
        {
            if ((uint)x >= W || (uint)y >= H) return;
            int index = x + y * W;
            End();
            if (!erase && Tool == LabelTool.Picker)
            {
                SetColor(Label.Visible(index));
                Tool = LabelTool.Pencil;
                return;
            }
            if (!erase && Tool == LabelTool.Text && string.IsNullOrWhiteSpace(Stamp)) return;
            Remember();
            if (!erase && Tool == LabelTool.Fill)
            {
                int before = Label.Pixels[index];
                if (before == Ink) return;
                var todo = new Queue<int>();
                void Push(int i) {
                    if (Label.Pixels[i] != before) return;
                    Label.Pixels[i] = Ink;
                    todo.Enqueue(i);
                }
                Push(index);
                while (todo.TryDequeue(out int i))
                {
                    if (i % W > 0) Push(i-1);
                    if (i % W < W-1) Push(i+1);
                    if (i >= W) Push(i-W);
                    if (i < W*(H-1)) Push(i+W);
                }
                return;
            }
            if (!erase && Tool == LabelTool.Text)
            {
                foreach (int i in StampIndices(x, y)) Label.Pixels[i] = Ink;
                return;
            }
            stroke = erase || Tool == LabelTool.Erase ? BottleLabel.Blank : Ink;
            last = index;
            Label.Pixels[index] = stroke;
        }

        private int stroke;
        internal void End() => last = -1;
        internal void Drag(int x, int y)
        {
            if (last < 0 || (uint)x >= W || (uint)y >= H) return;
            int px = last % W, py = last / W;
            int steps = Math.Max(Math.Abs(x-px), Math.Abs(y-py));
            for (int i = 1; i <= steps; i++)
            {
                int ix = px + (int)Math.Round((x-px)*i/(double)steps);
                int iy = py + (int)Math.Round((y-py)*i/(double)steps);
                Label.Pixels[iy*W+ix] = stroke;
            }
            last = y*W+x;
        }

        // Five three-bit rows per glyph. Stamps become ordinary pixels so other
        // computers do not need the author's fonts and the eraser works on letters.
        private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789 .!?-+:/#'&";
        private static readonly string[] Font = {
            "25755","65656","34443","65556","74647","74644","34553","55755","72227","11152",
            "55655","44447","57755","57775","25552","65644","25573","65655","34216","72222",
            "55557","55552","55775","55255","55222","71247",
            "75557","26227","71247","71217","55711","74617","34652","71122","75757","75316",
            "00000","00002","22202","61202","00700","02720","02020","11244","75757","22000","25253"
        };

        internal IEnumerable<int> StampIndices(int x, int y)
        {
            string letters = BottleLabel.Clean(Stamp).ToUpperInvariant();
            if (letters.Length == 0) yield break;
            x = Math.Clamp(x, 0, W - Math.Min(8, letters.Length)*4 + 1);
            y = Math.Clamp(y, 0, H - ((letters.Length+7)/8)*6 + 1);
            for (int i = 0; i < letters.Length; i++)
            {
                int pos = Alphabet.IndexOf(letters[i]);
                string glyph = Font[pos < 0 ? Alphabet.IndexOf('?') : pos];
                for (int dy = 0; dy < 5; dy++)
                for (int dx = 0; dx < 3; dx++)
                    if (((glyph[dy]-'0') & (4 >> dx)) != 0)
                        yield return (y+i/8*6+dy)*W + x+i%8*4+dx;
            }
        }
    }
}
