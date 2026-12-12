using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod.OrderTools
{
    // 소집 사냥: 소집된 정착민이 온순한 야생 동물을 알아서 쏜다. 소집을 풀면 꺼진다.
    public class Command_PartyHunt : Command_Toggle
    {
        public Command_PartyHunt(Pawn pawn)
        {
            GameComponent_OrderTools settings = GameComponent_OrderTools.Instance;
            icon = OrderToolsUtility.Icon("partyHunt");
            defaultLabel = "Yuudong2.OrderTools.PartyHunt".Translate();
            defaultDesc = "Yuudong2.OrderTools.PartyHunt.Desc".Translate();
            isActive = () => settings.IsPartyHunting(pawn);
            toggleAction = () => settings.SetPartyHunting(pawn, !settings.IsPartyHunting(pawn));
            if (pawn.WorkTagIsDisabled(WorkTags.Violent))
            {
                Disable("IsIncapableOfViolenceShort".Translate().CapitalizeFirst());
            }
        }

        public override IEnumerable<FloatMenuOption> RightClickFloatMenuOptions
        {
            get
            {
                GameComponent_OrderTools settings = GameComponent_OrderTools.Instance;
                yield return OrderToolsUtility.Checkmark("Yuudong2.OrderTools.PartyHunt.FinishOff".Translate(), () => settings.huntFinishOff, v => settings.huntFinishOff = v);
                yield return OrderToolsUtility.Checkmark("Yuudong2.OrderTools.PartyHunt.DesignatedOnly".Translate(), () => settings.huntDesignatedOnly, v => settings.huntDesignatedOnly = v);
                yield return OrderToolsUtility.Checkmark("Yuudong2.OrderTools.PartyHunt.Unforbid".Translate(), () => settings.huntUnforbid, v => settings.huntUnforbid = v);
            }
        }
    }

    public static class PartyHuntUtility
    {
        private const float PartyRange = 20f;

        private static readonly AccessTools.FieldRef<Pawn_DraftController, AutoUndrafter> AutoUndrafterField = AccessTools.FieldRefAccess<Pawn_DraftController, AutoUndrafter>("autoUndrafter");

        private static bool CanFinish(Pawn pawn)
        {
            return !pawn.WorkTagIsDisabled(WorkTags.ManualDumb);
        }

        public static void Tick(JobDriver_Wait driver)
        {
            GameComponent_OrderTools settings = GameComponent_OrderTools.Instance;
            Pawn pawn = driver.pawn;
            if (settings == null || !settings.IsPartyHunting(pawn) || pawn.Faction == null || driver.job.def != JobDefOf.Wait_Combat
                || pawn.WorkTagIsDisabled(WorkTags.Violent) || pawn.stances.FullBodyBusy)
            {
                return;
            }

            Verb verb = pawn.TryGetAttackVerb(null, !pawn.IsColonist);
            if (verb != null && pawn.drafter.FireAtWill)
            {
                float range = verb.verbProps.IsMeleeAttack ? 2f : verb.verbProps.range;
                Pawn prey = FindTarget(pawn, verb.verbProps.minRange, range, settings,
                    t => !OrderToolsUtility.Has(t, DesignationDefOf.Tame) && (!t.Downed || (CanFinish(pawn) && !settings.huntFinishOff)));
                if (prey != null)
                {
                    pawn.TryStartAttack(prey);
                    AutoUndrafterField(pawn.drafter).Notify_Drafted();
                }
            }

            if (pawn.stances.FullBodyBusy || !settings.huntFinishOff || !CanFinish(pawn) || AnyPartyMemberBusy(pawn, settings))
            {
                return;
            }

            Pawn downed = FindTarget(pawn, 0f, PartyRange, settings, t => t.Downed && !OrderToolsUtility.Has(t, OrderToolsUtility.FinishOff));
            if (downed != null)
            {
                OrderToolsUtility.Add(downed, OrderToolsUtility.FinishOff);
            }

            Job job = WorkGiver_FinishOff.Create().JobInRange(pawn, PartyRange);
            if (job != null)
            {
                pawn.jobs.StartJob(job, JobCondition.Ongoing, null, true);
                pawn.jobs.jobQueue.EnqueueFirst(JobMaker.MakeJob(JobDefOf.Goto, pawn.Position));
            }
        }

        private static bool AnyPartyMemberBusy(Pawn center, GameComponent_OrderTools settings)
        {
            foreach (Pawn pawn in center.Map.mapPawns.FreeColonistsSpawned)
            {
                if (settings.IsPartyHunting(pawn) && pawn.stances.FullBodyBusy && pawn.Position.InHorDistOf(center.Position, PartyRange))
                {
                    return true;
                }
            }

            return false;
        }

        private static Pawn FindTarget(Pawn searcher, float minRange, float maxRange, GameComponent_OrderTools settings, System.Predicate<Pawn> filter)
        {
            float min = minRange * minRange;
            float max = maxRange * maxRange;
            Map map = searcher.Map;
            Pawn best = null;
            int bestDistance = int.MaxValue;
            IReadOnlyList<Pawn> pawns = map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn target = pawns[i];
                if (target.Faction != null || target.RaceProps == null || !target.RaceProps.Animal)
                {
                    continue;
                }

                int distance = (searcher.Position - target.Position).LengthHorizontalSquared;
                if (distance < min || distance > max || distance >= bestDistance || target.Position.Fogged(map))
                {
                    continue;
                }

                if (settings.huntDesignatedOnly && !OrderToolsUtility.Has(target, DesignationDefOf.Hunt))
                {
                    continue;
                }

                if (filter(target) && AttackTargetFinder.CanSee(searcher, target))
                {
                    best = target;
                    bestDistance = distance;
                }
            }

            return best;
        }
    }

    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(JobDriver_Wait), "CheckForAutoAttack")]
    internal static class JobDriver_Wait_CheckForAutoAttack_PartyHunt_Patch
    {
        private static void Postfix(JobDriver_Wait __instance)
        {
            PartyHuntUtility.Tick(__instance);
        }
    }

    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(Pawn_DraftController), nameof(Pawn_DraftController.Drafted), MethodType.Setter)]
    internal static class Pawn_DraftController_Drafted_PartyHunt_Patch
    {
        private static void Postfix(Pawn_DraftController __instance, bool value)
        {
            if (!value)
            {
                GameComponent_OrderTools.Instance?.SetPartyHunting(__instance.pawn, false);
            }
        }
    }

    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.GetGizmos))]
    internal static class Pawn_GetGizmos_PartyHunt_Patch
    {
        private static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> values, Pawn __instance)
        {
            foreach (Gizmo gizmo in values)
            {
                yield return gizmo;
            }

            if (__instance.Drafted && __instance.IsColonistPlayerControlled && GameComponent_OrderTools.Instance != null)
            {
                yield return new Command_PartyHunt(__instance);
            }
        }
    }

    [HarmonyPatchCategory(Features.OrderTools)]
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.Kill), new[] { typeof(DamageInfo?), typeof(Hediff) })]
    internal static class Pawn_Kill_PartyHunt_Patch
    {
        private static void Postfix(Pawn __instance, DamageInfo? dinfo)
        {
            GameComponent_OrderTools settings = GameComponent_OrderTools.Instance;
            if (settings != null && settings.huntUnforbid && dinfo?.Instigator is Pawn hunter && settings.IsPartyHunting(hunter))
            {
                __instance.Corpse?.SetForbidden(false, false);
            }
        }
    }
}
