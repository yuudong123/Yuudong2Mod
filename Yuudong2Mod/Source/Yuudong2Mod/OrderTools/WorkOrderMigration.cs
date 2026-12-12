using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod.OrderTools
{
    // 작업 우선순위는 세이브에 작업 종류의 순서대로만 적힌다. AllowTool이 있던 세이브를 AllowTool 없이 처음 불러오면
    // "운반+"와 "마무리"의 자리가 뒤로 밀리므로, 세이브에 적힌 모드 순서로 옛 자리를 되짚어 값을 제자리에 옮긴다.
    public static class WorkOrderMigration
    {
        public static List<WorkTypeDef> OldOrder(List<string> savedModIds)
        {
            List<string> ids = savedModIds.Select(id => id.ToLowerInvariant().Replace("_steam", string.Empty)).ToList();
            int allowTool = ids.IndexOf(OrderToolsUtility.AllowToolPackageId.ToLowerInvariant());
            if (allowTool < 0)
            {
                return null;
            }

            int Position(WorkTypeDef def)
            {
                if (def.defName == "HaulingUrgent" || def.defName == "FinishingOff")
                {
                    return allowTool;
                }

                int found = ids.IndexOf((def.modContentPack?.PackageId ?? string.Empty).ToLowerInvariant().Replace("_steam", string.Empty));
                return found < 0 ? int.MaxValue : found;
            }

            return DefDatabase<WorkTypeDef>.AllDefsListForReading.OrderBy(Position).ThenBy(d => d.index).ToList();
        }

        public static void Remap(DefMap<WorkTypeDef, int> map, List<WorkTypeDef> order)
        {
            int[] old = new int[order.Count];
            for (int i = 0; i < order.Count; i++)
            {
                old[i] = i < map.Count ? map[DefDatabase<WorkTypeDef>.AllDefsListForReading[i]] : 0;
            }

            for (int i = 0; i < order.Count; i++)
            {
                map[order[i]] = old[i];
            }
        }

    }

    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(Pawn_WorkSettings), nameof(Pawn_WorkSettings.ExposeData))]
    internal static class Pawn_WorkSettings_ExposeData_OrderTools_Patch
    {
        private static readonly AccessTools.FieldRef<Pawn_WorkSettings, DefMap<WorkTypeDef, int>> Priorities =
            AccessTools.FieldRefAccess<Pawn_WorkSettings, DefMap<WorkTypeDef, int>>("priorities");

        private static List<string> orderSource;

        private static List<WorkTypeDef> oldOrder;

        private static void Postfix(Pawn_WorkSettings __instance)
        {
            if (Scribe.mode != LoadSaveMode.PostLoadInit || Current.ProgramState == ProgramState.Playing)
            {
                return;
            }

            List<string> saved = ScribeMetaHeaderUtility.loadedModIdsList;
            DefMap<WorkTypeDef, int> map = Priorities(__instance);
            if (saved == null || map == null)
            {
                return;
            }

            if (orderSource != saved)
            {
                orderSource = saved;
                oldOrder = WorkOrderMigration.OldOrder(saved);
            }

            if (oldOrder != null)
            {
                WorkOrderMigration.Remap(map, oldOrder);
            }
        }
    }
}
