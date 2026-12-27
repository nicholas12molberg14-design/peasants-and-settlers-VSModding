# Peasants and settlers (working name)

A Vintage Story mod, for 1.22.7. People who keep themselves alive and build what they need, with or without a player nearby.

The code calls itself `hearthfolk` until the name is settled. `tools/rename.sh <id> <Name>` changes it everywhere at once. Do that before anyone keeps a world, because saved people are stored under the id.

## What works so far

Seven people with nothing. They forage, learn which mushrooms hurt, fetch wood, light a fire, sit by it, sleep, share food and can die.

They also build. Nobody has a plan of a hut. The people at one fire know where the wind and the wet get at the places they sit and sleep, and that gives the shelter its shape: how far round the fire it goes, how steep it stands and how far it reaches overhead. It is one continuous form, bent poles with rods woven through them, thatched with pulled grass, or with leafy boughs where no grass grows, in whatever wood is nearby. It is cut into ordinary chiselled blocks only when it is built. The next piece of work goes where it keeps out the most, frame first, then thatch from the ground up.

Tools come from the same weighing. Nobody is told to make an axe. When somebody sees that cutting a tree or a patch of grass would beat what their hands can do, by more than it costs to find a stone and strike it, they do that first. Which tools a stone and a stick can make, and what each is good for, is read from the game's own recipes, drops and mining speeds. Unsure hands break the stone about half the time and get better by doing it or watching. Tools wear out.

They eat what the land has. A knife gets the roots of reeds, wild crops are anyone's, and whatever the game says turns into food over a fire goes on the fire. They hunt when the meat on an animal is worth the walk and the throws it would take. A thrown spear is a real thing in the air: how far it strays comes from the thrower's practice, and it hits what it meets. Animals that run from players run from these people too, from as far off as they notice a player on tiptoe. Nobody hunts what bites back, what is tame, or what is swimming, and nobody throws with a person in the way. Where the land is poor, hungry people go farther. By the fire they tell each other which foods made them ill, and those who have food give some to those who have less.

They plant. Each person asks what one more plant would feed them from now on: less for being a long way off, nothing if the cold would get it first, and little to somebody who is starving today. So wild food comes first and fields grow when there is a little to spare. How long things take, how much they give and what kills them is read from the game's own crops and bushes. A knife takes a cutting from a wild bush, a hoe turns the ground, and the ground is chosen by how wet, rich and near it is, and by what is already growing next to it. Nobody draws a field. Grain can be eaten or sown, by the same person's choice. What a player planted is the player's.

Nobody follows a schedule. Whenever someone is free they compare everything in reach by what it would do for them against the time it takes, and do the best of it. What a block is good for is read from its own drops, food value and burning properties, so blocks from other mods count too.

| File | What it holds |
| --- | --- |
| `src/EntityBehaviorBody.cs` | Warmth, tiredness, and what a person has learned about food |
| `src/Surroundings.cs` | What lies around, shared by everyone so a crowd costs little |
| `src/Shelter.cs` | Where the weather gets in, and which piece of work would stop the most of it |
| `src/Hood.cs` | The shape of a shelter, from the people, the wind and the wet |
| `src/Tools.cs` | Which tools can be made from a stone and a stick |
| `src/Footing.cs` | Where people can get to and back from, and the way out for those who are shut in |
| `src/AiTaskWary.cs` | Running from what bites, unless a fire is burning close by |
| `src/Fields.cs` | What can be planted, what it would give, and where it would do best |
| `src/EntityBehaviorPack.cs` | What a person can carry |
| `src/Game.cs` | Animals as food: what is on them, how near they let people come, and throwing |
| `src/Carving.cs` | The crafts, and the carving they fill in |
| `src/AiTaskLive.cs` | Weighing what to do next, and doing it |
| `assets/hearthfolk/entities/peasant.json` | The person. It points to the game's own villager shapes and clothes and copies none of them |

## Try it

You need the .NET 10 SDK. Set `VINTAGE_STORY` to your game folder, the one with `VintagestoryAPI.dll`.

```
sh tools/pack.sh
```

Put the zip from `build/` in your `Mods` folder. In a world, with creative rights:

- `/folk arrive 7` makes seven people turn up around you
- `/folk list` says how each of them is doing

## Test it

`VINTAGE_STORY=<server folder> sh tests/ingame/run.sh [seed] [port]` starts a real server, puts seven people in a wild spot and writes down what happens every minute. `FOLK_MINUTES`, `FOLK_HOUR` and `FOLK_DAY` set how long and when. Two real minutes are one game hour. `FOLK_GAME` takes a list of animals to put nearby, and gives everyone a spear and a knife, to watch the hunting by itself. `FOLK_SKIP` lets that many days pass at once half way through, to see what was planted ripen. `FOLK_PUT=x,y,z` sets the people down in a spot of your choice, such as a hole, and `FOLK_CLIMB=x,y,z` works out alone how much earth has to be moved to get out of it.

Never commit game files or DLLs here.
