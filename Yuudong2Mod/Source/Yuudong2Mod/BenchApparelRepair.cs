using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    [DefOf]
    public static class ApparelRepairDefOf
    {
        public static JobDef Yuudong2_RepairApparel;

        static ApparelRepairDefOf()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(ApparelRepairDefOf));
        }
    }

    [StaticConstructorOnStartup]
    internal static class ApparelRepairTextures
    {
        public static readonly Texture2D Eject = ContentFinder<Texture2D>.Get("UI/Commands/PodEject");
    }

    // 작업대 수선이 다루는 물건 종류. 재봉대는 입은 옷을, 단조대·기계 작업대는 든 무기와 보조 무기를 고친다.
    public enum RepairKind
    {
        Apparel,
        Weapon,
    }

    public static class ApparelRepairUtility
    {
        // 입은 옷·든 무기의 내구도가 이 비율 밑으로 내려가면 수선하러 간다.
        public const float Threshold = 0.8f;
        internal static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.BenchApparelRepair);

        // 옷의 제작 작업량 × 깎인 비율을 틱당 이만큼 줄인다.
        public const float WorkPerTick = 2f;

        // 수선하는 틱마다 얻는 제작 경험치. 바닐라 작업대 제작과 같다.
        public const float CraftingXpPerTick = 0.1f;

        private const float MinApparelRecipeShare = 0.75f;

        private const float MinWeaponRecipeShare = 0.5f;

        private static readonly RepairKind[] Kinds = { RepairKind.Apparel, RepairKind.Weapon };

        public static readonly List<ThingDef> BenchDefs = new List<ThingDef>();

        private static readonly List<Thing> tmpCandidates = new List<Thing>();

        // 재봉대 종류: 만드는 물건이 대부분 옷인 작업대와, 이름에 tailor·sewing이 들어간 작업대(종족 모드의 재봉대).
        // 무기 작업대 종류: 만드는 물건의 절반 이상이 무기인 작업대와, 이름에 smith·machining이 들어간 작업대(단조대, 기계 작업대).
        public static void ApplyDefPatches()
        {
            Dictionary<ThingDef, int> producing = new Dictionary<ThingDef, int>();
            Dictionary<ThingDef, int> apparel = new Dictionary<ThingDef, int>();
            Dictionary<ThingDef, int> weapons = new Dictionary<ThingDef, int>();
            foreach (RecipeDef recipe in DefDatabase<RecipeDef>.AllDefsListForReading)
            {
                if (recipe.recipeUsers == null)
                {
                    continue;
                }
                for (int i = 0; i < recipe.recipeUsers.Count; i++)
                {
                    CountRecipe(recipe.recipeUsers[i], recipe, producing, apparel, weapons);
                }
            }

            BenchDefs.Clear();
            foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
            {
                if (def.thingClass == null || !typeof(Building_WorkTable).IsAssignableFrom(def.thingClass) || !def.hasInteractionCell)
                {
                    continue;
                }
                if (def.recipes != null)
                {
                    for (int i = 0; i < def.recipes.Count; i++)
                    {
                        CountRecipe(def, def.recipes[i], producing, apparel, weapons);
                    }
                }

                producing.TryGetValue(def, out int total);
                apparel.TryGetValue(def, out int clothes);
                weapons.TryGetValue(def, out int arms);
                bool tailoring = (clothes > 0 && clothes >= total * MinApparelRecipeShare) || NameHas(def, "tailor") || NameHas(def, "sewing");
                bool armoury = (arms > 0 && arms >= total * MinWeaponRecipeShare) || NameHas(def, "smith") || NameHas(def, "machining");
                if (!tailoring && !armoury)
                {
                    continue;
                }

                def.comps ??= new List<CompProperties>();
                if (!def.HasComp(typeof(CompApparelRepair)))
                {
                    def.comps.Add(new CompProperties_ApparelRepair { kind = tailoring ? RepairKind.Apparel : RepairKind.Weapon });
                }
                BenchDefs.Add(def);
            }
        }

        private static bool NameHas(ThingDef def, string part)
        {
            return def.defName.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // 무기 수선 대상: 손에 드는 주무기. 모드가 들 수 있게 만든 목재 같은 것은 무기 분류에 없으므로 제외한다.
        public static bool IsRepairableWeapon(ThingDef def)
        {
            return def.equipmentType == EquipmentType.Primary && (def.IsRangedWeapon || def.IsMeleeWeapon) && def.useHitPoints && def.IsWithinCategory(ThingCategoryDefOf.Weapons);
        }

        private static void CountRecipe(ThingDef bench, RecipeDef recipe, Dictionary<ThingDef, int> producing, Dictionary<ThingDef, int> apparel, Dictionary<ThingDef, int> weapons)
        {
            ThingDef product = recipe?.ProducedThingDef;
            if (bench == null || product == null)
            {
                return;
            }
            producing.TryGetValue(bench, out int total);
            producing[bench] = total + 1;
            if (product.IsApparel)
            {
                apparel.TryGetValue(bench, out int clothes);
                apparel[bench] = clothes + 1;
            }
            else if (IsRepairableWeapon(product))
            {
                weapons.TryGetValue(bench, out int arms);
                weapons[bench] = arms + 1;
            }
        }

        // 부품·고급 부품과 AI 인격 코어(인격 무기 제작 재료)는 수선에 쓰지 않는다.
        public static bool IsExcludedMaterial(ThingDef def)
        {
            return def == ThingDefOf.ComponentIndustrial || def == ThingDefOf.ComponentSpacer || def == ThingDefOf.AIPersonaCore;
        }

        public static float HitPointsFraction(Thing thing)
        {
            return thing.MaxHitPoints > 0 ? (float)thing.HitPoints / thing.MaxHitPoints : 1f;
        }

        // 제작 비용(재질 포함)에서 부품·고급 부품을 빼고, 깎인 비율만큼 재료마다 올림. 새 리스트를 돌려준다.
        public static List<ThingDefCountClass> RepairCost(Thing item)
        {
            List<ThingDefCountClass> result = new List<ThingDefCountClass>();
            float missing = 1f - HitPointsFraction(item);
            if (missing <= 0f)
            {
                return result;
            }

            List<ThingDefCountClass> cost = item.def.CostListAdjusted(item.Stuff, errorOnNullStuff: false);
            for (int i = 0; i < cost.Count; i++)
            {
                ThingDefCountClass entry = cost[i];
                if (entry.thingDef == null || entry.count <= 0 || IsExcludedMaterial(entry.thingDef))
                {
                    continue;
                }

                // 부동소수 오차로 2.0000001이 3이 되지 않게 조금 깎고 올린다.
                int count = Mathf.Max(1, Mathf.CeilToInt(entry.count * missing - 0.0001f));
                result.Add(new ThingDefCountClass(entry.thingDef, count));
            }
            return result;
        }

        // 수선 작업량. 제작 작업량이 없는 물건도 최소 시간은 걸리게 한다.
        public static float RepairWork(Thing item)
        {
            float workToMake = item.def.GetStatValueAbstract(StatDefOf.WorkToMake, item.Stuff);
            return Mathf.Max(workToMake, 1000f) * (1f - HitPointsFraction(item));
        }

        // 벗거나 내려놓고 다시 입거나 드는 시간: 착용 시간 능력치(무기는 기본값 1초).
        public static int EquipTicks(Thing item)
        {
            return Mathf.Max(30, Mathf.RoundToInt(item.GetStatValue(StatDefOf.EquipDelay) * GenTicks.TicksPerRealSecond));
        }

        // 그 정착민이 이 종류의 작업대에 맡길 수 있는 물건: 입은 옷, 또는 든 무기와 무기 2개 착용의 보조 무기.
        public static IEnumerable<Thing> Items(Pawn pawn, RepairKind kind)
        {
            if (kind == RepairKind.Apparel)
            {
                if (pawn.apparel != null)
                {
                    foreach (Apparel apparel in pawn.apparel.WornApparel)
                    {
                        yield return apparel;
                    }
                }
                yield break;
            }
            ThingWithComps primary = pawn.equipment?.Primary;
            if (primary != null && IsRepairableWeapon(primary.def))
            {
                yield return primary;
            }
            GameComponent_WeaponPair pair = WeaponPairUtility.Active ? GameComponent_WeaponPair.Instance : null;
            if (pair != null && pawn.inventory != null)
            {
                foreach (Thing thing in pawn.inventory.innerContainer)
                {
                    if (IsRepairableWeapon(thing.def) && pair.IsSidearmOf(pawn, thing))
                    {
                        yield return thing;
                    }
                }
            }
        }

        public static bool NeedsRepair(Pawn pawn, Thing item)
        {
            if (!item.def.useHitPoints || HitPointsFraction(item) >= Threshold)
            {
                return false;
            }
            if (item is Apparel apparel && pawn.apparel.IsLocked(apparel))
            {
                return false;
            }
            // 바닐라가 재질별로 캐시해 둔 목록이라 그대로 읽는다.
            List<ThingDefCountClass> cost = item.def.CostListAdjusted(item.Stuff, errorOnNullStuff: false);
            for (int i = 0; i < cost.Count; i++)
            {
                if (cost[i].thingDef != null && cost[i].count > 0 && !IsExcludedMaterial(cost[i].thingDef))
                {
                    return true;
                }
            }
            return false;
        }

        public static bool AnyNeedsRepair(Pawn pawn, RepairKind kind)
        {
            foreach (Thing item in Items(pawn, kind))
            {
                if (NeedsRepair(pawn, item))
                {
                    return true;
                }
            }
            return false;
        }

        // 정착민마다 생각할 때마다 불리므로 LINQ 없이 돈다.
        public static bool AnyNeedsRepair(Pawn pawn)
        {
            for (int i = 0; i < Kinds.Length; i++)
            {
                if (AnyNeedsRepair(pawn, Kinds[i]))
                {
                    return true;
                }
            }
            return false;
        }

        public static IEnumerable<RepairKind> KindsNeedingRepair(Pawn pawn)
        {
            return Kinds.Where(kind => AnyNeedsRepair(pawn, kind));
        }

        // 가장 많이 상한 것부터, 쓸 수 있는 재료로 감당되는 것만 고른다.
        // available은 재료별로 쓸 수 있는 양, need에는 고른 것들의 재료 합계가 들어간다.
        public static List<Thing> PlanRepair(Pawn pawn, RepairKind kind, Func<ThingDef, int> available, Dictionary<ThingDef, int> need)
        {
            need.Clear();
            List<Thing> result = new List<Thing>();
            tmpCandidates.Clear();
            tmpCandidates.AddRange(Items(pawn, kind).Where(item => NeedsRepair(pawn, item)));
            tmpCandidates.Sort((a, b) =>
            {
                int byHp = HitPointsFraction(a).CompareTo(HitPointsFraction(b));
                return byHp != 0 ? byHp : a.thingIDNumber.CompareTo(b.thingIDNumber);
            });

            Dictionary<ThingDef, int> availableCache = new Dictionary<ThingDef, int>();
            for (int i = 0; i < tmpCandidates.Count; i++)
            {
                Thing item = tmpCandidates[i];
                List<ThingDefCountClass> cost = RepairCost(item);
                if (cost.Count == 0)
                {
                    continue;
                }

                bool affordable = true;
                for (int j = 0; j < cost.Count; j++)
                {
                    ThingDef def = cost[j].thingDef;
                    if (!availableCache.TryGetValue(def, out int have))
                    {
                        have = available(def);
                        availableCache[def] = have;
                    }
                    need.TryGetValue(def, out int already);
                    if (already + cost[j].count > have)
                    {
                        affordable = false;
                        break;
                    }
                }
                if (!affordable)
                {
                    continue;
                }

                result.Add(item);
                for (int j = 0; j < cost.Count; j++)
                {
                    need.TryGetValue(cost[j].thingDef, out int already);
                    need[cost[j].thingDef] = already + cost[j].count;
                }
            }
            tmpCandidates.Clear();
            return result;
        }

        public static bool CanUseMaterial(Pawn pawn, Thing thing)
        {
            return thing.Spawned && !thing.IsForbidden(pawn) && pawn.CanReserve(thing)
                && pawn.CanReach(thing, PathEndMode.ClosestTouch, Danger.Some);
        }

        // 이 정착민의 옷이나 무기를 맡아 둔 작업대.
        public static CompApparelRepair BenchHolding(Pawn pawn)
        {
            Map map = pawn.Map;
            for (int i = 0; i < BenchDefs.Count; i++)
            {
                List<Thing> benches = map.listerThings.ThingsOfDef(BenchDefs[i]);
                for (int j = 0; j < benches.Count; j++)
                {
                    CompApparelRepair comp = benches[j].TryGetComp<CompApparelRepair>();
                    if (comp != null && comp.HasClothesOf(pawn))
                    {
                        return comp;
                    }
                }
            }
            return null;
        }

        // 무기를 작업대에 맡겨 둔 정착민. 그동안 다른 무기를 찾아 들지 않는다.
        public static bool IsRepairingWeapons(Pawn pawn)
        {
            return pawn.Spawned && BenchDefs.Count > 0 && BenchHolding(pawn)?.Kind == RepairKind.Weapon;
        }

        // 그 종류를 고치는, 비어 있고 지금 쓸 수 있는 작업대 중 갈 수 있는 가장 가까운 것.
        public static CompApparelRepair FindFreeBench(Pawn pawn, RepairKind kind)
        {
            Map map = pawn.Map;
            List<CompApparelRepair> candidates = new List<CompApparelRepair>();
            for (int i = 0; i < BenchDefs.Count; i++)
            {
                List<Thing> benches = map.listerThings.ThingsOfDef(BenchDefs[i]);
                for (int j = 0; j < benches.Count; j++)
                {
                    Thing bench = benches[j];
                    CompApparelRepair comp = bench.TryGetComp<CompApparelRepair>();
                    if (comp == null || comp.Kind != kind || bench.Faction != Faction.OfPlayer)
                    {
                        continue;
                    }
                    comp.ReleaseIfAbandoned();
                    if (comp.State == ApparelRepairState.Idle && comp.Usable && !bench.IsForbidden(pawn) && !bench.IsBurning())
                    {
                        candidates.Add(comp);
                    }
                }
            }

            IntVec3 root = pawn.Position;
            candidates.SortBy(c => c.parent.Position.DistanceToSquared(root));
            for (int i = 0; i < candidates.Count; i++)
            {
                if (pawn.CanReserveAndReach(candidates[i].parent, PathEndMode.InteractionCell, Danger.Some))
                {
                    return candidates[i];
                }
            }
            return null;
        }
    }
}
