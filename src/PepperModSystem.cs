using Vintagestory.API.Common;
using Vintagestory.API.Server;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("PepperMod.Tests")]

namespace PepperMod
{
    public class PepperModSystem : ModSystem
    {
        private ICoreServerAPI server;

        public override void StartServerSide(ICoreServerAPI api)
        {
            server = api;
            server.Event.PlayerDisconnect += BlockPerennialPepperPlant.ClearHarvest;
        }

        public override void Dispose()
        {
            if (server != null) server.Event.PlayerDisconnect -= BlockPerennialPepperPlant.ClearHarvest;
            server = null;
            base.Dispose();
        }

        public override void Start(ICoreAPI api)
        {
            base.Start(api);

            api.RegisterBlockClass("BlockPerennialPepperPlant", typeof(BlockPerennialPepperPlant));
            api.RegisterBlockEntityClass("PerennialPepperPlant", typeof(BlockEntityPerennialPepperPlant));
            api.RegisterItemClass("ItemPepperSeeds", typeof(ItemPepperSeeds));
            api.RegisterItemClass("ItemPepperFood", typeof(ItemPepperFood));
            api.RegisterItemClass("ItemPepperBundle", typeof(ItemPepperBundle));
            api.RegisterItemClass("ItemPepperSauce", typeof(ItemPepperSauce));
            api.RegisterBlockClass("BlockSauceBottle", typeof(BlockSauceBottle));
            api.RegisterBlockClass("BlockHangingPepperBundle", typeof(BlockHangingPepperBundle));
            api.RegisterBlockEntityClass("HangingPepperBundle", typeof(BlockEntityHangingPepperBundle));
        }
    }
}
