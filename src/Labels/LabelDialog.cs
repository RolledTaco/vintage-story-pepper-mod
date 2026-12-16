using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;

namespace PepperMod
{
    internal sealed class LabelDialog : GuiDialog
    {
        private const string File = "peppermod-labels.json";
        private readonly LabelCanvas canvas;
        private readonly List<BottleLabel> library;
        private readonly Action<BottleLabel> send;
        private LabelPanel panel;
        private GuiElementTextInput name, stamp;
        private int selected;
        private bool confirmDelete;

        public override string ToggleKeyCombinationCode => null;
        public override bool UnregisterOnClose => true;
        internal LabelDialog(ICoreClientAPI client, BottleLabel label, Action<BottleLabel> apply) : base(client)
        {
            canvas = new LabelCanvas(label);
            send = apply;
            try
            {
                library = (client.LoadModConfig<List<BottleLabel>>(File) ?? [])
                    .Where(s => s?.Valid == true).Take(128).ToList();
            }
            catch (Exception e)
            {
                client.Logger.Warning("Pepper Mod: could not read {0}: {1}", File, e.Message);
                library = new();
            }
            Compose();
        }

        private void Compose()
        {
            // Vintage Story sizes its native title bar independently of our content.
            const double width = LabelPanel.Width + 32, height = LabelPanel.Height + 158, title = 32;
            double scale = Math.Min(1, Math.Min((capi.Render.FrameWidth - 20) / (RuntimeEnv.GUIScale * width),
                ((capi.Render.FrameHeight - 20) / RuntimeEnv.GUIScale - title) / (height - title)));
            scale = Math.Max(.25, scale);
            ElementBounds At(double x, double y, double w, double h) => ElementBounds.Fixed(x*scale, title+(y-title)*scale, w*scale, h*scale);
            ElementBounds Frame() => ElementBounds.Fixed(0,0,width*scale,title+(height-title)*scale);
            var bounds = Frame().WithAlignment(EnumDialogArea.CenterMiddle);
            var inputFont = CairoFont.WhiteSmallText().WithFontSize((float)(scale*16));
            GuiElementTextButton Button(string key, ActionConsumable click, double x, double w)
            {
                CairoFont Font() => CairoFont.SmallButtonText(EnumButtonStyle.Normal).WithFontSize((float)(scale*15));
                return new GuiElementTextButton(capi, T(key), Font(), Font().WithColor(GuiStyle.ActiveButtonTextColor),
                    click, At(x, height - 46, w, 30), EnumButtonStyle.Normal);
            }
            panel = new LabelPanel(capi, At(16, 104, LabelPanel.Width, LabelPanel.Height), canvas, LibraryAction, NameChanged);
            var composer = capi.Gui.CreateCompo("peppermod-bottle-labels", bounds)
                .AddShadedDialogBG(Frame())
                .AddDialogTitleBar(T("title"), () => TryClose())
                .AddStaticText(T("name"), CairoFont.WhiteDetailText().WithFontSize((float)(14*scale)), At(16, 38, 282, 20))
                .AddStaticText(T("text"), CairoFont.WhiteDetailText().WithFontSize((float)(14*scale)), At(327, 38, 282, 20))
                .AddTextInput(At(16, 59, 292, 32), s => canvas.Label.Name = BottleLabel.Clean(s), inputFont, "name")
                .AddTextInput(At(327, 59, 303, 32), s => {
                    canvas.Stamp = s;
                    if (s.Length > 0) canvas.Tool = LabelTool.Text;
                    panel.Refresh();
                }, inputFont, "stamp")
                .AddInteractiveElement(panel, "art")
                .AddInteractiveElement(Button("cancel",TryClose,16,111),"cancel")
                .AddInteractiveElement(Button("apply",Apply,width - 179,163),"apply");
            SingleComposer = composer.Compose(false);
            name = composer.GetTextInput("name");
            stamp = composer.GetTextInput("stamp");
            name.SetMaxLength(BottleLabel.MaxName);
            stamp.SetMaxLength(BottleLabel.MaxName);
            name.SetValue(canvas.Label.Name);
            stamp.SetPlaceHolderText("HOT");
            RefreshLibrary();
        }

        private bool Apply()
        {
            canvas.Label.Name = BottleLabel.Clean(name.GetText());
            send(canvas.Label.Clone());
            return TryClose();
        }

        private static string T(string key) => Lang.Get("peppermod:label-" + key);
        private void NameChanged() => name.SetValue(canvas.Label.Name);

        private void RefreshLibrary()
        {
            selected = Math.Clamp(selected, 0, Math.Max(0, library.Count-1));
            panel.Selected = library.Count == 0 ? null : library[selected];
            panel.Position = library.Count == 0 ? "" : (selected+1) + " / " + library.Count;
            panel.ConfirmDelete = confirmDelete;
            panel.Refresh();
        }

        private void LibraryAction(int action)
        {
            bool confirmed = confirmDelete;
            confirmDelete = false;
            var before = library.ToArray();
            int original = selected;
            if (action == 0)
            {
                var design = canvas.Label.Clone();
                design.Name = BottleLabel.Clean(name.GetText());
                if (design.Name == "") { capi.TriggerIngameError(this, "label-name", T("notitle")); return; }
                int i = library.FindIndex(s => s.Fingerprint() == design.Fingerprint());
                if (i >= 0) selected = i;
                else if (library.Count < 128) { library.Insert(0, design); selected = 0; }
                else { capi.TriggerIngameError(this, "label-full", T("full")); return; }
            }
            else if (library.Count > 0)
            {
                if (action == 1 || action == 2) selected = (selected + (action == 1 ? -1 : 1) + library.Count) % library.Count;
                if (action == 3) { canvas.Replace(library[selected]); NameChanged(); }
                if (action == 4)
                {
                    if (confirmed) library.RemoveAt(selected);
                    else confirmDelete = true;
                }
            }
            if (action == 0 || (action == 4 && confirmed))
            {
                try { capi.StoreModConfig(library, File); }
                catch (Exception e)
                {
                    capi.Logger.Warning("Pepper Mod: could not save label designs: {0}", e.Message);
                    library.Clear(); library.AddRange(before); selected = original;
                    capi.TriggerIngameError(this, "label-save", T("savefailed"));
                }
            }
            RefreshLibrary();
        }

        public override void OnKeyDown(KeyEvent args)
        {
            if (!name.HasFocus && !stamp.HasFocus && (args.CtrlPressed || args.CommandPressed)
                && args.KeyCode is (int)GlKeys.Z or (int)GlKeys.Y)
            {
                canvas.StepHistory(args.ShiftPressed || args.KeyCode == (int)GlKeys.Y);
                NameChanged();
                panel.Refresh();
                args.Handled = true;
                return;
            }
            base.OnKeyDown(args);
        }
    }
}
