using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What a person can carry. The game's villagers have six slots, which three tools and some firewood fill; these have as many as a player's bar, and three more for every basket they have woven, up to the four bags a player can wear.</summary>
public class EntityBehaviorPack : EntityBehaviorVillagerInv
{
    public const string Code = HearthfolkSystem.Id + ".pack"; public const int Bar = 10, Holds = 3, Most = 4, /* reeds in one, going by the game's own recipe */ Tops = 10; readonly InventoryGeneric own;
    public EntityBehaviorPack(Entity entity) : base(entity) => own = new(Bar + Holds * Most, null, null, (i, inv) => new Pocket(inv, i, this));
    public override InventoryBase Inventory => own;
    public override string InventoryClassName => "pack";
    public override string PropertyName() => Code;
    public int Worn { get => entity.WatchedAttributes.GetInt(HearthfolkSystem.Id + ":baskets"); set => entity.WatchedAttributes.SetInt(HearthfolkSystem.Id + ":baskets", value); }
    public int Free => own.OfType<Pocket>().Count(s => s.Empty && s.Open);
    public override void Initialize(EntityProperties properties, JsonObject attributes) { own.LateInitialize("pack-" + entity.EntityId, entity.World.Api); base.Initialize(properties, attributes); }
    /// <summary>A basket outlives whoever wove it.</summary>
    public override void OnEntityDeath(DamageSource damageSourceForDeath)
    {
        if (entity.World.Side == EnumAppSide.Server && Worn > 0 && entity.World.GetItem(new AssetLocation("game:basket-normal-reed")) is { } b) { entity.World.SpawnItemEntity(new ItemStack(b, Worn), entity.Pos.XYZ); Worn = 0; } base.OnEntityDeath(damageSourceForDeath);
    }
}
/// <summary>One bundle. Those past the first ten need a basket to go in.</summary>
public class Pocket(InventoryBase inv, int at, EntityBehaviorPack pack) : ItemSlot(inv)
{
    public bool Open => at < EntityBehaviorPack.Bar + EntityBehaviorPack.Holds * pack.Worn;
    public override bool CanHold(ItemSlot from) => Open && base.CanHold(from);
    public override bool CanTakeFrom(ItemSlot from, EnumMergePriority priority = EnumMergePriority.AutoMerge) => Open && base.CanTakeFrom(from, priority);
}
