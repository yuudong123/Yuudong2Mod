using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Yuudong2Mod
{
    // 출신 정착지 맵을 떠나 있는 정착민 목록. "장착 중인 것 포함" 세기(InstalledPartsCount)가 퀘스트로 빌려준 정착민처럼
    // 월드 폰 목록에 있는 정착민까지 세려고 쓴다. 원래 Better Workbench Management에 있던 것을 옮겼다.
    // 폰이 정착지 맵에서 빠질 때 그 맵을 기억하고, 정착지 맵에 다시 들어오면 지운다. 저장 이름(OriginMap)은 그대로라 기존 세이브를 이어받는다.
    public class CompPawnOriginalMap : ThingComp
    {
        public Map OriginMap;

        public void SetOriginMap(Map map)
        {
            OriginMap = map;
            AwayPawnRegistry.Update(parent as Pawn, map);
        }

        public override void PostExposeData()
        {
            base.PostExposeData();
            // 불러오는 중에는 세력 참조가 아직 이어지지 않으니 저장할 때만 조건을 본다.
            if (Scribe.mode != LoadSaveMode.Saving || (OriginMap != null && parent.Faction != null && parent.Faction.IsPlayer))
            {
                Scribe_References.Look(ref OriginMap, "OriginMap");
            }

            if (Scribe.mode == LoadSaveMode.PostLoadInit && OriginMap != null)
            {
                AwayPawnRegistry.Update(parent as Pawn, OriginMap);
            }
        }
    }

    public static class AwayPawnRegistry
    {
        private sealed class Registry
        {
            public readonly HashSet<Pawn> pawns = new();
            public readonly List<Pawn> result = new();
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Game, Registry> registries = new();
        private static Registry ForCurrentGame => registries.GetValue(Current.Game, _ => new Registry());

        public static Map OriginMapOf(Pawn pawn)
        {
            return pawn.GetComp<CompPawnOriginalMap>()?.OriginMap;
        }

        // 모든 폰 Def에 컴프를 붙인다. XML로 BasePawn에만 붙이면 BasePawn을 상속하지 않는 종족이 빠진다.
        public static void AddComps()
        {
            foreach (ThingDef def in DefDatabase<ThingDef>.AllDefsListForReading)
            {
                if (def.race == null || def.thingClass == null || !typeof(Pawn).IsAssignableFrom(def.thingClass))
                {
                    continue;
                }

                def.comps ??= new List<CompProperties>();
                if (!def.comps.Any(c => c.compClass == typeof(CompPawnOriginalMap)))
                {
                    def.comps.Add(new CompProperties(typeof(CompPawnOriginalMap)));
                }
            }
        }

        public static void Update(Pawn pawn, Map originMap)
        {
            if (pawn == null)
            {
                return;
            }

            var pawns = ForCurrentGame.pawns;
            if (originMap != null)
            {
                pawns.Add(pawn);
            }
            else
            {
                pawns.Remove(pawn);
            }
        }

        public static List<Pawn> PawnsAwayFrom(Map map)
        {
            Registry registry = ForCurrentGame;
            var pawns = registry.pawns;
            var result = registry.result;
            pawns.RemoveWhere(p => p.Discarded || OriginMapOf(p) == null);
            result.Clear();
            foreach (Pawn pawn in pawns)
            {
                if (pawn.Dead || pawn.Faction != Faction.OfPlayer || OriginMapOf(pawn) != map)
                {
                    continue;
                }

                // 이미 돌아와 그 맵에 서 있는 폰은 바닐라 계산에 들어간다.
                if (pawn.Spawned && pawn.Map == map)
                {
                    continue;
                }

                result.Add(pawn);
            }

            return result;
        }
    }

    [HarmonyPatchCategory(Features.InstalledPartsCount)]
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.DeSpawn))]
    internal static class Pawn_DeSpawn_AwayPawns_Patch
    {
        private static void Prefix(Pawn __instance)
        {
            if (__instance.Map != null && __instance.Map.IsPlayerHome && __instance.Faction != null && __instance.Faction.IsPlayer)
            {
                __instance.GetComp<CompPawnOriginalMap>()?.SetOriginMap(__instance.Map);
            }
        }
    }

    [HarmonyPatchCategory(Features.InstalledPartsCount)]
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.SpawnSetup))]
    internal static class Pawn_SpawnSetup_AwayPawns_Patch
    {
        private static void Postfix(Pawn __instance, Map map)
        {
            CompPawnOriginalMap comp = __instance.GetComp<CompPawnOriginalMap>();
            if (comp?.OriginMap != null && map.IsPlayerHome)
            {
                comp.SetOriginMap(null);
            }
        }
    }
}
