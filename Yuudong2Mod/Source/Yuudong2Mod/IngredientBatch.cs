using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    // 작업대 일을 할 때 바닐라는 재료 종류마다 집어서 작업대로 가져가 내려놓고 다음 재료를 가지러 간다(같은 종류만 한 번에 든다).
    // 재료를 모으는 첫 단계에 들어설 때 한 번 "모아 담기"로 건너간다. 가까운 재료부터 차례로 들러 들 수 있는 무게까지 소지품에 담는다.
    // 모아 담기 단계는 바닐라 단계 목록 끝에 붙인다. 중간에 끼우면 저장된 단계 번호가 밀려서, 기능을 켜기 전 세이브의 정착민이 엉뚱한 단계에서 다시 시작한다.
    // 그다음은 바닐라 단계가 그대로 돈다. 바닐라는 소지품에 든 재료도 꺼내 쓸 수 있어서, 작업대에 도착하면 소지품에서 하나씩 꺼내 내려놓는다.
    // 무게가 넘쳐 못 담은 재료는 바닐라처럼 따로 가지러 간다. 일이 끊기면 담아 둔 재료는 소지품 비우기로 저장 구역에 돌려놓는다.
    public static class IngredientBatchUtility
    {
        // 모아 담을 다음 재료: 아직 바닥에 있고 무게가 맞는 재료 중 지금 자리에서 가장 가까운 것. 없으면 -1.
        public static int NextIndex(Pawn pawn, Job job, HashSet<Thing> skipped)
        {
            List<LocalTargetInfo> queue = job.targetQueueB;
            if (queue == null || job.countQueue == null)
            {
                return -1;
            }
            float free = MultiHaulUtility.FreeMass(pawn);
            int best = -1;
            float bestDist = float.MaxValue;
            for (int i = 0; i < queue.Count && i < job.countQueue.Count; i++)
            {
                Thing thing = queue[i].Thing;
                int count = job.countQueue[i];
                if (thing == null || !thing.Spawned || thing.Map != pawn.Map || count <= 0 || count > thing.stackCount || skipped.Contains(thing))
                {
                    continue;
                }
                if (count * thing.GetStatValue(StatDefOf.Mass) > free)
                {
                    continue;
                }
                float dist = (thing.Position - pawn.Position).LengthHorizontalSquared;
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = i;
                }
            }
            return best;
        }

        // 바닥에 있는 재료 더미가 둘 이상이어야 모아 담는다. 하나면 바닐라와 같다.
        public static bool Worth(Pawn pawn, Job job)
        {
            if (!MultiHaulUtility.CanBatch(pawn) || job.targetQueueB == null)
            {
                return false;
            }
            int onGround = 0;
            foreach (LocalTargetInfo target in job.targetQueueB)
            {
                if (target.Thing != null && target.Thing.Spawned)
                {
                    onGround++;
                }
            }
            return onGround >= 2;
        }

        // 재료를 소지품에 담고 대기열의 물건을 담은 물건으로 바꾼다. 다른 소지품과 합치지 않아야 대기열이 가리키는 물건이 그대로 남는다.
        public static bool Take(Pawn pawn, Job job, Thing thing)
        {
            int index = job.targetQueueB.FindIndex(t => t.Thing == thing);
            if (index < 0 || !thing.Spawned || !pawn.CanReachImmediate(thing, PathEndMode.ClosestTouch))
            {
                return false;
            }
            int count = job.countQueue[index];
            if (count <= 0 || count > thing.stackCount || count * thing.GetStatValue(StatDefOf.Mass) > MultiHaulUtility.FreeMass(pawn))
            {
                return false;
            }
            if (!MultiHaulUtility.TryTakeSplit(pawn, thing, count, out Thing split))
            {
                return false;
            }
            job.targetQueueB[index] = split;
            return true;
        }

        // 일이 끊겨 소지품에 남은 이 일의 재료는 바닐라 소지품 비우기로 넘긴다.
        public static void FlagLeftovers(Pawn pawn, Job job)
        {
            if (pawn.inventory == null || job?.targetQueueB == null)
            {
                return;
            }
            foreach (LocalTargetInfo target in job.targetQueueB)
            {
                if (target.Thing != null && pawn.inventory.innerContainer.Contains(target.Thing))
                {
                    pawn.inventory.UnloadEverything = true;
                    return;
                }
            }
        }

        // 맨 앞은 바닐라 마지막 단계가 끝나 자연히 넘어왔을 때 일을 끝내는 단계(바닐라와 같다). 모아 담기는 그다음부터.
        public static List<Toil> GatherToils(JobDriver driver, Toil extract)
        {
            List<Toil> toils = new List<Toil>();
            HashSet<Thing> skipped = new HashSet<Thing>();
            // UpdateResourceCounts는 모든 저장소를 훑으므로 수거를 마치거나 중단할 때만 갱신한다.
            Map dirtyMap = null;
            void RefreshCounts()
            {
                dirtyMap?.resourceCounter.UpdateResourceCounts();
                dirtyMap = null;
            }
            driver.AddFinishAction(_ => RefreshCounts());
            Toil done = Toils_Jump.Jump(extract);
            Action jump = done.initAction;
            done.initAction = () =>
            {
                RefreshCounts();
                jump();
            };

            Toil end = ToilMaker.MakeToil("Yuudong2GatherEnd");
            end.initAction = delegate
            {
                driver.EndJobWith(JobCondition.Succeeded);
            };
            end.defaultCompleteMode = ToilCompleteMode.Instant;
            toils.Add(end);

            Toil start = ToilMaker.MakeToil("Yuudong2GatherStart");
            start.initAction = delegate
            {
                skipped.Clear();
                if (!Worth(driver.pawn, driver.job))
                {
                    driver.JumpToToil(done);
                }
            };
            start.defaultCompleteMode = ToilCompleteMode.Instant;
            toils.Add(start);

            Toil next = ToilMaker.MakeToil("Yuudong2GatherNext");
            next.initAction = delegate
            {
                int index = NextIndex(driver.pawn, driver.job, skipped);
                if (index < 0)
                {
                    driver.JumpToToil(done);
                    return;
                }
                driver.job.SetTarget(TargetIndex.B, driver.job.targetQueueB[index]);
            };
            next.defaultCompleteMode = ToilCompleteMode.Instant;
            toils.Add(next);

            Toil walk = ToilMaker.MakeToil("Yuudong2GatherWalk");
            walk.initAction = delegate
            {
                Thing thing = driver.job.GetTarget(TargetIndex.B).Thing;
                if (thing == null || !thing.Spawned)
                {
                    driver.JumpToToil(next);
                    return;
                }
                driver.pawn.pather.StartPath(thing, PathEndMode.ClosestTouch);
            };
            walk.tickAction = delegate
            {
                Thing thing = driver.job.GetTarget(TargetIndex.B).Thing;
                if (thing == null || !thing.Spawned || thing.IsForbidden(driver.pawn))
                {
                    if (thing != null)
                    {
                        skipped.Add(thing);
                    }
                    driver.pawn.pather.StopDead();
                    driver.JumpToToil(next);
                }
            };
            walk.defaultCompleteMode = ToilCompleteMode.PatherArrival;
            toils.Add(walk);

            Toil take = ToilMaker.MakeToil("Yuudong2GatherTake");
            take.initAction = delegate
            {
                Thing thing = driver.job.GetTarget(TargetIndex.B).Thing;
                if (thing != null)
                {
                    if (Take(driver.pawn, driver.job, thing))
                    {
                        dirtyMap = driver.pawn.Map;
                    }
                    else
                    {
                        skipped.Add(thing);
                    }
                }
            };
            take.defaultCompleteMode = ToilCompleteMode.Instant;
            toils.Add(take);

            toils.Add(Toils_Jump.Jump(next));
            toils.Add(done);
            return toils;
        }
    }

    [HarmonyPatchCategory(SaveCompatibility.Category)]
    [HarmonyPatch(typeof(JobDriver_DoBill), "MakeNewToils")]
    internal static class JobDriver_DoBill_MakeNewToils_IngredientBatch_Patch
    {
        private const string ExtractToilName = "ExtractNextTargetFromQueue";

        private static IEnumerable<Toil> Postfix(IEnumerable<Toil> __result, JobDriver_DoBill __instance)
        {
            bool active = Yuudong2Mod.AppliedFeatures.Contains(Features.IngredientBatch);
            if (!active && Scribe.mode != LoadSaveMode.PostLoadInit)
            {
                return __result;
            }

            // 수거 도중 저장하고 기능을 꺼도 기존 단계 번호를 복원한다.
            List<Toil> toils = new List<Toil>(__result);
            bool resuming = __instance.CurToilIndex >= toils.Count;
            if (!active && !resuming)
            {
                return toils;
            }

            __instance.AddFinishAction(delegate(JobCondition condition)
            {
                if (condition != JobCondition.Succeeded)
                {
                    IngredientBatchUtility.FlagLeftovers(__instance.pawn, __instance.job);
                }
            });

            Toil extract = toils.Find(t => t.debugName == ExtractToilName);
            if (extract == null)
            {
                Log.ErrorOnce($"[Yuudong2Mod] 재료 한 번에 가져오기: 바닐라 작업대 일에서 '{ExtractToilName}' 단계를 찾지 못해 바닐라처럼 나릅니다.", 73920413);
                return toils;
            }

            List<Toil> gather = IngredientBatchUtility.GatherToils(__instance, extract);
            Action original = extract.initAction;
            bool tried = resuming;
            extract.initAction = delegate
            {
                if (!tried)
                {
                    tried = true;
                    if (IngredientBatchUtility.Worth(__instance.pawn, __instance.job))
                    {
                        __instance.JumpToToil(gather[1]);
                        return;
                    }
                }
                original?.Invoke();
            };
            toils.AddRange(gather);
            return toils;
        }
    }
}
