using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace Yuudong2Mod.SurgeryManager
{
    // 재료 칸을 누르면 부족한 부품을 작업대에서 만들게 한다.
    // 누를 때마다 새 지시서를 만들면 작업대가 지저분해지므로, 그 물건을 만드는 지시서가 이미 맵에 있으면 그것을 고쳐 쓴다.
    // 새로 만들 때는 "목표 개수까지" 지시서 하나를 만든다. 개수가 차면 멈추고, 계획이 늘어 다시 누르면 목표만 올린다.
    public static class SurgeryCrafting
    {
        public enum Outcome
        {
            Created,
            Raised,
            Resumed,
            AlreadyEnough,
            NoRecipe,
            NoBench,
        }

        public struct Result
        {
            public Outcome outcome;
            public Bill_Production bill;
            public Building bench;
        }

        private static ILookup<ThingDef, RecipeDef> recipesByProduct;

        public static IEnumerable<RecipeDef> RecipesMaking(ThingDef item)
        {
            // 연구 진행 여부와 작업대는 게임마다 바뀌므로 레시피 정의만 색인한다.
            recipesByProduct ??= DefDatabase<RecipeDef>.AllDefsListForReading
                .Where(r => !r.IsSurgery && r.products != null)
                .SelectMany(r => r.products, (r, p) => (recipe: r, product: p.thingDef))
                .ToLookup(pair => pair.product, pair => pair.recipe);
            return recipesByProduct[item];
        }

        private static IEnumerable<Building> Benches(Map map)
        {
            return map.listerBuildings.allBuildingsColonist.Where(b => b.Spawned && b is IBillGiver giver && giver.BillStack != null);
        }

        // 그 물건을 만드는 지시서. 맵의 작업대 어디든 이미 있으면 그것을 쓴다.
        public static Bill_Production ExistingBill(Map map, ThingDef item, out Building bench)
        {
            foreach (Building b in Benches(map))
            {
                foreach (Bill bill in ((IBillGiver)b).BillStack.Bills)
                {
                    if (bill is Bill_Production production && !production.deleted && production.recipe.products != null && production.recipe.products.Any(p => p.thingDef == item))
                    {
                        bench = b;
                        return production;
                    }
                }
            }
            bench = null;
            return null;
        }

        // 한 번에 여러 개를 만드는 레시피도 있어, 모자란 개수를 채우는 제작 횟수로 바꾼다.
        private static int CraftsFor(RecipeDef recipe, ThingDef item, int missing)
        {
            int perCraft = recipe.products.FirstOrDefault(p => p.thingDef == item)?.count ?? 1;
            return missing <= 0 ? 0 : (missing + perCraft - 1) / System.Math.Max(1, perCraft);
        }

        // 강화 부품처럼 다른 부품을 재료로 쓰는 부품(고급 생체공학 척추 ← 생체공학 척추 등)이 모자란 개수만큼 만들려면 드는 재료 부품과 개수.
        // 부품끼리만 본다(플라스틸·부품 같은 일반 재료는 넣지 않는다).
        public static List<KeyValuePair<ThingDef, int>> PartIngredients(ThingDef item, int missing)
        {
            List<KeyValuePair<ThingDef, int>> parts = new List<KeyValuePair<ThingDef, int>>();
            if (missing <= 0) return parts;
            var recipes = RecipesMaking(item);
            RecipeDef recipe = recipes.FirstOrDefault(r => r.AvailableNow) ?? recipes.FirstOrDefault();
            if (recipe?.ingredients == null)
            {
                return parts;
            }

            int crafts = CraftsFor(recipe, item, missing);
            foreach (IngredientCount ingredient in recipe.ingredients)
            {
                if (!ingredient.IsFixedIngredient)
                {
                    continue;
                }
                ThingDef part = ingredient.FixedIngredient;
                if (part == null || part == item || !IsPart(part) || !RecipesMaking(part).Any())
                {
                    continue;
                }
                parts.Add(new KeyValuePair<ThingDef, int>(part, crafts * System.Math.Max(1, (int)System.Math.Ceiling(ingredient.GetBaseCount()))));
            }
            return parts;
        }

        private static bool IsPart(ThingDef def)
        {
            return def.isTechHediff || def.IsWithinCategory(ThingCategoryDefOf.BodyParts);
        }

        // 계획에 필요한 부품 개수에, 모자란 강화 부품을 만드는 데 드는 재료 부품까지 더한다. 강화가 여러 단계면 세 단계까지 따라간다.
        public static Dictionary<ThingDef, int> WithPartIngredients(Map map, Dictionary<ThingDef, int> planned)
        {
            Dictionary<ThingDef, int> total = new Dictionary<ThingDef, int>(planned);
            for (int pass = 0; pass < 3; pass++)
            {
                Dictionary<ThingDef, int> next = new Dictionary<ThingDef, int>(planned);
                foreach (KeyValuePair<ThingDef, int> kv in total)
                {
                    foreach (KeyValuePair<ThingDef, int> part in PartIngredients(kv.Key, kv.Value - SurgeryPlanner.CountOnMap(map, kv.Key)))
                    {
                        next[part.Key] = (next.TryGetValue(part.Key, out int n) ? n : 0) + part.Value;
                    }
                }
                bool same = next.Count == total.Count && next.All(kv => total.TryGetValue(kv.Key, out int t) && t == kv.Value);
                total = next;
                if (same)
                {
                    break;
                }
            }
            return total;
        }

        public static Result Order(Map map, ThingDef item, int target)
        {
            Bill_Production existing = ExistingBill(map, item, out Building existingBench);
            if (existing != null)
            {
                bool resumed = existing.suspended || existing.paused;
                existing.suspended = false;
                existing.paused = false;
                bool raised = false;
                if (existing.repeatMode == BillRepeatModeDefOf.TargetCount)
                {
                    // 사용자의 ‘장착 중인 것 포함’ 등 집계 옵션은 유지하고 실제 부족분만 보정한다.
                    int missing = System.Math.Max(0, target - SurgeryPlanner.CountOnMap(map, item));
                    int counted = existing.recipe.WorkerCounter.CountProducts(existing);
                    int required = System.Math.Max(target, counted + missing);
                    if (existing.targetCount < required)
                    {
                        existing.targetCount = required;
                        raised = true;
                    }
                }
                else if (existing.repeatMode == BillRepeatModeDefOf.RepeatCount)
                {
                    int crafts = CraftsFor(existing.recipe, item, target - SurgeryPlanner.CountOnMap(map, item));
                    if (existing.repeatCount < crafts)
                    {
                        existing.repeatCount = crafts;
                        raised = true;
                    }
                }
                Outcome outcome = raised ? Outcome.Raised : resumed ? Outcome.Resumed : Outcome.AlreadyEnough;
                return new Result { outcome = outcome, bill = existing, bench = existingBench };
            }

            List<RecipeDef> recipes = RecipesMaking(item).Where(r => r.AvailableNow).ToList();
            if (recipes.Count == 0)
            {
                return new Result { outcome = Outcome.NoRecipe };
            }

            // 그 레시피를 쓰는 작업대 중 지시서가 적은 곳.
            Building bench = null;
            RecipeDef recipe = null;
            foreach (Building b in Benches(map).Where(b => ((IBillGiver)b).BillStack.Count < BillStack.MaxCount)
                .OrderBy(b => ((IBillGiver)b).BillStack.Count))
            {
                recipe = recipes.FirstOrDefault(r => b.def.AllRecipes.Contains(r) && r.AvailableOnNow(b));
                if (recipe != null)
                {
                    bench = b;
                    break;
                }
            }
            if (bench == null)
            {
                return new Result { outcome = Outcome.NoBench };
            }

            Bill_Production created = (Bill_Production)recipe.MakeNewBill();
            if (recipe.WorkerCounter.CanCountProducts(created))
            {
                created.repeatMode = BillRepeatModeDefOf.TargetCount;
                created.targetCount = target;
            }
            else
            {
                created.repeatMode = BillRepeatModeDefOf.RepeatCount;
                created.repeatCount = System.Math.Max(1, CraftsFor(recipe, item, target - SurgeryPlanner.CountOnMap(map, item)));
            }
            ((IBillGiver)bench).BillStack.AddBill(created);
            return new Result { outcome = Outcome.Created, bill = created, bench = bench };
        }
    }
}
