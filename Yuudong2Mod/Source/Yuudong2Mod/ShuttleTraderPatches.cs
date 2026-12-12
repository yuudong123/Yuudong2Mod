using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace Yuudong2Mod
{
    // 화물선에 실린 물건도 상인의 상품이다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch(typeof(Pawn_TraderTracker), nameof(Pawn_TraderTracker.Goods), MethodType.Getter)]
    internal static class Pawn_TraderTracker_Goods_ShuttleTraders_Patch
    {
        private static void Postfix(Pawn_TraderTracker __instance, ref IEnumerable<Thing> __result)
        {
            // 거래하러 걸어가는 동안 매 틱 불리므로 복사하지 않고 이어 붙이기만 한다.
            if (ShuttleTraderUtility.PawnRef(__instance)?.GetLord()?.LordJob is LordJob_ShuttleTrade job)
            {
                __result = __result.Concat(job.Goods());
            }
        }
    }

    // 플레이어가 판 물건은 화물선에 싣는다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch(typeof(Pawn_TraderTracker), "AddThingToRandomInventory")]
    internal static class Pawn_TraderTracker_AddThingToRandomInventory_ShuttleTraders_Patch
    {
        private static bool Prefix(Pawn_TraderTracker __instance, Thing thing)
        {
            Pawn pawn = ShuttleTraderUtility.PawnRef(__instance);
            ThingOwner hold = pawn == null ? null : ShuttleTraderUtility.CargoHolds(pawn).FirstOrDefault();
            if (hold == null)
            {
                return true;
            }
            if (!hold.TryAdd(thing, true))
            {
                thing.Destroy();
            }
            return false;
        }
    }

    // 화물선에서 산 물건은 배(지나갈 수 없는 건물) 옆이 아니라 상인 옆에 내려놓는다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch(typeof(Pawn_TraderTracker), nameof(Pawn_TraderTracker.GiveSoldThingToPlayer))]
    internal static class Pawn_TraderTracker_GiveSoldThingToPlayer_ShuttleTraders_Patch
    {
        private static bool Prefix(Pawn_TraderTracker __instance, Thing toGive, int countToGive, Pawn playerNegotiator)
        {
            Pawn pawn = ShuttleTraderUtility.PawnRef(__instance);
            if (toGive is Pawn || pawn == null || !pawn.Spawned || !ShuttleTraderUtility.CargoHolds(pawn).Any(h => h.Contains(toGive)))
            {
                return true;
            }
            Thing thing = toGive.SplitOff(countToGive);
            thing.PreTraded(TradeAction.PlayerBuys, playerNegotiator, pawn);
            if (GenPlace.TryPlaceThing(thing, pawn.Position, pawn.Map, ThingPlaceMode.Near))
            {
                pawn.GetLord()?.extraForbiddenThings.Add(thing);
            }
            else
            {
                Log.Error("[Yuudong2Mod] 왕복선 상단: 산 물건 " + thing + "을(를) " + pawn.Position + " 근처에 놓지 못했습니다.");
                thing.Destroy();
            }
            return false;
        }
    }

    // 통신기 상단 요청이나 다른 곳에서 우주 정착지로 바닐라 상단을 부르면 왕복선 상단으로 바꿔 보낸다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch(typeof(IncidentWorker_TraderCaravanArrival), "TryExecuteWorker")]
    internal static class IncidentWorker_TraderCaravanArrival_TryExecuteWorker_ShuttleTraders_Patch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(IncidentWorker_TraderCaravanArrival __instance, IncidentParms parms, ref bool __result)
        {
            if (__instance.GetType() != typeof(IncidentWorker_TraderCaravanArrival) || !(parms.target is Map map) || !ShuttleTraderUtility.Applies(map))
            {
                return true;
            }
            // 다른 상단이 와 있거나 적이 있으면 한 시간 뒤로 미룬다(요청한 상단을 잃지 않게).
            if (!ShuttleTraderUtility.CanVisitNow(map))
            {
                Find.Storyteller.incidentQueue.Add(IncidentDefOf.TraderCaravanArrival, Find.TickManager.TicksGame + GenDate.TicksPerHour, parms);
                __result = true;
                return false;
            }
            __result = ShuttleTraderUtility.StartVisit(map, parms, out string report);
            if (Prefs.DevMode)
            {
                Log.Message("[Yuudong2Mod] " + report);
            }
            return false;
        }
    }

    // 통신기 상단 요청은 바깥 온도(-75도)를 보고 막는다. 우주 정착지에서는 왕복선으로 오므로 온도를 보지 않는다.
    // 군사 지원 요청도 같은 온도 검사로 막힌다. 지원군은 드롭 포드로 오므로 우주에서도 부를 수 있게 한다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch]
    internal static class FactionDialogMaker_RequestTraderOption_ShuttleTraders_Patch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(FactionDialogMaker), "RequestTraderOption");
            yield return AccessTools.Method(typeof(FactionDialogMaker), "RequestMilitaryAidOption");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            MethodInfo seasonal = AccessTools.PropertyGetter(typeof(MapTemperature), nameof(MapTemperature.SeasonalTemp));
            MethodInfo replacement = AccessTools.Method(typeof(ShuttleTraderUtility), nameof(ShuttleTraderUtility.SeasonalTempForRequest));
            bool done = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(seasonal))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    done = true;
                }
                yield return instruction;
            }
            if (!done)
            {
                Log.Error($"[Yuudong2Mod] 우주 정착지 방문: 통신기 요청(FactionDialogMaker.{original.Name})에서 온도 검사를 찾지 못했습니다. 우주 정착지에서는 이 요청을 할 수 없습니다.");
            }
        }
    }
}
