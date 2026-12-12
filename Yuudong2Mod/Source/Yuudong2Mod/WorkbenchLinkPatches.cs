using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Yuudong2Mod
{
    // 지시서 추가·삭제·순서 바꾸기를 같은 무리의 다른 작업대에도 한다.
    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(BillStack))]
    internal static class BillStack_WorkbenchLink_Patch
    {
        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.AddBill))]
        private static void AddBill(BillStack __instance) => Changed(__instance, false);

        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.Delete))]
        private static void Delete(BillStack __instance) => Changed(__instance, false);

        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.Clear))]
        private static void Clear(BillStack __instance) => Changed(__instance, false);

        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.RemoveIncompletableBills))]
        private static void RemoveIncompletableBills(BillStack __instance) => Changed(__instance, false);

        [HarmonyPostfix, HarmonyPatch(nameof(BillStack.Reorder))]
        private static void Reorder(BillStack __instance) => Changed(__instance, true);

        private static void Changed(BillStack stack, bool reordered)
        {
            if (WorkbenchLinkUtility.Suppressed || !(stack?.billGiver is Building_WorkTable bench) || !WorkbenchLinkStorage.Active)
            {
                return;
            }

            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            if (storage.GroupOf(bench) is WorkbenchLinkGroup group)
            {
                storage.Sync(group, reordered ? bench : null);
            }
        }
    }

    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(Building))]
    internal static class Building_WorkbenchLink_Patch
    {
        // 옮기기(포장), 해체, 파괴는 무리를 떠난다. 중력선 이륙(WillReplace)은 실려 가는 동안 무리를 유지한다.
        [HarmonyPrefix, HarmonyPatch(nameof(Building.DeSpawn))]
        private static void DeSpawn(Building __instance, DestroyMode mode)
        {
            if (!(__instance is Building_WorkTable bench) || mode == DestroyMode.WillReplace || !WorkbenchLinkStorage.Active)
            {
                return;
            }

            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            if (storage.GroupOf(bench) is WorkbenchLinkGroup group)
            {
                if (mode == DestroyMode.KillFinalize)
                {
                    storage.RememberForRebuild(bench, group);
                }

                storage.Leave(group, bench);
            }
        }

        [HarmonyPostfix, HarmonyPatch(nameof(Building.GetGizmos))]
        private static IEnumerable<Gizmo> GetGizmos(IEnumerable<Gizmo> __result, Building __instance)
        {
            foreach (Gizmo gizmo in __result)
            {
                yield return gizmo;
            }

            if (__instance is Building_WorkTable bench && bench.Faction == Faction.OfPlayer && bench.Spawned && WorkbenchLinkStorage.Active)
            {
                foreach (Gizmo gizmo in WorkbenchLinkGizmos.For(bench))
                {
                    yield return gizmo;
                }
            }
        }

        [HarmonyPostfix, HarmonyPatch(nameof(Building.DrawExtraSelectionOverlays))]
        private static void DrawExtraSelectionOverlays(Building __instance)
        {
            if (__instance is Building_WorkTable bench && WorkbenchLinkStorage.Active)
            {
                WorkbenchLinkGizmos.DrawOverlay(bench);
            }
        }
    }

    // 다시 지은 작업대를 원래 무리로 돌려보낸다. 지시서 복구(RebuildBills)가 지시서를 넣은 뒤에 돌아야 같은 지시서가 합쳐진다.
    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(Frame), nameof(Frame.CompleteConstruction))]
    internal static class Frame_CompleteConstruction_WorkbenchLink_Patch
    {
        private static void Prefix(Frame __instance, out (Map map, IntVec3 cell) __state)
        {
            __state = (__instance.Map, __instance.Position);
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(Frame __instance, (Map map, IntVec3 cell) __state)
        {
            if (__state.map == null || !WorkbenchLinkStorage.Active)
            {
                return;
            }

            foreach (Thing thing in __state.cell.GetThingList(__state.map))
            {
                if (thing is Building_WorkTable bench && thing.def == __instance.def.entityDefToBuild)
                {
                    WorkbenchLinkStorage.Current.TryRejoin(bench);
                    return;
                }
            }
        }
    }

    // "X번 반복"은 무리 전체에서 센다. 다른 작업대에서 만드는 사본이 남은 횟수를 다 채우면 새로 시작하지 않는다.
    // "X개가 될 때까지"도 다른 작업대에서 만드는 양까지 세어 목표를 넘기지 않는다.
    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(Bill), nameof(Bill.PawnAllowedToStartAnew))]
    internal static class Bill_PawnAllowedToStartAnew_WorkbenchLink_Patch
    {
        private static void Postfix(Bill __instance, Pawn p, ref bool __result)
        {
            if (!__result || !(__instance is Bill_Production bill) || !WorkbenchLinkStorage.Active)
            {
                return;
            }

            if (bill is Bill_ProductionWithUft uft && uft.BoundUft != null)
            {
                return;
            }

            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            if (storage.RowOf(bill) == null)
            {
                return;
            }

            int busy = storage.InProgressElsewhere(bill, p);
            if (busy == 0)
            {
                return;
            }

            bool full;
            if (bill.repeatMode == BillRepeatModeDefOf.RepeatCount)
            {
                full = busy >= bill.repeatCount;
            }
            else if (bill.repeatMode == BillRepeatModeDefOf.TargetCount && bill.recipe.WorkerCounter.CanCountProducts(bill))
            {
                int perIteration = bill.recipe.products != null && bill.recipe.products.Count == 1 ? Math.Max(1, bill.recipe.products[0].count) : 1;
                full = bill.recipe.WorkerCounter.CountProducts(bill) + busy * perIteration >= bill.targetCount;
            }
            else
            {
                return;
            }

            if (full)
            {
                JobFailReason.Is("Yuudong2.WorkbenchLink.InProgress".Translate(), bill.Label);
                __result = false;
            }
        }
    }

    [HarmonyPatchCategory(Features.WorkbenchLink)]
    [HarmonyPatch(typeof(Bill_Production), nameof(Bill_Production.Notify_IterationCompleted))]
    internal static class Bill_Production_Notify_IterationCompleted_WorkbenchLink_Patch
    {
        private static void Prefix(Bill_Production __instance, out int __state)
        {
            __state = __instance.repeatCount;
            if (WorkbenchLinkStorage.Active && WorkbenchLinkStorage.Current.RowOf(__instance) is WorkbenchLinkRow row)
            {
                // 아직 안 퍼진 수정이 있으면 먼저 퍼뜨려 모든 사본이 같은 수에서 줄게 한다.
                WorkbenchLinkStorage.Current.SyncSettings(row);
                __state = __instance.repeatCount;
            }
        }

        private static void Postfix(Bill_Production __instance, int __state)
        {
            int done = __state - __instance.repeatCount;
            if (done > 0 && WorkbenchLinkStorage.Active)
            {
                WorkbenchLinkStorage.Current.OnRepeatsDone(__instance, done);
            }
        }
    }

    [StaticConstructorOnStartup]
    internal static class WorkbenchLinkGizmos
    {
        private static readonly Texture2D LinkTex = ContentFinder<Texture2D>.Get("UI/Commands/LinkStorageSettings");
        private static readonly Texture2D UnlinkTex = ContentFinder<Texture2D>.Get("UI/Commands/UnlinkStorageSettings");
        private static readonly Texture2D SelectTex = ContentFinder<Texture2D>.Get("UI/Commands/SelectAllLinked");
        private static readonly Material LinkedMat = MaterialPool.MatFrom("UI/Overlays/SelectionBracket", ShaderDatabase.MetaOverlay, new Color(0f, 1f, 1f, 0.2f));

        // 여러 작업대를 고르면 게임이 같은 버튼을 합쳐 작업대마다 동작을 부르므로 여러 번 불려도 같은 결과가 나야 한다.
        public static IEnumerable<Gizmo> For(Building_WorkTable bench)
        {
            WorkbenchLinkStorage storage = WorkbenchLinkStorage.Current;
            WorkbenchLinkGroup group = storage.GroupOf(bench);
            List<Building_WorkTable> selection = WorkbenchLinkUtility.SelectedLike(bench);

            Command_Action link = new Command_Action
            {
                defaultLabel = "Yuudong2.WorkbenchLink.Link".Translate(),
                defaultDesc = "Yuudong2.WorkbenchLink.LinkDesc".Translate(),
                icon = LinkTex,
                action = () =>
                {
                    List<Building_WorkTable> now = WorkbenchLinkUtility.SelectedLike(bench);
                    if (now.Count >= 2 && !(storage.GroupOf(now[0]) is WorkbenchLinkGroup g && now.All(b => storage.GroupOf(b) == g)))
                    {
                        storage.Link(now);
                        Messages.Message("Yuudong2.WorkbenchLink.Linked".Translate(now.Count), MessageTypeDefOf.NeutralEvent, historical: false);
                    }
                },
            };
            if (selection.Count < 2)
            {
                link.Disable("Yuudong2.WorkbenchLink.SelectTwo".Translate());
            }
            else if (group != null && selection.All(b => storage.GroupOf(b) == group))
            {
                link.Disable("Yuudong2.WorkbenchLink.AlreadyLinked".Translate());
            }

            yield return link;
            if (group == null)
            {
                yield break;
            }

            yield return new Command_Action
            {
                defaultLabel = "Yuudong2.WorkbenchLink.Unlink".Translate(),
                defaultDesc = "Yuudong2.WorkbenchLink.UnlinkDesc".Translate(),
                icon = UnlinkTex,
                action = () =>
                {
                    if (storage.GroupOf(bench) is WorkbenchLinkGroup g)
                    {
                        storage.Leave(g, bench);
                    }
                },
            };
            yield return new Command_Action
            {
                defaultLabel = "Yuudong2.WorkbenchLink.SelectLinked".Translate(),
                defaultDesc = "Yuudong2.WorkbenchLink.SelectLinkedDesc".Translate(),
                icon = SelectTex,
                action = () =>
                {
                    if (!(storage.GroupOf(bench) is WorkbenchLinkGroup g))
                    {
                        return;
                    }

                    bool any = false;
                    foreach (Building_WorkTable member in g.members)
                    {
                        if (member.Spawned && member.Map == bench.Map && !Find.Selector.IsSelected(member))
                        {
                            Find.Selector.Select(member, playSound: false);
                            any = true;
                        }
                    }

                    if (any)
                    {
                        SoundDefOf.ThingSelected.PlayOneShotOnCamera();
                    }
                },
            };
        }

        // 선택한 작업대의 무리를 옅은 괄호로 표시한다. 무리마다 한 프레임에 한 번.
        public static void DrawOverlay(Building_WorkTable bench)
        {
            if (!(WorkbenchLinkStorage.Current.GroupOf(bench) is WorkbenchLinkGroup group))
            {
                return;
            }

            if (group.overlayFrame == Time.frameCount)
            {
                return;
            }
            group.overlayFrame = Time.frameCount;
            foreach (Building_WorkTable member in group.members)
            {
                if (member.Spawned && member.Map == bench.Map)
                {
                    SelectionDrawer.DrawSelectionBracketFor(member, LinkedMat);
                }
            }
        }
    }
}
