using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod.OrderTools
{
    // 물건을 선택했을 때 뜨는 지정 버튼 목록에 긴급 운반, 마무리, 비슷한 것 선택을 넣는다.
    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(ReverseDesignatorDatabase), "InitDesignators")]
    internal static class ReverseDesignatorDatabase_InitDesignators_OrderTools_Patch
    {
        private static void Postfix(List<Designator> ___desList)
        {
            foreach (Designator designator in new Designator[] { new Designator_HaulUrgently(), new Designator_FinishOff(), new Designator_SelectSimilarReverse() })
            {
                if (Current.Game.Rules.DesignatorAllowed(designator))
                {
                    ___desList.Add(designator);
                }
            }
        }
    }

    // 바닐라 도구의 우클릭 메뉴에 맵 전체 명령을 더한다.
    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(Designator), nameof(Designator.RightClickFloatMenuOptions), MethodType.Getter)]
    internal static class Designator_RightClickFloatMenuOptions_OrderTools_Patch
    {
        private static IEnumerable<FloatMenuOption> Postfix(IEnumerable<FloatMenuOption> values, Designator __instance)
        {
            foreach (FloatMenuOption option in values)
            {
                yield return option;
            }

            Map map = Find.CurrentMap;
            if (map == null)
            {
                yield break;
            }

            if (__instance is Designator_Haul)
            {
                yield return new FloatMenuOption("Yuudong2.OrderTools.Haul.All".Translate(), () => OrderToolsUtility.Report(
                    OrderToolsUtility.DesignateAll(__instance, map, ThingRequestGroup.HaulableEver), "Yuudong2.OrderTools.Haul.Done", "Yuudong2.OrderTools.Haul.None"));
            }
            else if (__instance is Designator_Strip)
            {
                yield return new FloatMenuOption("Yuudong2.OrderTools.Strip.All".Translate(), () => OrderToolsUtility.Report(
                    OrderToolsUtility.DesignateAll(__instance, map, ThingRequestGroup.Everything, t => (t is Corpse || t is Pawn) && t.Faction != Faction.OfPlayer
                        && (!(t is Corpse corpse) || corpse.InnerPawn?.Faction != Faction.OfPlayer)),
                    "Yuudong2.OrderTools.Strip.Done", "Yuudong2.OrderTools.Strip.None"));
            }
            else if (__instance is Designator_PlantsCut)
            {
                yield return new FloatMenuOption("Yuudong2.OrderTools.Cut.Blighted".Translate(), () => OrderToolsUtility.Report(
                    OrderToolsUtility.DesignateAll(__instance, map, ThingRequestGroup.Plant, t => t is Plant plant && plant.Blighted && !OrderToolsUtility.Has(plant, DesignationDefOf.CutPlant)),
                    "Yuudong2.OrderTools.Cut.Done", "Yuudong2.OrderTools.Cut.None"));
            }
            else if (__instance is Designator_Mine)
            {
                yield return new FloatMenuOption("Yuudong2.OrderTools.Mine.Connected".Translate(), () => OrderToolsUtility.Report(
                    MineConnected(map), "Yuudong2.OrderTools.Mine.Done", "Yuudong2.OrderTools.Mine.None"));
            }
        }

        private static Thing OreAt(IntVec3 cell, Map map)
        {
            if (!cell.InBounds(map))
            {
                return null;
            }

            Building building = map.edificeGrid[cell];
            return building?.def.building != null && building.def.mineable && building.def.building.isResourceRock ? building : null;
        }

        // 선택한 광석과 이미 채굴 지정된 광석에서 시작해, 같은 종류로 이어진 광석 전부에 채굴 지정을 건다.
        private static int MineConnected(Map map)
        {
            DesignationManager manager = map.designationManager;
            foreach (object obj in Find.Selector.SelectedObjects)
            {
                if (obj is Thing thing && thing.Spawned && thing.Map == map && OreAt(thing.Position, map) != null && manager.DesignationAt(thing.Position, DesignationDefOf.Mine) == null)
                {
                    manager.AddDesignation(new Designation(thing.Position, DesignationDefOf.Mine));
                }
            }

            List<IntVec3> start = manager.SpawnedDesignationsOfDef(DesignationDefOf.Mine).Where(d => !d.target.HasThing).Select(d => d.target.Cell).ToList();
            HashSet<IntVec3> seen = new HashSet<IntVec3>(start);
            Queue<IntVec3> queue = new Queue<IntVec3>(start.Where(c => !c.Fogged(map)));
            int added = 0;
            while (queue.Count > 0)
            {
                IntVec3 from = queue.Dequeue();
                Thing ore = OreAt(from, map);
                if (ore == null)
                {
                    continue;
                }

                foreach (IntVec3 offset in GenAdj.AdjacentCellsAround)
                {
                    IntVec3 to = from + offset;
                    if (seen.Contains(to) || OreAt(to, map)?.def != ore.def)
                    {
                        continue;
                    }

                    seen.Add(to);
                    manager.AddDesignation(new Designation(to, DesignationDefOf.Mine));
                    added++;
                    queue.Enqueue(to);
                }
            }

            return added;
        }
    }

    // 금지·허용 도구의 아이콘을 더 알아보기 쉬운 것으로 바꾼다.
    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(Designator_Forbid), MethodType.Constructor)]
    internal static class Designator_Forbid_Icon_Patch
    {
        private static void Postfix(Designator_Forbid __instance)
        {
            __instance.icon = OrderToolsUtility.Icon("forbid");
        }
    }

    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(Designator_Unforbid), MethodType.Constructor)]
    internal static class Designator_Unforbid_Icon_Patch
    {
        private static void Postfix(Designator_Unforbid __instance)
        {
            __instance.icon = OrderToolsUtility.Icon("allow");
        }
    }
}
