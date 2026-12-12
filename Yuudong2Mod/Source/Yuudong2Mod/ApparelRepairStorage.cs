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

        // 로딩 도중에는 맵 등록이 끝나지 않았다. 맵 초기화가 끝난 뒤 기존 보관물을 반환한다.
        public override void PostMapInit()
        {
            base.PostMapInit();
            if (!ApparelRepairUtility.Active && parent.Spawned && innerContainer.Count > 0)
                EjectContents(parent.Map);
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
}
