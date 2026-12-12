using HarmonyLib;
using RimWorld;
using Verse;

namespace Yuudong2Mod
{
    // Dragonian to Super Fast Healing Patch 포팅.
    // 상처 회복 유전자에 의해 덮여 있는 드래곤본 유전자를 불러올 때 다시 활성화한다.
    [HarmonyPatchCategory(Features.DragonianHealing)]
    [HarmonyPatch(typeof(Pawn_GeneTracker), nameof(Pawn_GeneTracker.ExposeData))]
    internal static class Pawn_GeneTracker_ExposeData_DragonianHealing_Patch
    {
        private static void Postfix(Pawn_GeneTracker __instance)
        {
            // 유전자 제한 해제 기능이 켜져 있으면 그쪽에서 두 경우를 함께 처리한다.
            if (!Yuudong2Mod.AppliedFeatures.Contains(Features.DragonianGenes))
                DragonianCompatibilityUtility.RestoreSuppressedGenes(__instance, true);
        }
    }
}
