using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    // 여러 명을 선택하면 버튼 하나로 합쳐지고, 고른 설정이 선택한 모두에게 적용된다.
    public class Command_WeaponPair : Command
    {
        public List<Pawn> pawns = new List<Pawn>();

        private bool Mixed => pawns.Count > 1 && pawns.Any(p => WeaponPairUtility.ModeOf(p) != WeaponPairUtility.ModeOf(pawns[0]));

        public override string Label => Mixed
            ? "Yuudong2.WeaponPair.Command".Translate("Yuudong2.WeaponPair.Mode.Mixed".Translate()).ToString()
            : base.Label;

        public override string Desc => pawns.Count > 1 ? "Yuudong2.WeaponPair.CommandDescMany".Translate(pawns.Count).ToString() : base.Desc;

        public override bool GroupsWith(Gizmo other)
        {
            return other is Command_WeaponPair;
        }

        public override void MergeWith(Gizmo other)
        {
            if (other is Command_WeaponPair command)
            {
                foreach (Pawn pawn in command.pawns)
                {
                    if (!pawns.Contains(pawn))
                    {
                        pawns.Add(pawn);
                    }
                }
            }
        }

        public override void ProcessInput(Event ev)
        {
            base.ProcessInput(ev);
            List<Pawn> targets = new List<Pawn>(pawns);
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            foreach (WeaponPairMode choice in Enum.GetValues(typeof(WeaponPairMode)))
            {
                WeaponPairMode chosen = choice;
                options.Add(new FloatMenuOption(WeaponPairUtility.ModeLabel(chosen), () =>
                {
                    foreach (Pawn pawn in targets)
                    {
                        if (pawn.Spawned && !pawn.Dead)
                        {
                            WeaponPairUtility.SetMode(pawn, chosen);
                        }
                    }
                }));
            }

            Find.WindowStack.Add(new FloatMenu(options));
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(Pawn_MeleeVerbs), nameof(Pawn_MeleeVerbs.TryMeleeAttack))]
    internal static class Pawn_MeleeVerbs_TryMeleeAttack_WeaponPair_Patch
    {
        // 공격 수단을 지정해서 부른 경우(말다툼 주먹질 등)는 건드리지 않는다.
        private static void Prefix(Pawn ___pawn, Verb verbToUse)
        {
            if (verbToUse == null && !___pawn.stances.FullBodyBusy)
            {
                WeaponPairUtility.DrawMelee(___pawn);
            }
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.TryGetAttackVerb))]
    internal static class Pawn_TryGetAttackVerb_WeaponPair_Patch
    {
        private static void Prefix(Pawn __instance, Thing target)
        {
            WeaponPairUtility.DrawRanged(__instance, target);
        }
    }

    // 소집되어 서 있는 동안: 붙은 적이 없으면 다시 원거리 무기를 들어 자동 사격을 한다.
    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(JobDriver_Wait), "CheckForAutoAttack")]
    internal static class JobDriver_Wait_CheckForAutoAttack_WeaponPair_Patch
    {
        private static void Prefix(JobDriver_Wait __instance)
        {
            WeaponPairUtility.DrawRanged(__instance.pawn, null);
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(WorkGiver_HunterHunt), nameof(WorkGiver_HunterHunt.HasHuntingWeapon))]
    internal static class WorkGiver_HunterHunt_HasHuntingWeapon_WeaponPair_Patch
    {
        private static void Prefix(Pawn p)
        {
            WeaponPairUtility.DrawRanged(p, null);
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.MakeRoomFor), new[] { typeof(ThingWithComps), typeof(ThingWithComps) }, new[] { ArgumentType.Normal, ArgumentType.Out })]
    internal static class Pawn_EquipmentTracker_MakeRoomFor_WeaponPair_Patch
    {
        private static bool Prefix(Pawn_EquipmentTracker __instance, ThingWithComps eq, ref ThingWithComps dropped)
        {
            if (!WeaponPairUtility.StowInsteadOfDrop(__instance.pawn, eq))
            {
                return true;
            }

            dropped = null;
            return false;
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(Pawn_InventoryTracker), nameof(Pawn_InventoryTracker.FirstUnloadableThing), MethodType.Getter)]
    internal static class Pawn_InventoryTracker_FirstUnloadableThing_WeaponPair_Patch
    {
        private static void Postfix(Pawn_InventoryTracker __instance, ref ThingCount __result)
        {
            WeaponPairUtility.SkipSidearm(__instance, ref __result);
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    internal static class Pawn_GetGizmos_WeaponPair_Patch
    {
        private static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> values, Pawn __instance)
        {
            foreach (Gizmo gizmo in values)
            {
                yield return gizmo;
            }

            if (__instance.IsColonistPlayerControlled && __instance.inventory != null && __instance.inventory.innerContainer.Count > 0 && WeaponPairUtility.Eligible(__instance))
            {
                foreach (Gizmo gizmo in WeaponPairUtility.Gizmos(__instance))
                {
                    yield return gizmo;
                }
            }
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(ITab_Pawn_Gear), "FillTab")]
    internal static class ITab_Pawn_Gear_FillTab_WeaponPair_Patch
    {
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            MethodInfo equipmentList = AccessTools.PropertyGetter(typeof(Pawn_EquipmentTracker), nameof(Pawn_EquipmentTracker.AllEquipmentListForReading));
            FieldInfo inventoryList = AccessTools.Field(typeof(Pawn_InventoryTracker), nameof(Pawn_InventoryTracker.innerContainer));
            bool equipmentDone = false;
            bool inventoryDone = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(equipmentList))
                {
                    instruction.opcode = System.Reflection.Emit.OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(WeaponPairUtility), nameof(WeaponPairUtility.EquipmentForGearTab));
                    equipmentDone = true;
                }
                else if (instruction.LoadsField(inventoryList))
                {
                    instruction.opcode = System.Reflection.Emit.OpCodes.Call;
                    instruction.operand = AccessTools.Method(typeof(WeaponPairUtility), nameof(WeaponPairUtility.InventoryForGearTab));
                    inventoryDone = true;
                }

                yield return instruction;
            }

            if (!equipmentDone || !inventoryDone)
            {
                Log.Error("[Yuudong2Mod] 무기 2개 착용: 장비 탭(ITab_Pawn_Gear.FillTab)에서 장비 목록이나 소지품 목록을 읽는 곳을 찾지 못해 보조 무기를 장비 칸에 보여 주지 못합니다. FillTab이 바뀌었는지 확인하세요.");
            }
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(JobGiver_OptimizeApparel), "TryGiveJob")]
    internal static class JobGiver_OptimizeApparel_TryGiveJob_WeaponPair_Patch
    {
        private static void Postfix(Pawn pawn, ref Job __result)
        {
            if (__result == null)
            {
                __result = WeaponPairUtility.AutoArmJob(pawn);
            }
        }
    }

    [HarmonyPatchCategory(Features.WeaponPair)]
    [HarmonyPatch(typeof(ITab_Pawn_Gear), "InterfaceDrop")]
    internal static class ITab_Pawn_Gear_InterfaceDrop_WeaponPair_Patch
    {
        private static void Prefix(Thing t)
        {
            Thing holder = t?.ParentHolder is Pawn_InventoryTracker inventory ? inventory.pawn : null;
            GameComponent_WeaponPair tracker = GameComponent_WeaponPair.Instance;
            if (holder is Pawn pawn && tracker != null && tracker.IsSidearmOf(pawn, t))
            {
                tracker.StopAutoSidearm(pawn);
            }
        }
    }

    // NewRatkinPlus의 방패(잡는 방식 제한이 붙은 옷)는 정해진 무기 말고는 함께 들 수 없게 막는다. 어떤 무기든 허용한다.
    [HarmonyPatchCategory(Features.RatkinShieldAnyWeapon)]
    [HarmonyPatch]
    internal static class RatkinGripTypeFilter_TryIsWeaponAllowed_Patch
    {
        private static MethodBase target;

        private static bool Prepare()
        {
            Type type = AccessTools.TypeByName("NewRatkin.CompGripTypeFilter");
            target = type == null ? null : AccessTools.Method(type, "TryIsWeaponAllowed");
            return target != null;
        }

        private static MethodBase TargetMethod()
        {
            return target;
        }

        private static bool Prefix(ref bool __result, ref string reason)
        {
            __result = true;
            reason = null;
            return false;
        }
    }
}
