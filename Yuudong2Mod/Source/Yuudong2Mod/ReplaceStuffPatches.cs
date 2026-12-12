using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(Frame), nameof(Frame.CompleteConstruction))]
    internal static class Frame_CompleteConstruction_ReplaceStuff_Patch
    {
        private static bool Prefix(Frame __instance, Pawn worker)
        {
            if (!(__instance is ReplaceFrame frame))
            {
                return true;
            }

            frame.CompleteReplace(worker);
            return false;
        }
    }

    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(Frame), nameof(Frame.FailConstruction))]
    internal static class Frame_FailConstruction_ReplaceStuff_Patch
    {
        private static bool Prefix(Frame __instance, Pawn worker)
        {
            if (!(__instance is ReplaceFrame frame))
            {
                return true;
            }

            frame.FailReplace(worker);
            return false;
        }
    }

    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(Frame), nameof(Frame.TotalMaterialCost))]
    internal static class Frame_TotalMaterialCost_ReplaceStuff_Patch
    {
        private static bool Prefix(Frame __instance, ref List<ThingDefCountClass> __result)
        {
            if (!(__instance is ReplaceFrame frame))
            {
                return true;
            }

            __result = ReplaceStuffUtility.MaterialCost(frame);
            return false;
        }
    }

    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(Frame), nameof(Frame.WorkToBuild), MethodType.Getter)]
    internal static class Frame_WorkToBuild_ReplaceStuff_Patch
    {
        private static bool Prefix(Frame __instance, ref float __result)
        {
            if (!(__instance is ReplaceFrame frame))
            {
                return true;
            }

            __result = frame.TotalWork;
            return false;
        }
    }

    // 교체 프레임을 놓아도 기존 건물을 지우지 않는다.
    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.SpawningWipes))]
    internal static class GenSpawn_SpawningWipes_ReplaceStuff_Patch
    {
        private static bool Prefix(BuildableDef newEntDef, BuildableDef oldEntDef, ref bool __result)
        {
            if (!ReplaceStuffUtility.IsReplaceFrameDef(newEntDef) && !ReplaceStuffUtility.IsReplaceFrameDef(oldEntDef))
            {
                return true;
            }

            __result = false;
            return false;
        }
    }

    // 맵을 불러올 때 건물은 SpawnBuildingAsPossible로 놓이는데, 교체 프레임과 대상 건물이 같은 칸에 있으면
    // 먼저 놓인 쪽 때문에 다른 쪽이 환불(파괴)될 수 있다. 둘 다 판정 없이 그 자리에 놓는다.
    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(GenSpawn), nameof(GenSpawn.SpawnBuildingAsPossible))]
    internal static class GenSpawn_SpawnBuildingAsPossible_ReplaceStuff_Patch
    {
        private static bool Prefix(Building building, Map map, bool respawningAfterLoad)
        {
            if (!(building is ReplaceFrame) && !ReplaceStuffUtility.IsReplaceTarget(building))
            {
                return true;
            }

            ReplaceStuffUtility.SpawnWithoutWipe(building, building.Position, map, building.Rotation, respawningAfterLoad);
            return false;
        }
    }

    // 수정: 교체 중인 건물은 해체할 수 없다. 1.7의 "막는 건물 해체" 작업(DeconstructForBlueprint)과
    // 건설 작업의 막는 물체 처리, 해체 지정이 모두 이 판정을 거친다.
    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(Building), nameof(Building.DeconstructibleBy))]
    internal static class Building_DeconstructibleBy_ReplaceStuff_Patch
    {
        private static void Postfix(Building __instance, ref AcceptanceReport __result)
        {
            if (__result.Accepted && ReplaceStuffUtility.HasReplaceFrame(__instance))
            {
                __result = "Yuudong2.Replace.BeingReplaced".Translate();
            }
        }
    }

    // 원본 Replace Stuff와 같이 교체 프레임에는 붙은 건물이 없다고 본다. 벽을 교체할 때 프레임이 사라지면서 벽등이 부서지지 않게 한다.
    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.GetAttachedBuildings))]
    internal static class GenConstruct_GetAttachedBuildings_ReplaceStuff_Patch
    {
        private static bool Prefix(Thing thing, ref List<Thing> __result)
        {
            if (!(thing is ReplaceFrame))
            {
                return true;
            }

            __result = new List<Thing>();
            return false;
        }
    }

    // 기존 건물이 교체 작업을 막지 않는다.
    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.BlocksConstruction))]
    internal static class GenConstruct_BlocksConstruction_ReplaceStuff_Patch
    {
        private static void Postfix(Thing constructible, ref bool __result)
        {
            if (__result && constructible is ReplaceFrame)
            {
                __result = false;
            }
        }
    }

    // 교체 프레임이 부서져도 그 자리에 새 건물 청사진을 만들지 않는다.
    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(ThingUtility), nameof(ThingUtility.CheckAutoRebuildOnDestroyed))]
    internal static class ThingUtility_CheckAutoRebuildOnDestroyed_ReplaceStuff_Patch
    {
        private static bool Prefix(Thing thing, ref Blueprint_Build __result)
        {
            if (!(thing is ReplaceFrame))
            {
                return true;
            }

            __result = null;
            return false;
        }
    }

    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(Building_WorkTable), nameof(Building_WorkTable.UsableForBillsAfterFueling))]
    internal static class Building_WorkTable_UsableForBillsAfterFueling_ReplaceStuff_Patch
    {
        private static void Postfix(Building_WorkTable __instance, ref bool __result)
        {
            if (__result && ReplaceStuffUtility.IsBeingReplaced(__instance))
            {
                __result = false;
                JobFailReason.Is("Yuudong2.Replace.BeingReplaced".Translate());
            }
        }
    }

    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(Building_TurretGun), nameof(Building_TurretGun.TryStartShootSomething))]
    internal static class Building_TurretGun_TryStartShootSomething_ReplaceStuff_Patch
    {
        private static bool Prefix(Building_TurretGun __instance)
        {
            return !ReplaceStuffUtility.IsBeingReplaced(__instance);
        }
    }

    // ---------- 같은 건물을 다른 재질로 지으면 해체 없이 재질 교체로 바꾼다 ----------

    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(GenConstruct), nameof(GenConstruct.CanPlaceBlueprintAt_NewTemp))]
    internal static class GenConstruct_CanPlaceBlueprintAt_ReplaceStuff_Patch
    {
        private static string identicalThing;
        private static string identicalBlueprint;

        private static void Postfix(ref AcceptanceReport __result, BuildableDef entDef, IntVec3 center, Rot4 rot, Map map, ThingDef stuffDef)
        {
            if (__result.Accepted || stuffDef == null || !entDef.MadeFromStuff || !(entDef is ThingDef))
            {
                return;
            }

            identicalThing = identicalThing ?? "IdenticalThingExists".Translate();
            identicalBlueprint = identicalBlueprint ?? "IdenticalBlueprintExists".Translate();
            if (__result.Reason != identicalThing && __result.Reason != identicalBlueprint)
            {
                return;
            }

            if (ReplaceStuffUtility.FindReplaceable(center, map, stuffDef, entDef, rot) != null)
            {
                __result = AcceptanceReport.WasAccepted;
            }
        }
    }

    [HarmonyPatchCategory(Features.ReplaceStuff)]
    [HarmonyPatch(typeof(Designator_Build), nameof(Designator_Build.DesignateSingleCell))]
    internal static class Designator_Build_DesignateSingleCell_ReplaceStuff_Patch
    {
        private static bool Prefix(Designator_Build __instance, IntVec3 c, BuildableDef ___entDef, ref Rot4 ___placingRot)
        {
            return !(___entDef is ThingDef def && def.MadeFromStuff
                && ReplaceStuffUtility.TryReplaceAt(def, __instance.StuffDef, c, __instance.Map, ___placingRot));
        }
    }
}
