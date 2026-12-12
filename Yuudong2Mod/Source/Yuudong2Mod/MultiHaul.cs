using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Yuudong2Mod
{
    [DefOf]
    public static class MultiHaulDefOf
    {
        public static JobDef Yuudong2_HaulBatch;

        public static JobDef Yuudong2_UnloadHauled;

        static MultiHaulDefOf()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(MultiHaulDefOf));
        }
    }

    // 저장 구역으로 물건을 옮길 때, 첫 물건을 손에 든 뒤 근처의 다른 옮길 물건을 들 수 있는 무게까지 소지품에 담아 같이 나른다.
    // 더 담을 물건은 일을 실제로 시작한 뒤 한 번만 찾는다. 작업 탐색 단계에서는 일 종류만 바꿔서 비용이 붙지 않는다.
    public static class MultiHaulUtility
    {
        public const float SearchRadius = 12f;

        public const int MaxExtras = 24;

        internal const float MinFreeMass = 0.05f;

        public static bool CanBatch(Pawn pawn)
        {
            return pawn.Faction == Faction.OfPlayer && pawn.inventory != null && (pawn.RaceProps.Humanlike || pawn.RaceProps.IsMechanoid)
                && MassUtility.CanEverCarryAnything(pawn) && !pawn.IsQuestLodger();
        }

        public static bool Usable(Thing thing, Pawn pawn)
        {
            return thing != null && thing.Spawned && thing.Map == pawn.Map && !thing.IsForbidden(pawn);
        }

        // 소지품에 더 담을 수 있는 무게. 입은 옷과 든 무기는 빼고 소지품 무게만 운반 한도에서 뺀다.
        // 맵 안에서는 무게가 이동 속도에 영향을 주지 않는데, 갑옷과 무기만으로 한도가 거의 차는 정착민(작은 종족 등)은
        // 바닐라 여유 무게로 세면 아무것도 더 담지 못해 한 번에 한 묶음씩만 나르게 된다.
        public static float FreeMass(Pawn pawn)
        {
            return Mathf.Max(MassUtility.Capacity(pawn) - MassUtility.InventoryMass(pawn), 0f);
        }

        public static int CountThatFits(Thing thing, float freeMass)
        {
            float unitMass = thing.GetStatValue(StatDefOf.Mass);
            return unitMass <= 0f ? thing.stackCount : Mathf.Min(thing.stackCount, Mathf.FloorToInt(freeMass / unitMass));
        }

        // 소지품에서 다른 더미와 합치면 이후 단계의 물건 참조가 사라진다.
        internal static bool TryTakeSplit(Pawn pawn, Thing thing, int count, out Thing split)
        {
            Map map = pawn.Map;
            IntVec3 cell = thing.Position;
            split = thing.SplitOff(count);
            if (pawn.inventory.innerContainer.TryAdd(split, canMergeWithExistingStacks: false))
            {
                thing.def.soundPickup?.PlayOneShot(new TargetInfo(cell, map));
                return true;
            }
            if (!split.Spawned && !split.Destroyed)
            {
                GenPlace.TryPlaceThing(split, cell, map, ThingPlaceMode.Near);
            }
            return false;
        }

        // pawn이 서 있는 곳(첫 물건을 집은 자리) 둘레를 가까운 칸부터 훑어, 같은 방에 있고 더 좋은 저장 칸이 있는 물건을 고른다.
        // 고른 물건과 그 저장 칸은 이 일로 예약해 두어, 저장 공간보다 많이 줍거나 다른 정착민과 겹치지 않게 한다.
        public static void PlanExtras(Pawn pawn, Job job, List<Thing> extras, List<int> counts)
        {
            float free = FreeMass(pawn);
            if (free < MinFreeMass)
            {
                return;
            }
            Map map = pawn.Map;
            Room room = pawn.GetRoom();
            ICollection<Thing> haulables = map.listerHaulables.ThingsPotentiallyNeedingHauling();
            Thing carried = pawn.carryTracker.CarriedThing;
            int cells = GenRadial.NumCellsInRadius(SearchRadius);
            for (int i = 0; i < cells; i++)
            {
                IntVec3 cell = pawn.Position + GenRadial.RadialPattern[i];
                if (!cell.InBounds(map))
                {
                    continue;
                }
                List<Thing> things = cell.GetThingList(map);
                for (int j = 0; j < things.Count; j++)
                {
                    Thing thing = things[j];
                    if (thing.def.category != ThingCategory.Item || thing is Corpse || thing == carried || !haulables.Contains(thing))
                    {
                        continue;
                    }
                    int count = CountThatFits(thing, free);
                    if (count <= 0 || thing.IsForbidden(pawn) || thing.GetRoom() != room || !HaulAIUtility.PawnCanAutomaticallyHaulFast(pawn, thing, false))
                    {
                        continue;
                    }
                    if (!StoreUtility.TryFindBestBetterStoreCellFor(thing, pawn, map, StoreUtility.CurrentStoragePriorityOf(thing), pawn.Faction, out IntVec3 storeCell))
                    {
                        continue;
                    }
                    if (!pawn.Reserve(thing, job, 1, -1, null, false))
                    {
                        continue;
                    }
                    pawn.Reserve(storeCell, job, 1, -1, null, false);
                    extras.Add(thing);
                    counts.Add(count);
                    free -= count * thing.GetStatValue(StatDefOf.Mass);
                    if (extras.Count >= MaxExtras || free < MinFreeMass)
                    {
                        return;
                    }
                }
            }
        }

        public static Job UnloadJob(List<Thing> hauled)
        {
            Job job = JobMaker.MakeJob(MultiHaulDefOf.Yuudong2_UnloadHauled);
            job.targetQueueA = new List<LocalTargetInfo>();
            if (hauled != null)
            {
                foreach (Thing thing in hauled)
                {
                    job.targetQueueA.Add(thing);
                }
            }
            return job;
        }

        // 일이 끊겨 소지품에 남은 물건은 바닐라의 소지품 비우기 표시로 넘긴다. 정착민은 생각 트리가, 메카노이드는 다음 운반 때 우리 일이 처리한다.
        public static void FlagLeftovers(Pawn pawn, List<Thing> hauled)
        {
            if (pawn.inventory == null || hauled == null)
            {
                return;
            }
            for (int i = 0; i < hauled.Count; i++)
            {
                if (hauled[i] != null && pawn.inventory.innerContainer.Contains(hauled[i]))
                {
                    pawn.inventory.UnloadEverything = true;
                    return;
                }
            }
        }
    }
}
