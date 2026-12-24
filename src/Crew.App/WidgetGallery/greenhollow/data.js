// What there is in Greenhollow: goods, recipes, animals, things to build, and what each level opens.
const Data = (() => {
  const MIN = 60e3, CELL = 1.2, PLOT = 8, PLOTS = 5, SIDE = PLOT * PLOTS;
  // town: what the town market pays. Teammates usually pay about two and a half times that.
  const ITEMS = {
    wheat: { n: "Wheat", town: 2, xp: 1 }, corn: { n: "Corn", town: 3, xp: 2 }, carrot: { n: "Carrots", town: 5, xp: 3 }, tomato: { n: "Tomatoes", town: 9, xp: 5 }, strawberry: { n: "Strawberries", town: 12, xp: 6 },
    pumpkin: { n: "Pumpkins", town: 16, xp: 8 }, sunflower: { n: "Sunflowers", town: 18, xp: 9 }, cabbage: { n: "Cabbages", town: 22, xp: 11 }, lavender: { n: "Lavender", town: 26, xp: 13 },
    apple: { n: "Apples", town: 14, xp: 6 }, cherry: { n: "Cherries", town: 18, xp: 7 }, egg: { n: "Eggs", town: 8, xp: 4 }, milk: { n: "Milk", town: 22, xp: 9 }, wool: { n: "Wool", town: 40, xp: 16 },
    flour: { n: "Flour", town: 5, xp: 2 }, feed: { n: "Feed", town: 3, xp: 1 }, bread: { n: "Bread", town: 26, xp: 10 }, butter: { n: "Butter", town: 56, xp: 22 }, cheese: { n: "Cheese", town: 90, xp: 36 },
    pie: { n: "Apple pie", town: 96, xp: 38 }, pumpkinpie: { n: "Pumpkin pie", town: 78, xp: 31 }, tart: { n: "Jam tart", town: 150, xp: 60 }, cheesecake: { n: "Cheesecake", town: 205, xp: 82 },
  };
  /** A bed takes 3 and gives 6. seed: coins for the three when you have none. */
  const CROPS = { wheat: { lvl: 1, min: .5, seed: 4 }, corn: { lvl: 2, min: .75, seed: 7 }, carrot: { lvl: 4, min: 2, seed: 12 }, tomato: { lvl: 7, min: 10, seed: 22 }, strawberry: { lvl: 8, min: 20, seed: 30 }, pumpkin: { lvl: 9, min: 45, seed: 40 }, sunflower: { lvl: 10, min: 60, seed: 45 }, cabbage: { lvl: 11, min: 120, seed: 55 }, lavender: { lvl: 12, min: 240, seed: 65 } };
  /** cost: coins to learn it (0: comes with the building). */
  const RECIPES = {
    flour: { at: "mill", lvl: 1, cost: 0, min: 1 / 3, need: { wheat: 2 }, gives: 1 }, feed: { at: "mill", lvl: 2, cost: 0, min: .5, need: { wheat: 1, corn: 1 }, gives: 3 },
    bread: { at: "bakery", lvl: 3, cost: 0, min: 1, need: { flour: 2, egg: 1 }, gives: 1 }, pie: { at: "bakery", lvl: 7, cost: 450, min: 15, need: { flour: 2, milk: 1, apple: 3 }, gives: 1 }, pumpkinpie: { at: "bakery", lvl: 9, cost: 700, min: 20, need: { flour: 2, egg: 1, pumpkin: 2 }, gives: 1 }, tart: { at: "bakery", lvl: 13, cost: 1600, min: 40, need: { flour: 2, butter: 1, strawberry: 4 }, gives: 1 }, cheesecake: { at: "bakery", lvl: 15, cost: 2600, min: 60, need: { flour: 2, egg: 2, cheese: 1, strawberry: 3 }, gives: 1 },
    butter: { at: "dairy", lvl: 5, cost: 0, min: 6, need: { milk: 2 }, gives: 1 }, cheese: { at: "dairy", lvl: 13, cost: 1800, min: 30, need: { milk: 3 }, gives: 1 },
  };
  const ANIMALS = { hen: { n: "Hen", home: "coop", lvl: 2, cost: 50, up: 1.3, gives: "egg", min: 1.5, eats: 1 }, cow: { n: "Cow", home: "pen", lvl: 4, cost: 300, up: 1.45, gives: "milk", min: 5, eats: 2 }, sheep: { n: "Sheep", home: "pen", lvl: 8, cost: 900, up: 1.5, gives: "wool", min: 30, eats: 2 } };
  /** w x h: cells it stands on. cost grows by `up` with each one owned; most: how many a level allows. */
  const THINGS = {
    bed: { n: "Field", w: 4, h: 4, lvl: 1, cost: 30, up: 1.09, most: l => Math.min(40, 4 + l * 2 + (l > 2 ? 2 : 0)), tab: "Farm", d: "Grows 6 at a time" },
    coop: { n: "Coop", w: 3, h: 3, lvl: 2, cost: 120, up: 8, most: l => l >= 14 ? 2 : 1, holds: 6, tab: "Animals", d: "Room for 6 hens" }, pen: { n: "Pasture", w: 6, h: 6, lvl: 4, cost: 400, up: 4, most: l => l >= 16 ? 3 : l >= 10 ? 2 : 1, holds: 4, tab: "Animals", d: "Room for 4 animals" },
    mill: { n: "Mill", w: 4, h: 4, lvl: 1, cost: 1500, up: 3, most: l => l >= 15 ? 2 : 1, tab: "Farm", d: "Flour and feed" }, bakery: { n: "Bakery", w: 4, h: 5, lvl: 3, cost: 350, up: 12, most: l => l >= 18 ? 2 : 1, tab: "Farm", d: "Bread and pies" }, dairy: { n: "Dairy", w: 4, h: 4, lvl: 5, cost: 900, up: 6, most: l => l >= 17 ? 2 : 1, tab: "Farm", d: "Butter and cheese" },
    apple: { n: "Apple tree", w: 2, h: 2, lvl: 6, cost: 320, up: 1.25, most: () => 12, gives: "apple", yield: 3, min: 60, tab: "Trees", d: "3 apples, 1 h" }, cherry: { n: "Cherry tree", w: 2, h: 2, lvl: 10, cost: 650, up: 1.25, most: () => 12, gives: "cherry", yield: 4, min: 120, tab: "Trees", d: "4 cherries, 2 h" },
    house: { n: "House", w: 5, h: 8, fixed: true }, barn: { n: "Barn", w: 6, h: 7, fixed: true }, stand: { n: "Store", w: 5, h: 2, fixed: true }, board: { n: "Orders", w: 2, h: 1, fixed: true }, well: { n: "Well", w: 2, h: 2, fixed: true },
    path: { n: "Path", w: 1, h: 1, lvl: 1, cost: 5, up: 1, most: () => 200, tab: "Pretty", d: "Worn earth", flat: true }, "flowers-0": { n: "Poppies", w: 2, h: 2, lvl: 2, cost: 25, up: 1.05, most: () => 40, tab: "Pretty", d: "Just pretty" }, "flowers-1": { n: "Daisies", w: 2, h: 2, lvl: 3, cost: 35, up: 1.05, most: () => 40, tab: "Pretty", d: "Just pretty" }, "flowers-2": { n: "Bluebells", w: 2, h: 2, lvl: 4, cost: 45, up: 1.05, most: () => 40, tab: "Pretty", d: "Just pretty" },
    bush: { n: "Bush", w: 2, h: 2, lvl: 2, cost: 40, up: 1.05, most: () => 40, tab: "Pretty", d: "Always green" }, bloom: { n: "Rose bush", w: 2, h: 2, lvl: 5, cost: 90, up: 1.05, most: () => 40, tab: "Pretty", d: "In full bloom" }, hay: { n: "Hay bale", w: 2, h: 2, lvl: 3, cost: 30, up: 1.05, most: () => 20, tab: "Pretty", d: "Smells of summer" }, rocks: { n: "Stones", w: 2, h: 2, lvl: 1, cost: 20, up: 1.05, most: () => 30, tab: "Pretty", d: "Smooth and grey" }, autumn: { n: "Maple", w: 2, h: 2, lvl: 7, cost: 180, up: 1.1, most: () => 20, tab: "Pretty", d: "Gold all year" },
  };
  /** XP from one level to the next: the first ones go by in minutes. */
  const NEED = l => [0, 60, 180, 400, 760][l] || Math.round(45 * l ** 2.3), usual = i => [Math.round(ITEMS[i].town * 2.1), Math.round(ITEMS[i].town * 2.9)], fair = i => Math.round(ITEMS[i].town * 2.5);
  /** Everything a level opens: [kind, id, name]. */
  const opens = l => [...Object.keys(CROPS).filter(c => CROPS[c].lvl === l).map(c => ["crop", c, ITEMS[c].n]), ...Object.keys(ANIMALS).filter(a => ANIMALS[a].lvl === l).map(a => ["animal", a, ANIMALS[a].n]), ...Object.keys(THINGS).filter(t => THINGS[t].lvl === l && THINGS[t].tab !== "Pretty" && l > 1).map(t => ["thing", t, THINGS[t].n]), ...Object.keys(RECIPES).filter(r => RECIPES[r].lvl === l).map(r => ["recipe", r, ITEMS[r].n])];
  /** One thing to do at a time, shown at the top of the farm. own: having it counts, however it was got. */
  const QUESTS = [{ kind: "harvest", item: "wheat", of: 36, pay: 40 }, { kind: "plant", of: 6, pay: 20 }, { kind: "make", item: "flour", of: 2, pay: 30 }, { kind: "order", of: 1, pay: 40 }, { kind: "level", of: 2, pay: 30 }, { kind: "feed", of: 2, pay: 40 }, { kind: "harvest", item: "corn", of: 12, pay: 50 }, { kind: "goods", item: "egg", of: 2, pay: 50 }, { kind: "list", of: 1, pay: 60 }, { kind: "order", of: 2, pay: 80 }, { kind: "level", of: 3, pay: 60 }, { kind: "build", item: "bed", of: 4, pay: 160 }, { kind: "own", item: "bakery", of: 1, pay: 120 }, { kind: "make", item: "bread", of: 2, pay: 90 }, { kind: "pet", item: "hen", of: 1, pay: 60 }, { kind: "order", of: 3, pay: 150 }, { kind: "level", of: 4, pay: 200 }, { kind: "own", item: "pen", of: 1, pay: 250 }, { kind: "own", item: "cow", of: 1, pay: 100 }, { kind: "goods", item: "milk", of: 1, pay: 80 }, { kind: "visit", of: 1, pay: 100 }, { kind: "help", of: 2, pay: 100 }, { kind: "level", of: 5, pay: 200 }, { kind: "own", item: "dairy", of: 1, pay: 250 }, { kind: "make", item: "butter", of: 1, pay: 120 }];
  const STREAK = [{ coins: 50 }, { wheat: 10 }, { coins: 100 }, { feed: 5 }, { coins: 200 }];
  return { MIN, CELL, PLOT, PLOTS, SIDE, ITEMS, CROPS, RECIPES, ANIMALS, THINGS, NEED, usual, fair, opens, QUESTS, STREAK };
})();
if (typeof module !== "undefined") module.exports = Data;
