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

    public class CompProperties_ApparelRepair : CompProperties
    {
        public RepairKind kind = RepairKind.Apparel;

        public CompProperties_ApparelRepair()
        {
            compClass = typeof(CompApparelRepair);
        }
    }

    public enum ApparelRepairState
    {
        Idle,
        Working,
        Done,
    }

    // 작업대가 수선 재료와 맡긴 옷·무기를 들고 있게 한다. 수선은 맡긴 정착민이 작업대 앞에서 일하는 동안 진행된다.
    public class CompApparelRepair : ThingComp, IThingHolder
    {
        private ThingOwner<Thing> innerContainer;

        private ApparelRepairState state = ApparelRepairState.Idle;

        private float workLeft;

        private float workTotal;

        private Pawn user;

        private List<Thing> repairing = new List<Thing>();

        private List<Apparel> forcedApparel = new List<Apparel>();

        // 손에 들고 있던 무기. 다시 손에 쥐어 준다(나머지는 보조 무기로 소지품에 넣는다).
        private List<Thing> wielded = new List<Thing>();

        private static readonly Dictionary<ThingDef, int> tmpNeed = new Dictionary<ThingDef, int>();

        // 옷을 맡겨 둔 동안 바닐라 옷 최적화가 다른 옷을 집어 입지 않게 미루는 여유 시간.
        private const int OptimizeDelayMargin = 2500;

        public CompApparelRepair()
        {
            innerContainer = new ThingOwner<Thing>(this, oneStackOnly: false);
        }

        public ApparelRepairState State => state;

        public Pawn User => user;

        public IReadOnlyList<Thing> Repairing => repairing;

        public RepairKind Kind => ((CompProperties_ApparelRepair)props).kind;

        // 이 작업대가 만드는 물건의 작업 효과와 소리(재봉, 단조, 기계 가공). 작업대 종류마다 한 번만 찾는다.
        private static readonly Dictionary<ThingDef, (EffecterDef effect, SoundDef sound)> workEffects = new Dictionary<ThingDef, (EffecterDef, SoundDef)>();

        public EffecterDef WorkEffect => WorkEffects().effect;

        public SoundDef WorkSound => WorkEffects().sound;

        private (EffecterDef effect, SoundDef sound) WorkEffects()
        {
            if (!workEffects.TryGetValue(parent.def, out (EffecterDef effect, SoundDef sound) found))
            {
                List<RecipeDef> recipes = parent.def.AllRecipes;
                found = (recipes.FirstOrDefault(r => r.effectWorking != null)?.effectWorking, recipes.FirstOrDefault(r => r.soundWorking != null)?.soundWorking);
                workEffects[parent.def] = found;
            }
            return found;
        }

        public float Progress => workTotal > 0f ? Mathf.Clamp01(1f - workLeft / workTotal) : 0f;

        public bool Usable => !(parent is IBillGiver giver) || giver.CurrentlyUsableForBills();

        public bool HasClothesOf(Pawn pawn)
        {
            return user == pawn && state != ApparelRepairState.Idle;
        }

        public ThingOwner GetDirectlyHeldThings()
        {
            return innerContainer;
        }

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
            ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            Scribe_Deep.Look(ref innerContainer, "yuudong2RepairContainer", this);
            Scribe_Values.Look(ref state, "yuudong2RepairState", ApparelRepairState.Idle);
            Scribe_Values.Look(ref workLeft, "yuudong2RepairWorkLeft", 0f);
            Scribe_Values.Look(ref workTotal, "yuudong2RepairWorkTotal", 0f);
            Scribe_References.Look(ref user, "yuudong2RepairUser");
            Scribe_Collections.Look(ref repairing, "yuudong2Repairing", LookMode.Reference);
            Scribe_Collections.Look(ref forcedApparel, "yuudong2RepairForced", LookMode.Reference);
            Scribe_Collections.Look(ref wielded, "yuudong2RepairWielded", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                innerContainer ??= new ThingOwner<Thing>(this, oneStackOnly: false);
                repairing ??= new List<Thing>();
                forcedApparel ??= new List<Apparel>();
                wielded ??= new List<Thing>();
                repairing.RemoveAll(x => x == null);
                forcedApparel.RemoveAll(x => x == null);
                wielded.RemoveAll(x => x == null);
                if (state != ApparelRepairState.Idle && (user == null || repairing.Count == 0))
                {
                    ResetToIdle();
                }
            }
        }

        public override void PostDeSpawn(Map map, DestroyMode mode = DestroyMode.Vanish)
        {
            base.PostDeSpawn(map, mode);
            if (mode != DestroyMode.WillReplace)
            {
                EjectContents(map);
            }
        }

        public int CountContained(ThingDef def)
        {
            int count = 0;
            for (int i = 0; i < innerContainer.Count; i++)
            {
                Thing thing = innerContainer[i];
                if (thing.def == def && !repairing.Contains(thing))
                {
                    count += thing.stackCount;
                }
            }
            return count;
        }

        // 들어 있는 재료로 감당되는 옷을 벗겨 넣거나 무기를 내려놓고 수선을 시작한다. 시작했으면 true.
        public bool TryStartRepair(Pawn pawn)
        {
            if (state != ApparelRepairState.Idle)
            {
                return false;
            }
            List<Thing> plan = ApparelRepairUtility.PlanRepair(pawn, Kind, CountContained, tmpNeed);
            if (plan.Count == 0)
            {
                return false;
            }

            foreach (KeyValuePair<ThingDef, int> entry in tmpNeed)
            {
                ConsumeMaterial(entry.Key, entry.Value);
            }
            tmpNeed.Clear();

            // 남은 재료는 꺼내 두고, 고칠 것만 넣는다.
            EjectContents(parent.MapHeld);

            repairing.Clear();
            forcedApparel.Clear();
            wielded.Clear();
            workTotal = 0f;
            for (int i = 0; i < plan.Count; i++)
            {
                Thing item = plan[i];
                float work = ApparelRepairUtility.RepairWork(item);
                if (TakeFrom(pawn, item))
                {
                    repairing.Add(item);
                    workTotal += work;
                }
            }
            if (repairing.Count == 0)
            {
                ResetToIdle();
                return false;
            }

            workLeft = workTotal;
            user = pawn;
            state = ApparelRepairState.Working;
            DelayApparelOptimize();
            return true;
        }

        // 옷은 벗기고, 든 무기는 손에서, 보조 무기는 소지품에서 꺼내 작업대에 넣는다. 넣지 못하면 작업대 앞에 내려놓는다.
        private bool TakeFrom(Pawn pawn, Thing item)
        {
            bool taken;
            if (item is Apparel apparel)
            {
                if (pawn.outfits?.forcedHandler != null && pawn.outfits.forcedHandler.IsForced(apparel))
                {
                    forcedApparel.Add(apparel);
                }
                pawn.apparel.Remove(apparel);
                taken = innerContainer.TryAdd(apparel, canMergeWithExistingStacks: false);
            }
            else if (item == pawn.equipment?.Primary)
            {
                taken = pawn.equipment.TryTransferEquipmentToContainer((ThingWithComps)item, innerContainer);
                if (taken)
                {
                    wielded.Add(item);
                }
            }
            else
            {
                taken = pawn.inventory.innerContainer.TryTransferToContainer(item, innerContainer, canMergeWithExistingStacks: false);
            }
            if (!taken && !item.Spawned && item.ParentHolder == null)
            {
                GenPlace.TryPlaceThing(item, DropCell, parent.Map, ThingPlaceMode.Near);
            }
            return taken;
        }

        // 정착민이 작업대 앞에서 일한 만큼 진행하고 제작 경험치를 준다. 전력이 끊긴 전기 작업대는 멈춘다.
        public void DoWork(int ticks, Pawn worker = null)
        {
            if (state != ApparelRepairState.Working || !Usable)
            {
                return;
            }
            worker?.skills?.Learn(SkillDefOf.Crafting, ApparelRepairUtility.CraftingXpPerTick * ticks);
            DelayApparelOptimize();
            workLeft -= ticks * ApparelRepairUtility.WorkPerTick;
            if (workLeft <= 0f)
            {
                FinishRepair();
            }
        }

        private void DelayApparelOptimize()
        {
            if (Kind != RepairKind.Apparel || user?.mindState == null)
            {
                return;
            }
            int until = Find.TickManager.TicksGame + Mathf.CeilToInt(workLeft / ApparelRepairUtility.WorkPerTick) + OptimizeDelayMargin;
            user.mindState.nextApparelOptimizeTick = Mathf.Max(user.mindState.nextApparelOptimizeTick, until);
        }

        private void ConsumeMaterial(ThingDef def, int count)
        {
            for (int i = innerContainer.Count - 1; i >= 0 && count > 0; i--)
            {
                Thing thing = innerContainer[i];
                if (thing.def != def)
                {
                    continue;
                }
                int take = Mathf.Min(count, thing.stackCount);
                Thing taken = innerContainer.Take(thing, take);
                taken.Destroy();
                count -= take;
            }
        }

        public void FinishRepair()
        {
            if (state != ApparelRepairState.Working)
            {
                return;
            }
            for (int i = 0; i < repairing.Count; i++)
            {
                repairing[i].HitPoints = repairing[i].MaxHitPoints;
            }
            workLeft = 0f;
            state = ApparelRepairState.Done;
        }

        // 다 고친 것을 돌려준다. 옷은 입히고, 손에 들던 무기는 다시 쥐어 주고, 나머지 무기는 보조 무기로 소지품에 넣는다.
        // 입거나 들 수 없으면 앞에 내려놓는다.
        public void RetrieveFor(Pawn pawn)
        {
            if (state != ApparelRepairState.Done || pawn != user)
            {
                return;
            }
            for (int i = 0; i < repairing.Count; i++)
            {
                Thing item = repairing[i];
                if (!innerContainer.Contains(item))
                {
                    continue;
                }
                innerContainer.Remove(item);
                if (!GiveBack(pawn, item))
                {
                    GenPlace.TryPlaceThing(item, pawn.Position, pawn.Map, ThingPlaceMode.Near);
                }
            }
            ResetToIdle();
        }

        private bool GiveBack(Pawn pawn, Thing item)
        {
            if (item is Apparel apparel)
            {
                if (!ApparelUtility.HasPartsToWear(pawn, apparel.def) || !apparel.PawnCanWear(pawn, ignoreGender: true))
                {
                    return false;
                }
                pawn.apparel.Wear(apparel, dropReplacedApparel: true);
                if (forcedApparel.Contains(apparel) && pawn.outfits?.forcedHandler != null)
                {
                    pawn.outfits.forcedHandler.SetForced(apparel, forced: true);
                }
                return true;
            }
            if (!(item is ThingWithComps weapon) || pawn.equipment == null || !EquipmentUtility.CanEquip(weapon, pawn))
            {
                return false;
            }
            ThingWithComps primary = pawn.equipment.Primary;
            if (wielded.Contains(item) && primary == null)
            {
                pawn.equipment.AddEquipment(weapon);
                return true;
            }
            // 그동안 같은 종류의 무기를 들었으면 보조 무기가 될 수 없으니 작업대 앞에 내려놓는다.
            if (primary != null && primary.def.IsRangedWeapon == weapon.def.IsRangedWeapon)
            {
                return false;
            }
            if (pawn.inventory == null || !pawn.inventory.innerContainer.TryAdd(weapon))
            {
                return false;
            }
            if (WeaponPairUtility.Active)
            {
                GameComponent_WeaponPair.Instance?.MarkSidearm(pawn, weapon, resumeAuto: false);
            }
            return true;
        }

        // 맡긴 정착민이 죽었거나 이 맵에 없으면 맡긴 것을 꺼내 작업대를 비운다.
        public void ReleaseIfAbandoned()
        {
            if (state != ApparelRepairState.Idle && (user == null || user.Dead || user.Destroyed || user.MapHeld != parent.MapHeld))
            {
                EjectContents(parent.MapHeld);
            }
        }

        private IntVec3 DropCell => parent.Spawned && parent.def.hasInteractionCell ? parent.InteractionCell : parent.PositionHeld;

        // 내용물을 모두 앞에 꺼낸다. 수선 중이던 것은 진행한 만큼만 고쳐진다.
        public void EjectContents(Map map)
        {
            if (state == ApparelRepairState.Working)
            {
                float progress = Progress;
                for (int i = 0; i < repairing.Count; i++)
                {
                    Thing item = repairing[i];
                    item.HitPoints = Mathf.Min(item.MaxHitPoints, item.HitPoints + Mathf.FloorToInt((item.MaxHitPoints - item.HitPoints) * progress));
                }
            }
            if (innerContainer.Count > 0 && map != null)
            {
                innerContainer.TryDropAll(DropCell, map, ThingPlaceMode.Near);
            }
            if (state != ApparelRepairState.Idle)
            {
                ResetToIdle();
            }
        }

        private void ResetToIdle()
        {
            state = ApparelRepairState.Idle;
            user = null;
            repairing.Clear();
            forcedApparel.Clear();
            wielded.Clear();
            workLeft = 0f;
            workTotal = 0f;
        }

        public override IEnumerable<Gizmo> CompGetGizmosExtra()
        {
            foreach (Gizmo gizmo in base.CompGetGizmosExtra())
            {
                yield return gizmo;
            }
            if (parent.Faction != Faction.OfPlayer || innerContainer.Count == 0)
            {
                yield break;
            }

            yield return new Command_Action
            {
                defaultLabel = "Yuudong2.ApparelRepair.Eject".Translate(),
                defaultDesc = "Yuudong2.ApparelRepair.EjectDesc".Translate(),
                icon = ApparelRepairTextures.Eject,
                action = () => EjectContents(parent.MapHeld),
            };

            if (DebugSettings.ShowDevGizmos && state == ApparelRepairState.Working)
            {
                yield return new Command_Action
                {
                    defaultLabel = "DEV: Finish repair",
                    action = FinishRepair,
                };
            }
        }

        public override string CompInspectStringExtra()
        {
            switch (state)
            {
                case ApparelRepairState.Working:
                    return RepairText.Key(Kind, "Working").Translate(user.LabelShort, repairing.Count, Progress.ToStringPercent());
                case ApparelRepairState.Done:
                    return RepairText.Key(Kind, "Done").Translate(user.LabelShort);
                default:
                    return innerContainer.Count > 0 ? (string)"Yuudong2.ApparelRepair.Contents".Translate(innerContainer.ContentsString) : null;
            }
        }
    }

    public static class RepairText
    {
        // 종류마다 다른 문구: Yuudong2.ApparelRepair.* / Yuudong2.WeaponRepair.*
        public static string Key(RepairKind kind, string name)
        {
            return (kind == RepairKind.Weapon ? "Yuudong2.WeaponRepair." : "Yuudong2.ApparelRepair.") + name;
        }
    }

    // MainColonistBehaviorCore의 우선순위 정렬 노드에 들어간다 (Patches/BenchApparelRepair.xml).
    // 음식(9.5)보다 낮고 작업(최대 9)·수면(8)보다 높다. 아주 피곤하면 수면에 양보한다.
    public class JobGiver_RepairApparel : ThinkNode_JobGiver
    {
        public const float Priority = 9.2f;

        public const float TiredPriority = 7.5f;

        // 수선하는 중에 이보다 높은 우선순위(배고픔 9.5)만 끼어든다.
        public const float InterruptPriority = 9.4f;

        // 작업대나 재료가 없어 못 간 정착민은 이만큼 지난 뒤에 다시 알아본다.
        private const int RetryInterval = GenDate.TicksPerHour;

        private static readonly Dictionary<int, int> nextTryTick = new Dictionary<int, int>();

        private static readonly Dictionary<ThingDef, int> tmpNeed = new Dictionary<ThingDef, int>();

        private static readonly List<Thing> tmpCandidates = new List<Thing>();

        public override float GetPriority(Pawn pawn)
        {
            if (!pawn.Spawned || ApparelRepairUtility.BenchDefs.Count == 0)
            {
                return 0f;
            }
            CompApparelRepair holding = ApparelRepairUtility.BenchHolding(pawn);
            if (holding != null ? Stalled(holding) : Waiting(pawn) || !ApparelRepairUtility.AnyNeedsRepair(pawn))
            {
                return 0f;
            }
            if (pawn.needs?.rest != null && pawn.needs.rest.CurCategory >= RestCategory.VeryTired)
            {
                return TiredPriority;
            }
            return Priority;
        }

        // 맡겨 둔 작업대가 전력·연료가 없거나 고장 나 수선을 이어 갈 수 없다. 다 고친 것은 전력 없이도 찾아간다.
        private static bool Stalled(CompApparelRepair holding)
        {
            return holding.State == ApparelRepairState.Working && !holding.Usable;
        }

        // 다른 세이브에서 남은 값은 간격보다 멀리 있으므로 무시한다.
        private static bool Waiting(Pawn pawn)
        {
            if (!nextTryTick.TryGetValue(pawn.thingIDNumber, out int next))
            {
                return false;
            }
            int left = next - Find.TickManager.TicksGame;
            return left > 0 && left <= RetryInterval;
        }

        public static void Postpone(Pawn pawn)
        {
            nextTryTick[pawn.thingIDNumber] = Find.TickManager.TicksGame + RetryInterval;
        }

        private static Job GiveUp(Pawn pawn)
        {
            Postpone(pawn);
            tmpNeed.Clear();
            return null;
        }

        protected override Job TryGiveJob(Pawn pawn)
        {
            CompApparelRepair holding = ApparelRepairUtility.BenchHolding(pawn);
            if (holding != null)
            {
                Thing held = holding.parent;
                if (Stalled(holding) || held.IsForbidden(pawn) || held.IsBurning() || !pawn.CanReserveAndReach(held, PathEndMode.InteractionCell, Danger.Some))
                {
                    return null;
                }
                return JobMaker.MakeJob(ApparelRepairDefOf.Yuudong2_RepairApparel, held);
            }

            if (Waiting(pawn))
            {
                return null;
            }
            // 옷과 무기 중 고칠 것이 있고, 그 종류를 고치는 빈 작업대가 있고, 맵의 재료로 감당되는 첫 종류를 고친다.
            Map map = pawn.Map;
            foreach (RepairKind kind in ApparelRepairUtility.KindsNeedingRepair(pawn).ToList())
            {
                CompApparelRepair comp = ApparelRepairUtility.FindFreeBench(pawn, kind);
                if (comp == null)
                {
                    continue;
                }
                List<Thing> plan = ApparelRepairUtility.PlanRepair(pawn, kind, def => comp.CountContained(def) + CountAvailable(pawn, map, def), tmpNeed);
                if (plan.Count == 0)
                {
                    continue;
                }
                Job job = MakeJob(pawn, map, comp);
                if (job != null)
                {
                    return job;
                }
            }
            return GiveUp(pawn);
        }

        // tmpNeed의 재료 중 작업대에 없는 만큼을 가까운 더미부터 잡에 넣는다. 다 모을 수 없으면 null.
        private static Job MakeJob(Pawn pawn, Map map, CompApparelRepair comp)
        {
            Job job = JobMaker.MakeJob(ApparelRepairDefOf.Yuudong2_RepairApparel, comp.parent);
            foreach (KeyValuePair<ThingDef, int> entry in tmpNeed)
            {
                int remaining = entry.Value - comp.CountContained(entry.Key);
                if (remaining <= 0)
                {
                    continue;
                }
                tmpCandidates.Clear();
                List<Thing> things = map.listerThings.ThingsOfDef(entry.Key);
                for (int i = 0; i < things.Count; i++)
                {
                    if (ApparelRepairUtility.CanUseMaterial(pawn, things[i]))
                    {
                        tmpCandidates.Add(things[i]);
                    }
                }
                IntVec3 root = pawn.Position;
                tmpCandidates.SortBy(t => t.Position.DistanceToSquared(root));
                for (int i = 0; i < tmpCandidates.Count && remaining > 0; i++)
                {
                    int take = Math.Min(remaining, tmpCandidates[i].stackCount);
                    job.AddQueuedTarget(TargetIndex.B, tmpCandidates[i]);
                    job.countQueue ??= new List<int>();
                    job.countQueue.Add(take);
                    remaining -= take;
                }
                tmpCandidates.Clear();
                if (remaining > 0)
                {
                    return null;
                }
            }
            tmpNeed.Clear();
            return job;
        }

        private static int CountAvailable(Pawn pawn, Map map, ThingDef def)
        {
            int count = 0;
            List<Thing> things = map.listerThings.ThingsOfDef(def);
            for (int i = 0; i < things.Count; i++)
            {
                if (ApparelRepairUtility.CanUseMaterial(pawn, things[i]))
                {
                    count += things[i].stackCount;
                }
            }
            return count;
        }
    }

    // 한 잡으로 단계를 이어 간다: 재료 넣기 → 옷 벗어(무기 내려놓아) 맡기기 → 작업대에서 수선하기 → 다시 입기(들기).
    // 도중에 끊기면 (밥 먹으러 가는 등) JobGiver가 같은 잡을 다시 주고, 작업대 상태에 따라 지난 단계는 건너뛴다.
    public class JobDriver_RepairApparel : JobDriver
    {
        private const TargetIndex BenchInd = TargetIndex.A;

        private const TargetIndex MaterialInd = TargetIndex.B;

        private const int OverrideCheckInterval = 250;

        private int phaseTicksLeft;

        private int phaseTicksTotal;

        private CompApparelRepair Comp => job.GetTarget(BenchInd).Thing?.TryGetComp<CompApparelRepair>();

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref phaseTicksLeft, "phaseTicksLeft", 0);
            Scribe_Values.Look(ref phaseTicksTotal, "phaseTicksTotal", 0);
        }

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            if (!pawn.Reserve(job.GetTarget(BenchInd), job, 1, -1, null, errorOnFailed))
            {
                return false;
            }
            pawn.ReserveAsManyAsPossible(job.GetTargetQueue(MaterialInd), job);
            return true;
        }

        public override string GetReport()
        {
            CompApparelRepair comp = Comp;
            RepairKind kind = comp?.Kind ?? RepairKind.Apparel;
            if (comp != null && comp.HasClothesOf(pawn))
            {
                return RepairText.Key(kind, comp.State == ApparelRepairState.Done ? "ReportDressing" : "ReportRepairing").Translate();
            }
            if (pawn.carryTracker?.CarriedThing != null || !job.GetTargetQueue(MaterialInd).NullOrEmpty())
            {
                return RepairText.Key(kind, "ReportLoading").Translate();
            }
            return RepairText.Key(kind, "ReportUndressing").Translate();
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(BenchInd);
            this.FailOnBurningImmobile(BenchInd);
            this.FailOn(() => Comp == null || (Comp.State != ApparelRepairState.Idle && !Comp.HasClothesOf(pawn)));

            // 맡기기 전에 끊기면 넣어 둔 재료를 작업대 앞에 꺼내 둔다.
            AddFinishAction(_ =>
            {
                CompApparelRepair comp = Comp;
                if (comp != null && comp.State == ApparelRepairState.Idle && comp.parent.Spawned)
                {
                    comp.EjectContents(comp.parent.Map);
                }
            });

            Toil gotoBench = Toils_Goto.GotoThing(BenchInd, PathEndMode.InteractionCell);

            // 1. 재료를 한 더미씩 가져와 넣는다. 한 번에 다 못 드는 더미는 남은 만큼 다시 가지러 간다.
            yield return Toils_Jump.JumpIf(gotoBench, () => job.GetTargetQueue(MaterialInd).NullOrEmpty());
            Toil extract = Toils_JobTransforms.ExtractNextTargetFromQueue(MaterialInd, failIfCountFromQueueTooBig: false);
            yield return extract;
            yield return Toils_Goto.GotoThing(MaterialInd, PathEndMode.ClosestTouch)
                .FailOnDespawnedNullOrForbidden(MaterialInd)
                .FailOnSomeonePhysicallyInteracting(MaterialInd);
            yield return Toils_Haul.StartCarryThing(MaterialInd, putRemainderInQueue: true, subtractNumTakenFromJobCount: false, failIfStackCountLessThanJobCount: false, reserve: false);
            yield return Toils_Goto.GotoThing(BenchInd, PathEndMode.InteractionCell);
            Toil deposit = ToilMaker.MakeToil("Yuudong2_DepositRepairMaterial");
            deposit.initAction = () =>
            {
                Thing carried = pawn.carryTracker.CarriedThing;
                if (carried != null)
                {
                    pawn.carryTracker.innerContainer.TryTransferToContainer(carried, Comp.GetDirectlyHeldThings(), carried.stackCount);
                }
            };
            yield return deposit;
            yield return Toils_Jump.JumpIf(extract, () => !job.GetTargetQueue(MaterialInd).NullOrEmpty());

            yield return gotoBench;

            // 2. 상한 옷을 벗어(무기를 내려놓아) 넣는다. 하나마다 착용 시간만큼 걸린다.
            Toil undress = ToilMaker.MakeToil("Yuudong2_RepairUndress");
            undress.initAction = () =>
            {
                if (Comp.State != ApparelRepairState.Idle)
                {
                    ReadyForNextToil();
                    return;
                }
                List<Thing> plan = ApparelRepairUtility.PlanRepair(pawn, Comp.Kind, Comp.CountContained, new Dictionary<ThingDef, int>());
                if (plan.Count == 0)
                {
                    JobGiver_RepairApparel.Postpone(pawn);
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }
                phaseTicksTotal = 0;
                for (int i = 0; i < plan.Count; i++)
                {
                    phaseTicksTotal += ApparelRepairUtility.EquipTicks(plan[i]);
                }
                phaseTicksLeft = phaseTicksTotal;
                pawn.pather.StopDead();
            };
            undress.tickIntervalAction = delta =>
            {
                pawn.rotationTracker.FaceTarget(job.GetTarget(BenchInd));
                phaseTicksLeft -= delta;
                if (phaseTicksLeft <= 0)
                {
                    if (!Comp.TryStartRepair(pawn))
                    {
                        JobGiver_RepairApparel.Postpone(pawn);
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }
                    ReadyForNextToil();
                }
            };
            undress.handlingFacing = true;
            undress.defaultCompleteMode = ToilCompleteMode.Never;
            undress.WithProgressBar(BenchInd, () => phaseTicksTotal > 0 ? 1f - (float)phaseTicksLeft / phaseTicksTotal : 0f);
            yield return undress;

            // 3. 작업대에서 수선한다. 의자가 있으면 앉아서 편안함을 얻는다. 배고프면 밥을 먹으러 간다.
            Toil repair = ToilMaker.MakeToil("Yuudong2_RepairWork");
            int sinceOverrideCheck = 0;
            repair.initAction = () =>
            {
                pawn.pather.StopDead();
                sinceOverrideCheck = 0;
                if (Comp == null || Comp.State == ApparelRepairState.Idle)
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }
                if (Comp.State == ApparelRepairState.Done)
                {
                    ReadyForNextToil();
                }
            };
            // 바닐라 작업대 일처럼 매 틱 작업대에 알려 연료를 쓰게 한다.
            repair.tickAction = () =>
            {
                if (Comp?.State == ApparelRepairState.Working && Comp.Usable)
                {
                    (job.GetTarget(BenchInd).Thing as IBillGiverWithTickAction)?.UsedThisTick();
                }
            };
            repair.tickIntervalAction = delta =>
            {
                CompApparelRepair comp = Comp;
                if (comp == null || comp.State == ApparelRepairState.Idle)
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }
                // 전력·연료가 끊기거나 고장 나면 기다리지 않고 그만둔다. 고쳐지면 다시 와서 이어 한다.
                if (comp.State == ApparelRepairState.Working && !comp.Usable)
                {
                    JobGiver_RepairApparel.Postpone(pawn);
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }
                pawn.rotationTracker.FaceTarget(job.GetTarget(BenchInd));
                pawn.GainComfortFromCellIfPossible(delta, chairsOnly: true);
                comp.DoWork(delta, pawn);
                if (comp.State == ApparelRepairState.Done)
                {
                    ReadyForNextToil();
                    return;
                }
                sinceOverrideCheck += delta;
                if (sinceOverrideCheck >= OverrideCheckInterval)
                {
                    sinceOverrideCheck = 0;
                    pawn.jobs.CheckForJobOverride(JobGiver_RepairApparel.InterruptPriority);
                }
            };
            repair.handlingFacing = true;
            repair.defaultCompleteMode = ToilCompleteMode.Never;
            repair.WithProgressBar(BenchInd, () => Comp.Progress);
            repair.WithEffect(() => Comp?.WorkEffect, BenchInd);
            repair.PlaySustainerOrSound(() => Comp?.WorkSound);
            yield return repair;

            // 4. 다 고친 것을 꺼내 입는다(든다).
            Toil dress = ToilMaker.MakeToil("Yuudong2_RepairDress");
            dress.initAction = () =>
            {
                if (Comp.State != ApparelRepairState.Done)
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }
                phaseTicksTotal = Comp.Repairing.Sum(ApparelRepairUtility.EquipTicks);
                phaseTicksLeft = Mathf.Max(1, phaseTicksTotal);
                pawn.pather.StopDead();
            };
            dress.tickIntervalAction = delta =>
            {
                if (Comp == null || Comp.State != ApparelRepairState.Done)
                {
                    EndJobWith(JobCondition.Incompletable);
                    return;
                }
                pawn.rotationTracker.FaceTarget(job.GetTarget(BenchInd));
                phaseTicksLeft -= delta;
                if (phaseTicksLeft <= 0)
                {
                    Comp.RetrieveFor(pawn);
                    ReadyForNextToil();
                }
            };
            dress.handlingFacing = true;
            dress.defaultCompleteMode = ToilCompleteMode.Never;
            dress.WithProgressBar(BenchInd, () => phaseTicksTotal > 0 ? 1f - (float)phaseTicksLeft / phaseTicksTotal : 1f);
            yield return dress;
        }
    }

    // 수선을 맡긴 옷·무기는 작업대 안에 들어가 있어서, "착용 중인 것도 세기"로 개수를 맞추는 작업이 그것을 없는 것으로 보고 더 만든다.
    // 수선 중인 것도 주인이 지니고 있는 것으로 센다.
    [HarmonyPatchCategory(Features.BenchApparelRepair)]
    [HarmonyPatch(typeof(RecipeWorkerCounter), nameof(RecipeWorkerCounter.CountProducts))]
    internal static class RecipeWorkerCounter_CountProducts_ApparelRepair_Patch
    {
        private static void Postfix(RecipeWorkerCounter __instance, Bill_Production bill, ref int __result)
        {
            Map map = bill.Map;
            if (!bill.includeEquipped || map == null || !__instance.CanCountProducts(bill))
            {
                return;
            }

            ThingDef def = __instance.recipe.products[0].thingDef;
            if (!def.IsApparel && !ApparelRepairUtility.IsRepairableWeapon(def))
            {
                return;
            }

            List<ThingDef> benchDefs = ApparelRepairUtility.BenchDefs;
            for (int i = 0; i < benchDefs.Count; i++)
            {
                List<Thing> benches = map.listerThings.ThingsOfDef(benchDefs[i]);
                for (int j = 0; j < benches.Count; j++)
                {
                    CompApparelRepair comp = benches[j].TryGetComp<CompApparelRepair>();
                    if (comp == null || comp.State == ApparelRepairState.Idle)
                    {
                        continue;
                    }

                    IReadOnlyList<Thing> repairing = comp.Repairing;
                    for (int k = 0; k < repairing.Count; k++)
                    {
                        if (__instance.CountValidThing(repairing[k], bill, def))
                        {
                            __result++;
                        }
                    }
                }
            }
        }
    }
}
