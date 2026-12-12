using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Yuudong2Mod
{
    // 운반·적재는 경유 물건을 고르는 규칙과 하역 방식만 다르다.
    // 진행 중인 작업을 그대로 불러오도록 기존 키, 단계 개수와 순서를 유지한다.
    internal sealed class BatchPickup
    {
        internal List<Thing> extras = new List<Thing>();

        internal List<int> extraCounts = new List<int>();

        internal List<Thing> taken = new List<Thing>();

        internal Thing current;

        internal int currentCount;

        internal void ExposeData(bool loadingContainer)
        {
            Scribe_Collections.Look(ref extras, loadingContainer ? "extras" : "yuudong2Extras", LookMode.Reference);
            Scribe_Collections.Look(ref extraCounts, loadingContainer ? "extraCounts" : "yuudong2ExtraCounts", LookMode.Value);
            Scribe_Collections.Look(ref taken, loadingContainer ? "taken" : "yuudong2Taken", LookMode.Reference);
            Scribe_References.Look(ref current, loadingContainer ? "current" : "yuudong2Current");
            Scribe_Values.Look(ref currentCount, loadingContainer ? "currentCount" : "yuudong2CurrentCount");
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                extras = extras ?? new List<Thing>();
                extraCounts = extraCounts ?? new List<int>();
                taken = taken ?? new List<Thing>();
                if (extraCounts.Count != extras.Count)
                {
                    extras.Clear();
                    extraCounts.Clear();
                }
            }
        }

        internal IEnumerable<Toil> Toils(JobDriver driver, System.Action planItems, bool loadingContainer)
        {
            Pawn pawn = driver.pawn;
            Toil plan = ToilMaker.MakeToil(loadingContainer ? "PlanLoadExtras" : "PlanExtras");
            plan.initAction = planItems;
            plan.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return plan;

            Toil next = ToilMaker.MakeToil(loadingContainer ? "NextLoadExtra" : "NextExtra");
            next.initAction = delegate
            {
                current = null;
                while (extras.Count > 0 && current == null)
                {
                    Thing thing = extras[0];
                    currentCount = extraCounts[0];
                    extras.RemoveAt(0);
                    extraCounts.RemoveAt(0);
                    if (MultiHaulUtility.Usable(thing, pawn))
                    {
                        current = thing;
                    }
                }
            };
            next.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return next;

            Toil done = Toils_General.Label();
            yield return Toils_Jump.JumpIf(done, () => current == null);

            Toil walk = ToilMaker.MakeToil(loadingContainer ? "GotoLoadExtra" : "GotoExtra");
            walk.initAction = delegate
            {
                pawn.pather.StartPath(current, PathEndMode.ClosestTouch);
            };
            walk.tickAction = delegate
            {
                if (!MultiHaulUtility.Usable(current, pawn))
                {
                    pawn.pather.StopDead();
                    driver.JumpToToil(next);
                }
            };
            walk.defaultCompleteMode = ToilCompleteMode.PatherArrival;
            yield return walk;

            Toil take = ToilMaker.MakeToil(loadingContainer ? "TakeLoadExtra" : "TakeExtra");
            take.initAction = () => TakeCurrent(pawn);
            take.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return take;

            yield return Toils_Jump.Jump(next);
            yield return done;
        }

        private void TakeCurrent(Pawn pawn)
        {
            Thing thing = current;
            current = null;
            if (!MultiHaulUtility.Usable(thing, pawn) || !pawn.CanReachImmediate(thing, PathEndMode.ClosestTouch))
            {
                return;
            }
            int count = Mathf.Min(currentCount, MultiHaulUtility.CountThatFits(thing, MultiHaulUtility.FreeMass(pawn)));
            if (count <= 0)
            {
                return;
            }
            if (MultiHaulUtility.TryTakeSplit(pawn, thing, count, out Thing split))
            {
                taken.Add(split);
            }
        }
    }
}
