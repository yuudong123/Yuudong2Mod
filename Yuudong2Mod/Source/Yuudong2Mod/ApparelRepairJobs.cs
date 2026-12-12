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

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Game, Dictionary<int, int>> cooldowns = new();
        public static Dictionary<int, int> RetryTicks => cooldowns.GetOrCreateValue(Current.Game);

        private static readonly Dictionary<ThingDef, int> tmpNeed = new Dictionary<ThingDef, int>();

        private static readonly List<Thing> tmpCandidates = new List<Thing>();

        public override float GetPriority(Pawn pawn)
        {
            if (!ApparelRepairUtility.Active || !pawn.Spawned || ApparelRepairUtility.BenchDefs.Count == 0)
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

        // 재시도 대기는 현재 게임에만 적용한다.
        private static bool Waiting(Pawn pawn)
        {
            if (!RetryTicks.TryGetValue(pawn.thingIDNumber, out int next))
            {
                return false;
            }
            int left = next - Find.TickManager.TicksGame;
            return left > 0 && left <= RetryInterval;
        }

        public static void Postpone(Pawn pawn)
        {
            RetryTicks[pawn.thingIDNumber] = Find.TickManager.TicksGame + RetryInterval;
        }

        private static Job GiveUp(Pawn pawn)
        {
            Postpone(pawn);
            tmpNeed.Clear();
            return null;
        }

        protected override Job TryGiveJob(Pawn pawn)
        {
            if (!ApparelRepairUtility.Active) return null;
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
            this.FailOn(() => !ApparelRepairUtility.Active || Comp == null || (Comp.State != ApparelRepairState.Idle && !Comp.HasClothesOf(pawn)));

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
            var extra = Yuudong2Mod.AppliedFeatures.Contains(Features.BillTools) ? BillToolsUtility.AlsoCount(bill) : null;
            if (extra == null && !def.IsApparel && !ApparelRepairUtility.IsRepairableWeapon(def))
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
                        Thing item = repairing[k];
                        if ((item.def == def || extra?.Allows(item.def) == true) &&
                            __instance.CountValidThing(item, bill, item.def))
                        {
                            __result++;
                        }
                    }
                }
            }
        }
    }
}
