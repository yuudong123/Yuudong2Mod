using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Yuudong2Mod
{
    public class JobDriver_HaulBatch : JobDriver_HaulToCell
    {
        private const string CarryToilName = "CarryHauledThingToCell";

        private readonly BatchPickup pickup = new();

        private bool unloadQueued;

        public int TakenCount => pickup.taken.Count;

        public override void ExposeData()
        {
            base.ExposeData();
            pickup.ExposeData(loadingContainer: false);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            AddFinishAction(delegate
            {
                if (!unloadQueued)
                {
                    MultiHaulUtility.FlagLeftovers(pawn, pickup.taken);
                }
            });

            bool inserted = false;
            foreach (Toil toil in base.MakeNewToils())
            {
                if (!inserted && toil.debugName == CarryToilName)
                {
                    inserted = true;
                    foreach (Toil extraToil in pickup.Toils(this, Plan, loadingContainer: false))
                    {
                        yield return extraToil;
                    }
                }
                yield return toil;
            }
            if (!inserted)
            {
                Log.ErrorOnce($"[Yuudong2Mod] 여러 개 운반: 바닐라 운반 일에서 '{CarryToilName}' 단계를 찾지 못해 한 개씩만 옮깁니다. JobDriver_HaulToCell이 바뀌었는지 확인하세요.", 73920411);
            }

            Toil queueUnload = ToilMaker.MakeToil("QueueUnload");
            queueUnload.initAction = QueueUnload;
            queueUnload.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return queueUnload;
        }

        private void Plan()
        {
            pickup.extras.Clear();
            pickup.extraCounts.Clear();
            if (pawn.carryTracker.CarriedThing != null)
            {
                MultiHaulUtility.PlanExtras(pawn, job, pickup.extras, pickup.extraCounts);
            }
        }

        private void QueueUnload()
        {
            List<Thing> taken = pickup.taken;
            taken.RemoveAll(x => x == null || !pawn.inventory.innerContainer.Contains(x));
            if (taken.Count == 0)
            {
                return;
            }
            pawn.jobs.jobQueue.EnqueueFirst(MultiHaulUtility.UnloadJob(taken), JobTag.Misc);
            unloadQueued = true;
        }
    }

    // 소지품에 담아 온 물건을 하나씩 손으로 옮겨 저장 칸에 내려놓는다. 넘겨받은 목록이 없으면 바닐라가 비워야 한다고 표시한 물건을 내려놓는다.
    public class JobDriver_UnloadHauled : JobDriver
    {
        private const TargetIndex ItemInd = TargetIndex.A;

        private const TargetIndex CellInd = TargetIndex.B;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return true;
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            AddFinishAction(delegate
            {
                if (pawn.inventory == null)
                {
                    return;
                }
                Thing current = job.GetTarget(ItemInd).Thing;
                if (current != null && pawn.inventory.innerContainer.Contains(current))
                {
                    pawn.inventory.UnloadEverything = true;
                    return;
                }
                if (job.targetQueueA == null)
                {
                    return;
                }
                for (int i = 0; i < job.targetQueueA.Count; i++)
                {
                    Thing left = job.targetQueueA[i].Thing;
                    if (left != null && pawn.inventory.innerContainer.Contains(left))
                    {
                        pawn.inventory.UnloadEverything = true;
                        return;
                    }
                }
            });

            Toil next = ToilMaker.MakeToil("NextHauled");
            next.initAction = delegate
            {
                while (true)
                {
                    Thing thing = NextThing(out int count);
                    if (thing == null)
                    {
                        EndJobWith(JobCondition.Succeeded);
                        return;
                    }
                    if (StoreUtility.TryFindStoreCellNearColonyDesperate(thing, pawn, out IntVec3 cell) && pawn.Reserve(cell, job, 1, -1, null, false))
                    {
                        job.SetTarget(ItemInd, thing);
                        job.SetTarget(CellInd, cell);
                        job.count = count;
                        return;
                    }
                    if (!pawn.inventory.innerContainer.TryDrop(thing, ThingPlaceMode.Near, count, out Thing _))
                    {
                        EndJobWith(JobCondition.Incompletable);
                        return;
                    }
                }
            };
            next.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return next;

            yield return Toils_Goto.GotoCell(CellInd, PathEndMode.Touch);

            Toil toHands = ToilMaker.MakeToil("HauledToHands");
            toHands.initAction = delegate
            {
                Thing thing = job.GetTarget(ItemInd).Thing;
                if (thing == null || !pawn.inventory.innerContainer.Contains(thing))
                {
                    JumpToToil(next);
                    return;
                }
                if (!pawn.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation) || !thing.def.EverStorable(false))
                {
                    pawn.inventory.innerContainer.TryDrop(thing, ThingPlaceMode.Near, job.count, out thing);
                    thing?.SetForbidden(false, false);
                    JumpToToil(next);
                    return;
                }
                pawn.inventory.innerContainer.TryTransferToContainer(thing, pawn.carryTracker.innerContainer, job.count, out thing);
                if (thing == null)
                {
                    JumpToToil(next);
                    return;
                }
                job.SetTarget(ItemInd, thing);
                thing.SetForbidden(false, false);
            };
            toHands.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return toHands;

            Toil carryToCell = Toils_Haul.CarryHauledThingToCell(CellInd);
            yield return carryToCell;
            yield return Toils_Haul.PlaceHauledThingInCell(CellInd, carryToCell, true);

            Toil release = ToilMaker.MakeToil("ReleaseCell");
            release.initAction = delegate
            {
                LocalTargetInfo cell = job.GetTarget(CellInd);
                if (pawn.Map.reservationManager.ReservedBy(cell, pawn, job))
                {
                    pawn.Map.reservationManager.Release(cell, pawn, job);
                }
            };
            release.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return release;

            yield return Toils_Jump.Jump(next);
        }

        private Thing NextThing(out int count)
        {
            while (!job.targetQueueA.NullOrEmpty())
            {
                Thing thing = job.targetQueueA[0].Thing;
                job.targetQueueA.RemoveAt(0);
                if (thing != null && pawn.inventory.innerContainer.Contains(thing))
                {
                    count = thing.stackCount;
                    return thing;
                }
            }
            if (pawn.inventory.UnloadEverything)
            {
                ThingCount unloadable = pawn.inventory.FirstUnloadableThing;
                count = unloadable.Count;
                return unloadable.Thing;
            }
            count = 0;
            return null;
        }
    }

    [HarmonyPatchCategory(Features.MultiHaul)]
    [HarmonyPatch(typeof(HaulAIUtility), nameof(HaulAIUtility.HaulToStorageJob))]
    internal static class HaulAIUtility_HaulToStorageJob_MultiHaul_Patch
    {
        private static void Postfix(Pawn p, ref Job __result)
        {
            if (__result == null || __result.def != JobDefOf.HaulToCell || !MultiHaulUtility.CanBatch(p))
            {
                return;
            }
            // 메카노이드 생각 트리에는 소지품 비우기가 없어서, 끊긴 운반의 남은 물건은 다음 운반 일 대신 먼저 내려놓게 한다.
            if (p.RaceProps.IsMechanoid && p.inventory.UnloadEverything)
            {
                __result = MultiHaulUtility.UnloadJob(null);
                return;
            }
            __result.def = MultiHaulDefOf.Yuudong2_HaulBatch;
        }
    }
}
