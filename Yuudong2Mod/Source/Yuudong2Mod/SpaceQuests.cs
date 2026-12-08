using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace Yuudong2Mod
{
    // 우주 정착지에서도 퀘스트를 받고 보상을 받는다.
    // 바닐라는 우주에서 받아도 된다고(everAcceptableInSpace) 표시하지 않은 퀘스트에 "우주가 아닌 곳에서만 수락" 조건을 붙인다.
    // 정착지가 모두 우주에 있으면 퀘스트가 떠도 수락 버튼이 막힌다.
    // 보상 드롭 포드, 합류·피난민 같은 정착민 도착도 내릴 맵을 다시 고를 때 우주 맵을 "이 퀘스트에 맞지 않는 맵"으로 보고 건너뛴다.
    // 그래서 지상에서 받고 우주에서 끝낸 퀘스트는 보상이 아무 말 없이 사라진다.
    // 이 기능은 세 가지를 바꾼다.
    // 1. 수락 조건이 우주 때문에 막히면 받아 준다.
    // 2. 보상과 도착을 내릴 맵이 우주 정착지면 그대로 쓰고, 원래 맵이 없어졌으면 우주 정착지도 고른다.
    // 3. 우주 맵에 걸어 들어오는 도착(피난민·합류자·손님 등)은 수송 포드로 바꾼다.
    // 퀘스트가 새로 생기는 조건(어느 퀘스트가 우주 정착지에 뜨는지)은 바꾸지 않는다.
    public static class SpaceQuestUtility
    {
        public static bool InSpace(Map map)
        {
            return map != null && map.Tile.Valid && map.Tile.LayerDef.isSpace;
        }

        public static bool IsPlayerSpaceMap(Map map)
        {
            return InSpace(map) && (map.IsPlayerHome || GravshipUtility.GetPlayerGravEngine_NewTemp(map) != null);
        }

        public static MapParent AnyPlayerSpaceMapParent()
        {
            foreach (Map map in Find.Maps)
            {
                if (map.IsPlayerHome && InSpace(map))
                {
                    return map.Parent;
                }
            }
            foreach (Map map in Find.Maps)
            {
                if (IsPlayerSpaceMap(map))
                {
                    return map.Parent;
                }
            }
            return null;
        }

        // 우주 맵에는 걸어 들어올 수 없다. 걸어오는 방식(또는 지정 없음)이면 수송 포드로 바꾼다.
        public static PawnsArrivalModeDef SpaceArrivalMode(PawnsArrivalModeDef mode, Map map)
        {
            if (!InSpace(map) || (mode != null && !mode.walkIn && mode.Worker.CanUseOnMap(map)))
            {
                return mode;
            }
            PawnsArrivalModeDef drop = PawnsArrivalModeDefOf.EdgeDrop;
            if (drop != null && drop.Worker.CanUseOnMap(map))
            {
                return drop;
            }
            foreach (PawnsArrivalModeDef def in DefDatabase<PawnsArrivalModeDef>.AllDefsListForReading)
            {
                if (!def.walkIn && def.defName.Contains("Drop") && def.Worker.CanUseOnMap(map))
                {
                    return def;
                }
            }
            return mode;
        }
    }

    // 우주 정착지 맵도 이 퀘스트에 맞는 맵으로 본다(보상·도착이 그 맵으로 온다).
    [HarmonyPatchCategory(Features.SpaceQuests)]
    [HarmonyPatch(typeof(QuestScriptDef), nameof(QuestScriptDef.IsParentSuitableForQuest))]
    internal static class QuestScriptDef_IsParentSuitableForQuest_SpaceQuests_Patch
    {
        private static void Postfix(MapParent mapParent, ref bool __result)
        {
            if (!__result && mapParent != null && mapParent.HasMap && SpaceQuestUtility.IsPlayerSpaceMap(mapParent.Map))
            {
                __result = true;
            }
        }
    }

    // 원래 맵이 없어져 다른 맵을 고를 때 바닐라가 못 찾으면 우주 정착지를 고른다.
    [HarmonyPatchCategory(Features.SpaceQuests)]
    [HarmonyPatch(typeof(QuestScriptDef), nameof(QuestScriptDef.TryFindNewSuitableMapParentForRetarget))]
    internal static class QuestScriptDef_TryFindNewSuitableMapParentForRetarget_SpaceQuests_Patch
    {
        private static void Postfix(ref MapParent __result)
        {
            if (__result == null)
            {
                __result = SpaceQuestUtility.AnyPlayerSpaceMapParent();
            }
        }
    }

    // "우주가 아닌 곳에서만 수락"이나 층 제한 조건이 우주 정착지 때문에 막히면 받아 준다. 지상 맵 때문에 막힌 경우(궤도 전용 퀘스트를 지상에서)는 그대로 둔다.
    [HarmonyPatchCategory(Features.SpaceQuests)]
    [HarmonyPatch(typeof(QuestPart_RequirementsToAcceptPlanetLayer), nameof(QuestPart_RequirementsToAcceptPlanetLayer.CanAccept))]
    internal static class QuestPart_RequirementsToAcceptPlanetLayer_CanAccept_SpaceQuests_Patch
    {
        private static void Postfix(QuestPart_RequirementsToAcceptPlanetLayer __instance, ref AcceptanceReport __result)
        {
            if (__result.Accepted)
            {
                return;
            }
            Map target = __instance.TargetMap;
            if (target == null ? SpaceQuestUtility.AnyPlayerSpaceMapParent() != null : SpaceQuestUtility.InSpace(target))
            {
                __result = true;
            }
        }
    }

    // 정착민 도착: 내릴 맵이 우주면 수송 포드로 온다.
    [HarmonyPatchCategory(Features.SpaceQuests)]
    [HarmonyPatch(typeof(QuestPart_PawnsArrive), nameof(QuestPart_PawnsArrive.Notify_QuestSignalReceived))]
    internal static class QuestPart_PawnsArrive_Notify_QuestSignalReceived_SpaceQuests_Patch
    {
        private static void Prefix(QuestPart_PawnsArrive __instance, Signal signal)
        {
            if (signal.tag != __instance.inSignal)
            {
                return;
            }
            Map map = __instance.mapParent != null && __instance.mapParent.HasMap && __instance.quest.IsParentSuitableForQuest(__instance.mapParent)
                ? __instance.mapParent.Map
                : __instance.quest.TryFindNewSuitableMapParentForRetarget()?.Map;
            __instance.arrivalMode = SpaceQuestUtility.SpaceArrivalMode(__instance.arrivalMode, map);
        }
    }
}
