using System;
using System.Collections.Generic;
using ProtoBuf;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Config;
using Vintagestory.API.Server;

namespace PepperMod
{
    [ProtoContract]
    internal sealed class LabelMessage
    {
        [ProtoMember(1)] public int Slot { get; set; }
        [ProtoMember(2)] public long Session { get; set; }
        [ProtoMember(3)] public string Title { get; set; }
        [ProtoMember(4)] public int Background { get; set; }
        [ProtoMember(5, IsPacked = true, DataFormat = DataFormat.ZigZag)] public int[] Pixels { get; set; }

        internal static LabelMessage From(int slot, long session, BottleLabel label) => new() {
            Slot = slot, Session = session, Title = label.Name, Background = label.Background,
            Pixels = (int[])label.Pixels.Clone()
        };
        internal BottleLabel Decode()
        {
            var label = new BottleLabel { Name = Title ?? "", Background = Background, Pixels = Pixels };
            return label.Valid ? label : null;
        }
    }

    public sealed class LabelSystem : ModSystem
    {
        private const string Channel = "peppermod:labels";
        internal const string Hotkey = "peppermod-label";
        private ICoreServerAPI server;
        private IClientNetworkChannel channel;
        private IServerNetworkChannel serverChannel;
        private LabelDialog dialog;
        private long next;
        private readonly Dictionary<string, (int Slot, long Session, ItemStack Bottle)> edits = new();

        public override void StartServerSide(ICoreServerAPI api)
        {
            server = api;
            serverChannel = api.Network.RegisterChannel(Channel).RegisterMessageType<LabelMessage>();
            serverChannel.SetMessageHandler<LabelMessage>(Handle);
            api.Event.PlayerDisconnect += Disconnect;
        }

        private void Disconnect(IServerPlayer player) => edits.Remove(player.PlayerUID);

        private void Handle(IServerPlayer player, LabelMessage msg)
        {
            var inventory = player.InventoryManager;
            var slot = inventory.ActiveHotbarSlot;
            var bottle = slot?.Itemstack;
            if (inventory.ActiveHotbarSlotNumber != msg.Slot || bottle?.Block is not BlockSauceBottle || bottle.StackSize != 1)
            {
                Disconnect(player);
                player.SendIngameError("peppermod-label", Lang.Get("peppermod:label-need"));
                return;
            }
            if (msg.Session == 0)
            {
                // A session identifies the actual stack, not just its hotbar position.
                long id = ++next;
                edits[player.PlayerUID] = (msg.Slot, id, bottle);
                serverChannel.SendPacket(LabelMessage.From(msg.Slot, id, BottleLabel.Read(bottle)), player);
                return;
            }
            if (!edits.Remove(player.PlayerUID, out var edit) || edit.Session != msg.Session
                || edit.Slot != msg.Slot || !ReferenceEquals(edit.Bottle, bottle) || msg.Decode() is not { } label)
            {
                player.SendIngameError("peppermod-label", Lang.Get("peppermod:label-changed"));
                return;
            }
            label.Apply(bottle);
            slot.MarkDirty();
            inventory.BroadcastHotbarSlot();
        }

        public override void StartClientSide(ICoreClientAPI api)
        {
            channel = api.Network.RegisterChannel(Channel).RegisterMessageType<LabelMessage>();
            channel.SetMessageHandler<LabelMessage>(msg => {
                if (api.World?.Player?.InventoryManager is not { } inv || msg.Session == 0 || msg.Slot != inv.ActiveHotbarSlotNumber
                    || inv.ActiveHotbarSlot?.Itemstack is not { Block: BlockSauceBottle, StackSize: 1 }
                    || msg.Decode() is not { } design || dialog?.IsOpened() == true) return;
                dialog?.Dispose();
                dialog = new LabelDialog(api, design, label => channel.SendPacket(LabelMessage.From(msg.Slot, msg.Session, label)));
                dialog.TryOpen();
            });
            api.Input.RegisterHotKey(Hotkey, Lang.Get("peppermod:label-open"), GlKeys.L, HotkeyType.GUIOrOtherControls);
            api.Input.SetHotKeyHandler(Hotkey, _ => {
                if (dialog?.IsOpened() == true || api.World?.Player?.InventoryManager is not { } inv
                    || inv.ActiveHotbarSlot?.Itemstack?.Block is not BlockSauceBottle) return false;
                if (inv.ActiveHotbarSlot.StackSize != 1 || !channel.Connected)
                    api.TriggerIngameError(this, Hotkey, Lang.Get("peppermod:label-need"));
                else channel.SendPacket(new LabelMessage { Slot = inv.ActiveHotbarSlotNumber });
                return true;
            });
        }

        public override void Dispose()
        {
            if (server != null) server.Event.PlayerDisconnect -= Disconnect;
            edits.Clear();
            if (dialog?.IsOpened() == true) dialog.TryClose();
            dialog?.Dispose();
            dialog = null;
            server = null;
            base.Dispose();
        }
    }
}
