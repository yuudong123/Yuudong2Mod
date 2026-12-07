using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Yuudong2Mod
{
    // 우주 맵에 중력선을 내릴 때 바닐라는 배 바닥이 우주(Space)가 아닌 지형 위에 한 칸 이상 겹쳐야 한다.
    // 이 기능은 배 칸이 단단한 지면과 상하좌우로 맞닿기만 해도 연결된 것으로 본다.
    // 나머지 칸별 검사(맵 밖, 지붕, 안개, 건물, 하부구조를 깔 수 있는지)는 바닐라 IsValidCell을 그대로 부른다.
    [HarmonyPatchCategory(Features.GravshipLandAdjacent)]
    [HarmonyPatch(typeof(Designator_MoveGravship), "ValidGravshipLocation")]
    internal static class Designator_MoveGravship_ValidGravshipLocation_Patch
    {
        private static readonly MethodInfo GetSizeRotAdjustedCell = AccessTools.Method(typeof(Designator_MoveGravship), "GetSizeRotAdjustedCell");

        private static readonly System.Func<IntVec3, Map, AcceptanceReport> IsValidCell =
            AccessTools.MethodDelegate<System.Func<IntVec3, Map, AcceptanceReport>>(AccessTools.Method(typeof(Designator_MoveGravship), "IsValidCell"));

        private static readonly HashSet<IntVec3> shipCells = new HashSet<IntVec3>();

        public static bool TouchesLand(IntVec3 root, IEnumerable<IntVec3> cells, Map map)
        {
            shipCells.Clear();
            foreach (IntVec3 cell in cells)
            {
                shipCells.Add(root + cell);
            }
            foreach (IntVec3 c in shipCells)
            {
                if (IsLand(c, map))
                {
                    return true;
                }
                for (int i = 0; i < 4; i++)
                {
                    IntVec3 n = c + GenAdj.CardinalDirections[i];
                    if (!shipCells.Contains(n) && IsLand(n, map))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        private static bool IsLand(IntVec3 c, Map map)
        {
            return c.InBounds(map) && c.GetTerrain(map) != TerrainDefOf.Space;
        }

        private static bool Prefix(Designator_MoveGravship __instance, IntVec3 loc, List<IntVec3> validCells, List<IntVec3> invalidCells, ref AcceptanceReport __result)
        {
            GravshipLandingMarker marker = __instance.marker;
            Map map = Find.CurrentMap;
            if (marker?.gravship == null || map == null || GetSizeRotAdjustedCell == null || IsValidCell == null)
            {
                return true;
            }

            IntVec3 adjusted = (IntVec3)GetSizeRotAdjustedCell.Invoke(__instance, new object[] { loc });
            IntVec3 root = PrefabUtility.GetRoot(adjusted, marker.gravship.Bounds.Size, marker.GravshipRotation);
            AcceptanceReport result = true;
            foreach (IntVec3 cell in marker.GravshipCells)
            {
                IntVec3 c = root + cell;
                AcceptanceReport report = IsValidCell(c, map);
                if (report.Accepted)
                {
                    validCells?.Add(c);
                    continue;
                }
                result = report;
                invalidCells?.Add(c);
                if (validCells == null && invalidCells == null)
                {
                    __result = report;
                    return false;
                }
            }

            if (!TouchesLand(root, marker.GravshipCells, map))
            {
                if (validCells != null)
                {
                    invalidCells?.AddRange(validCells);
                    validCells.Clear();
                }
                __result = "GravshipMustBeConnectedToLand".Translate();
                return false;
            }
            __result = result;
            return false;
        }
    }
}
