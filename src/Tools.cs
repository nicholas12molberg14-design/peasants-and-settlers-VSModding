using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Hearthfolk;

/// <summary>A tool that can be struck from one stone and tied to one stick.</summary>
public record Making(Item Tool, EnumTool Kind, CollectibleObject Stone);

/// <summary>Which tools can be made with nothing but a stone and a stick, read from the game's own knapping and crafting recipes. What each is good for is read from the blocks, in <see cref="Surroundings"/>.</summary>
public class Tools(ICoreServerAPI api)
{
    List<Making>? all;
    public List<Making> All => all ??= Find();
    List<Making> Find()
    {
        var heads = api.GetKnappingRecipes().Where(r => r.Output?.ResolvedItemStack != null && r.Ingredient?.ResolvedItemStack != null).Select(r => (head: r.Output!.ResolvedItemStack!, stone: r.Ingredient!.ResolvedItemStack!.Collectible)).ToList();
        var stick = api.World.GetItem(new AssetLocation("game:stick")); var found = new List<Making>(); if (stick == null) return found; var wood = new ItemStack(stick);
        foreach (var g in api.World.GridRecipes)
        {
            if (g.Output?.ResolvedItemStack?.Collectible is not Item { Tool: { } kind } tool) continue;
            var parts = (g.ResolvedIngredients ?? g.Ingredients?.Values.ToArray() ?? []).Where(i => i != null).ToList(); if (parts.Count != 2) continue;
            foreach (var (head, stone) in heads) if (parts.Any(i => i!.SatisfiesAsIngredient(head)) && parts.Any(i => i!.SatisfiesAsIngredient(wood)) && !found.Any(f => f.Tool == tool && f.Stone == stone)) found.Add(new(tool, kind, stone));
        }
        return found;
    }
    /// <summary>One of each kind to judge by, for somebody who has none yet.</summary>
    public IEnumerable<Making> Kinds => All.GroupBy(m => m.Kind).Select(g => g.First());
    public bool Useful(CollectibleObject c) => All.Any(m => m.Stone == c);
}
