using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>What people who mean to stay somewhere bring on their backs. It is no more than ten bundles hold, some room is left for what they find, and it is worth nothing until somebody does the work: food for the days before the land feeds them, seed that will grow where they are going, and the makings of a first roof.</summary>
public class Provisions(ICoreServerAPI api, Fields fields)
{
    /// <summary>Days of food in each pack. Bread for the first of them, cured meat for when the bread has gone mouldy.</summary>
    const float Bread = 3.5f, Meat = 3.5f;
    Item? Find(string code) => api.World.GetItem(new AssetLocation("game:" + code)); IGameCalendar Cal => api.World.Calendar;
    void Give(Entity e, CollectibleObject? c, float n) { if (c != null && e is EntityAgent a) a.TryGiveItemStack(new ItemStack(c, Math.Clamp((int)Math.Ceiling(n), 1, c.MaxStackSize))); }
    static float Days(CollectibleObject? c, float days) => c == null ? 0 : days * EntityBehaviorBody.Daily / Math.Max(1, Surroundings.Eaten(c));

    /// <param name="share">How much of the food for the road is still in there.</param>
    public void Pack(List<Entity> people, BlockPos to, float share = 1)
    {
        var (seeds, after) = Seeds(to); var tools = new[] { "axe-flint", "hoe-flint", "spear-generic-flint" }; int i = 0;
        // a household shares its tools out, so that between them they have all of them
        foreach (var house in people.GroupBy(e => e.GetBehavior<EntityBehaviorBody>()?.Kin ?? "")) foreach (var e in house)
        {
            if (e.GetBehavior<EntityBehaviorPack>() is { } back) back.Worn = 1; /* how else would they have carried it */ Give(e, Find("knife-generic-flint"), 1); Give(e, Find(tools[i % tools.Length]), 1); if (house.Count() == 1) Give(e, Find(tools[(i + 1) % tools.Length]), 1);
            var bread = Find("bread-spelt-perfect"); var meat = Find("redmeat-cured"); Give(e, bread, Days(bread, Bread * share)); Give(e, meat, Days(meat, Meat * share)); if (seeds.Count > 0) Give(e, seeds[i % seeds.Count], 64); if (after.Count > 0) Give(e, after[i % after.Count], 24); /* a ripe plant gives back little more than the seed it came from, so what they sow in the first year is what they brought */ Give(e, Find("stick"), 48); Give(e, Find("drygrass"), 48); if (i % 4 == 2) Give(e, api.World.GetBlock(new AssetLocation("game:woodbucket")), 1); if (i % 3 == 1) Give(e, api.World.GetBlock(new AssetLocation("game:wateringcan-brown-fired")), 1); i++;
        }
    }
    /// <summary>Whoever sets out asks first what grows there: something quick to eat soon, and what gives most for its time after that.</summary>
    (List<CollectibleObject> now, List<CollectibleObject> after) Seeds(BlockPos to)
    {
        float Due((CollectibleObject seed, Plant plant, float gives) p) => fields.Due(p.plant, to, .5f, 60); var good = fields.All.Where(p => p.Key is ItemPlantableSeed && p.Value.Food > 0).Select(p => (seed: p.Key, plant: p.Value, gives: fields.Yields(p.Value, to, .5f, 60))).Where(p => p.gives > 0).ToList(); if (good.Count == 0) return ([], []);
        var quick = good.OrderBy(Due).Take(2); var rich = good.OrderByDescending(p => p.gives / Due(p)).Take(2); var most = good.OrderByDescending(p => p.gives).Take(1); 
        // the beds are empty again when the first crop is in, and by then it is another season: something for that, and something that keeps through a winter
        float next = good.Min(Due) + 2; var then = fields.All.Where(p => p.Key is ItemPlantableSeed && p.Value.Food > 0).Select(p => (seed: p.Key, plant: p.Value, gives: fields.Yields(p.Value, to, .5f, 40, next))).Where(p => p.gives > 0).OrderByDescending(p => p.gives / p.plant.Days).ToList();
        return (quick.Concat(rich).Concat(most).Select(p => p.seed).Distinct().ToList(), then.Take(1).Concat(then.Where(p => p.plant.Keeps > 60).Take(2)).Select(p => p.seed).Distinct().ToList());
    }
}
