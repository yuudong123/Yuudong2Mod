using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    // 바닐라 사격 대상 점수는 방금 쏘던 적에게 +40을 주고 거리는 최대 40점만 깎아서, 멀리 있는(보호막 안의) 적을 계속 쏘느라 바로 앞까지 온 적을 두고 본다.
    // 플레이어 쪽(정착민·포탑)이 고를 때는 가까이 온 적일수록 점수를 더 준다: CloseRange칸 안에서 한 칸 가까울 때마다 PerCell점.
    public static class CloseThreatFirstUtility
    {
        public const float CloseRange = 15f;
        public const float PerCell = 4f;

        public static float Bonus(IAttackTarget target, IAttackTargetSearcher searcher)
        {
            Thing me = searcher?.Thing;
            Thing them = target?.Thing;
            if (me == null || them == null || me.Faction != Faction.OfPlayer || !(them is Pawn) || me.Map != them.Map)
            {
                return 0f;
            }
            float distance = (them.Position - me.Position).LengthHorizontal;
            return distance < CloseRange ? (CloseRange - distance) * PerCell : 0f;
        }
    }

    [HarmonyPatchCategory(Features.CloseThreatFirst)]
    [HarmonyPatch(typeof(AttackTargetFinder), "GetShootingTargetScore")]
    internal static class AttackTargetFinder_GetShootingTargetScore_CloseThreat_Patch
    {
        private static void Postfix(IAttackTarget target, IAttackTargetSearcher searcher, ref float __result)
        {
            __result += CloseThreatFirstUtility.Bonus(target, searcher);
        }
    }
}
