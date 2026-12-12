using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Yuudong2Mod
{
    // 전쟁 군대가 내 정착지를 습격한 만큼 스토리텔러가 고른 적 습격을 건너뛴다. 퀘스트 습격은 건드리지 않는다.
    [HarmonyPatchCategory(Features.FactionWar)]
    [HarmonyPatch(typeof(Storyteller), nameof(Storyteller.TryFire))]
    internal static class Storyteller_TryFire_FactionWar_Patch
    {
        private static bool Prefix(FiringIncident fi, ref bool __result)
        {
            if (fi?.def != IncidentDefOf.RaidEnemy || fi.source == null || fi.sourceQuestPart != null)
            {
                return true;
            }
            WorldComponent_FactionWar comp = FactionWarUtility.Comp;
            if (comp == null || !comp.TryConsumeRaidCredit())
            {
                return true;
            }
            __result = false;
            return false;
        }
    }

    // 동맹이 합세한 정착지는 함락되면 파괴되지 않고 그 동맹 것이 된다(WorldComponent_FactionWar.TryAllyCapture).
    // 정착지 점령 선택 기능이 켜져 있으면 자동으로 넘기지 않고 파괴 편지에서 고르게 한다. 이미 동맹 것이 된 정착지를 바닐라 판정에서 지키는 일은 그대로 한다.
    [HarmonyPatchCategory(Features.FactionWar)]
    [HarmonyPatch(typeof(SettlementDefeatUtility), nameof(SettlementDefeatUtility.CheckDefeated))]
    internal static class SettlementDefeatUtility_CheckDefeated_FactionWar_Patch
    {
        private static bool Prefix(Settlement factionBase)
        {
            WorldComponent_FactionWar comp = FactionWarUtility.Comp;
            return comp == null || !comp.TryAllyCapture(factionBase, !Yuudong2Mod.AppliedFeatures.Contains(Features.SettlementConquest));
        }
    }

    // 세계 생성 화면의 세력 수 제한(12)을 푼다. 제한은 "세력 추가" 버튼의 검사 함수 안에 숫자로 박혀 있다.
    [HarmonyPatchCategory(Features.NoFactionLimit)]
    [HarmonyPatch]
    internal static class WorldFactionsUIUtility_NoFactionLimit_Patch
    {
        private const int VanillaLimit = 12;

        private const int NewLimit = 9999;

        private static IEnumerable<MethodBase> TargetMethods()
        {
            List<MethodBase> found = new List<MethodBase>();
            List<System.Type> types = new List<System.Type> { typeof(WorldFactionsUIUtility) };
            types.AddRange(typeof(WorldFactionsUIUtility).GetNestedTypes(AccessTools.all));
            foreach (System.Type type in types)
            {
                foreach (MethodInfo method in AccessTools.GetDeclaredMethods(type))
                {
                    if (method.Name.Contains("CanAddFaction"))
                    {
                        found.Add(method);
                    }
                }
            }
            if (found.Count == 0)
            {
                Log.Error("[Yuudong2Mod] NoFactionLimit: could not find the faction count check in WorldFactionsUIUtility. The game code changed; update the patch target.");
            }
            return found;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            int replaced = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if ((instruction.opcode == OpCodes.Ldc_I4_S && instruction.operand is sbyte small && small == VanillaLimit)
                    || (instruction.opcode == OpCodes.Ldc_I4 && instruction.operand is int big && big == VanillaLimit))
                {
                    instruction.opcode = OpCodes.Ldc_I4;
                    instruction.operand = NewLimit;
                    replaced++;
                }
                yield return instruction;
            }
            if (replaced == 0)
            {
                Log.Error("[Yuudong2Mod] NoFactionLimit: the faction limit constant 12 was not found in the faction count check. The game code changed; update the patch.");
            }
        }
    }
}
