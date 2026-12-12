using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Yuudong2Mod
{
    // 우주 정착지 습격.
    // - 오디세이 바닐라는 궤도 레이어에 도착 허용 목록에 있는 세력(기계족, 제국, 상인 길드, 약탈자)만 오게 한다.
    //   여기서는 다른 적대 사람 세력도 궤도에 습격할 수 있게 한다. 도착 방식은 바닐라가 고르므로 드롭 포드를 쓸 수 있는 세력(산업 이상)만 실제로 온다.
    //   우주에서는 바깥 기온이 의미 없으므로 세력의 도착 기온 조건도 보지 않는다.
    // - 우주에서는 공병, 벽 부수기, 포위 전략을 쓰지 않는다. 드롭 포드나 중력선으로 내려 바로 공격한다.
    public static class SpaceRaidsUtility
    {
        public static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.SpaceRaids);

        public static bool InSpace(Map map) => map != null && map.Tile.Valid && map.Tile.LayerDef.isSpace;

        // 바닐라 허용 목록 때문에만 막히는 세력인지.
        public static bool OpensFor(Faction f, Map map)
        {
            if (!Active || f == null || map == null || !map.Tile.Valid || !f.def.humanlikeFaction || f.IsPlayer)
            {
                return false;
            }
            PlanetLayerDef layer = map.Tile.LayerDef;
            return layer.onlyAllowWhitelistedArrivals && (f.def.arrivalLayerWhitelist == null || !f.def.arrivalLayerWhitelist.Contains(layer))
                && (f.def.arrivalLayerBlacklist == null || !f.def.arrivalLayerBlacklist.Contains(layer));
        }

        public static bool DigsIn(RaidStrategyWorker worker) =>
            worker is RaidStrategyWorker_ImmediateAttackSappers || worker is RaidStrategyWorker_ImmediateAttackBreaching || worker is RaidStrategyWorker_Siege;
    }

    [HarmonyPatchCategory(Features.SpaceRaids)]
    [HarmonyPatch(typeof(IncidentWorker_RaidEnemy), nameof(IncidentWorker_RaidEnemy.FactionCanBeGroupSource))]
    internal static class IncidentWorker_RaidEnemy_FactionCanBeGroupSource_SpaceRaids_Patch
    {
        // 판정하는 동안만 궤도를 세력의 도착 허용 목록에 넣는다.
        private static void Prefix(Faction f, IncidentParms parms, ref bool desperate, out (FactionDef def, List<PlanetLayerDef> previous)? __state)
        {
            __state = null;
            Map map = parms?.target as Map;
            if (!SpaceRaidsUtility.OpensFor(f, map))
            {
                return;
            }
            FactionDef def = f.def;
            __state = (def, def.arrivalLayerWhitelist);
            def.arrivalLayerWhitelist = new List<PlanetLayerDef>(def.arrivalLayerWhitelist ?? new List<PlanetLayerDef>()) { map.Tile.LayerDef };
            desperate = true;
        }

        private static void Finalizer((FactionDef def, List<PlanetLayerDef> previous)? __state)
        {
            if (__state.HasValue)
            {
                __state.Value.def.arrivalLayerWhitelist = __state.Value.previous;
            }
        }
    }

    [HarmonyPatchCategory(Features.SpaceRaids)]
    [HarmonyPatch]
    internal static class RaidStrategyWorker_CanUseWith_SpaceRaids_Patch
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(RaidStrategyWorker), nameof(RaidStrategyWorker.CanUseWith));
            yield return AccessTools.DeclaredMethod(typeof(RaidStrategyWorker_WithRequiredPawnKinds), nameof(RaidStrategyWorker.CanUseWith));
            yield return AccessTools.DeclaredMethod(typeof(RaidStrategyWorker_Siege), nameof(RaidStrategyWorker.CanUseWith));
        }

        private static void Postfix(RaidStrategyWorker __instance, IncidentParms parms, ref bool __result)
        {
            if (__result && SpaceRaidsUtility.Active && SpaceRaidsUtility.DigsIn(__instance) && SpaceRaidsUtility.InSpace(parms?.target as Map))
            {
                __result = false;
            }
        }
    }
}
