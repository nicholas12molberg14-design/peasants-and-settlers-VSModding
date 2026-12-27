using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What a person can carry. The game's villagers have six slots, which three tools and some firewood fill; these have as many as a player's bar.</summary>
public class EntityBehaviorPack(Entity entity) : EntityBehaviorVillagerInv(entity)
{
    public const string Code = HearthfolkSystem.Id + ".pack"; readonly InventoryGeneric own = new(10, null, null);
    public override InventoryBase Inventory => own;
    public override string InventoryClassName => "pack";
    public override string PropertyName() => Code;
    public override void Initialize(EntityProperties properties, JsonObject attributes) { own.LateInitialize("pack-" + entity.EntityId, entity.World.Api); base.Initialize(properties, attributes); }
}
