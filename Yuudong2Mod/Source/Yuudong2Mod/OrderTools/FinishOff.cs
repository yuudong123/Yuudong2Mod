using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod.OrderTools
{
    public class Designator_FinishOff : Designator_Things
    {
        public const int MeleeSkillRequired = 6;

        protected override DesignationDef Designation => OrderToolsUtility.FinishOff;

        public Designator_FinishOff() : base("FinishOff", "finishOff")
        {
            soundSucceeded = SoundDefOf.Designate_Hunt;
            defaultDesc += "\n\n" + "Yuudong2.OrderTools.FinishOff.Skill".Translate(MeleeSkillRequired);
        }

        public override IEnumerable<FloatMenuOption> RightClickFloatMenuOptions
        {
            get
            {
                yield return new FloatMenuOption("Yuudong2.OrderTools.FinishOff.All".Translate(), () =>
                {
                    Map map = Find.CurrentMap;
                    int count = 0;
                    bool friendly = false;
                    foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
                    {
                        if (ValidTarget(pawn) && !pawn.Position.Fogged(map) && !OrderToolsUtility.Has(pawn, Designation))
                        {
                            OrderToolsUtility.Add(pawn, Designation);
                            count++;
                            friendly |= OrderToolsUtility.Friendly(pawn);
                        }
                    }

                    if (friendly)
                    {
                        Messages.Message("Yuudong2.OrderTools.FinishOff.Allies".Translate(count), MessageTypeDefOf.CautionInput, false);
                    }

                    OrderToolsUtility.Report(count, "Yuudong2.OrderTools.FinishOff.Done", "Yuudong2.OrderTools.FinishOff.None");
                });
            }
        }

        public static bool ValidTarget(Thing t)
        {
            return t is Pawn pawn && pawn.def != null && !pawn.Dead && pawn.Downed;
        }

        // 아군(포로 포함)은 Shift를 누르고 있을 때만 지정한다.
        public static AcceptanceReport FriendlyAllowed(Thing t)
        {
            return !OrderToolsUtility.Friendly(t) || OrderToolsUtility.ShiftHeld ? AcceptanceReport.WasAccepted : new AcceptanceReport("Yuudong2.OrderTools.FinishOff.Friendly".Translate());
        }

        public static AcceptanceReport SkillAllows(Pawn pawn, Pawn target)
        {
            if (pawn.WorkTagIsDisabled(WorkTags.Violent))
            {
                return new AcceptanceReport("IsIncapableOfViolenceShort".Translate());
            }

            bool animal = target?.RaceProps != null && target.RaceProps.Animal;
            if (!animal && (pawn.skills == null || pawn.skills.GetSkill(SkillDefOf.Melee).Level < MeleeSkillRequired))
            {
                return new AcceptanceReport("Yuudong2.OrderTools.FinishOff.PawnSkill".Translate(MeleeSkillRequired));
            }

            return AcceptanceReport.WasAccepted;
        }

        public override AcceptanceReport CanDesignateThing(Thing t)
        {
            if (!ValidTarget(t) || OrderToolsUtility.Has(t, Designation))
            {
                return false;
            }

            return FriendlyAllowed(t);
        }

        public override void DesignateThing(Thing t)
        {
            if (CanDesignateThing(t).Accepted)
            {
                OrderToolsUtility.Add(t, Designation);
            }
        }
    }

    public class WorkGiver_FinishOff : WorkGiver_Scanner
    {
        public override ThingRequest PotentialWorkThingRequest => ThingRequest.ForGroup(ThingRequestGroup.Pawn);

        public override PathEndMode PathEndMode => PathEndMode.Touch;

        public static WorkGiver_FinishOff Create()
        {
            return new WorkGiver_FinishOff { def = OrderToolsUtility.FinishOffGiver };
        }

        public override bool ShouldSkip(Pawn pawn, bool forced = false)
        {
            return !OrderToolsUtility.Active || !pawn.Map.designationManager.AnySpawnedDesignationOfDef(OrderToolsUtility.FinishOff);
        }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            foreach (Designation designation in pawn.Map.designationManager.SpawnedDesignationsOfDef(OrderToolsUtility.FinishOff))
            {
                if (Designator_FinishOff.ValidTarget(designation.target.Thing))
                {
                    yield return designation.target.Thing;
                }
            }
        }

        public Job JobInRange(Pawn pawn, float range)
        {
            float squared = range * range;
            foreach (Thing target in PotentialWorkThingsGlobal(pawn).ToList())
            {
                if (pawn.Position.DistanceToSquared(target.Position) < squared)
                {
                    Job job = JobOnThing(pawn, target);
                    if (job != null)
                    {
                        return job;
                    }
                }
            }

            return null;
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            if (!Designator_FinishOff.ValidTarget(t) || !pawn.CanReserveAndReach(t, PathEndMode.Touch, Danger.Deadly))
            {
                return null;
            }

            AcceptanceReport friendly = Designator_FinishOff.FriendlyAllowed(t);
            if (forced && !friendly.Accepted)
            {
                JobFailReason.Is(friendly.Reason);
                return null;
            }

            AcceptanceReport skill = Designator_FinishOff.SkillAllows(pawn, t as Pawn);
            if (!skill.Accepted)
            {
                JobFailReason.Is(skill.Reason);
                return null;
            }

            if (!forced && !OrderToolsUtility.Has(t, OrderToolsUtility.FinishOff))
            {
                return null;
            }

            Verb verb = pawn.meleeVerbs?.TryGetMeleeVerb(t);
            if (verb == null)
            {
                return null;
            }

            Job job = JobMaker.MakeJob(OrderToolsUtility.FinishOffJob, t);
            job.verbToUse = verb;
            job.killIncappedTarget = true;
            return job;
        }
    }

    public class JobDriver_FinishOff : JobDriver
    {
        private const int PrepareTicks = 60;

        private const float NextTargetRange = 8f;

        public override bool TryMakePreToilReservations(bool errorOnFailed)
        {
            return pawn.Reserve(job.GetTarget(TargetIndex.A), job, 1, -1, null, errorOnFailed);
        }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            if (job.playerForced && TargetThingA != null && TargetThingA.Spawned)
            {
                OrderToolsUtility.Add(TargetThingA, OrderToolsUtility.FinishOff);
            }

            AddFailCondition(() => !(TargetThingA is Pawn victim) || !victim.Spawned || victim.Dead || !victim.Downed || !OrderToolsUtility.Has(victim, OrderToolsUtility.FinishOff));
            yield return Toils_Misc.ThrowColonistAttackingMote(TargetIndex.A);
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
            yield return Toils_General.Wait(PrepareTicks).WithProgressBarToilDelay(TargetIndex.A);

            Toil strike = ToilMaker.MakeToil("FinishOff");
            strike.initAction = delegate
            {
                if (!(TargetThingA is Pawn victim) || job.verbToUse == null)
                {
                    return;
                }

                job.verbToUse.TryStartCastOn(victim);
                SocialImpact(victim);
                Execute(pawn, victim);
                if (job.playerForced)
                {
                    return;
                }

                Job next = WorkGiver_FinishOff.Create().JobInRange(pawn, NextTargetRange);
                if (next != null)
                {
                    pawn.jobs.jobQueue.EnqueueFirst(next);
                }
            };
            strike.defaultCompleteMode = ToilCompleteMode.Instant;
            yield return strike;
        }

        private void Execute(Pawn slayer, Pawn victim)
        {
            IntVec3 position = victim.Position;
            Map map = Map;
            int blood = Mathf.Max(GenMath.RoundRandom(victim.BodySize * 8f), 1);
            for (int i = 0; i < blood; i++)
            {
                victim.health.DropBloodFilth();
            }

            BodyPartRecord brain = victim.RaceProps.body.GetPartsWithTag(BodyPartTagDefOf.ConsciousnessSource).FirstOrDefault();
            int amount = brain != null ? Mathf.Clamp((int)victim.health.hediffSet.GetPartHealth(brain) - 1, 1, 20) : 20;
            DamageInfo damage = new DamageInfo(DamageDefOf.ExecutionCut, amount, -1f, -1f, slayer, brain);
            victim.TakeDamage(damage);
            if (!victim.Dead)
            {
                victim.Kill(damage);
            }

            foreach (IntVec3 offset in GenAdj.AdjacentCellsAndInside)
            {
                IntVec3 cell = position + offset;
                if (!cell.InBounds(map))
                {
                    continue;
                }

                List<Thing> things = cell.GetThingList(map);
                for (int i = 0; i < things.Count; i++)
                {
                    if (things[i].def.selectable && things[i].IsForbidden(Faction.OfPlayer))
                    {
                        things[i].SetForbidden(false, false);
                    }
                }
            }
        }

        private void SocialImpact(Pawn victim)
        {
            bool prisoner = victim.IsPrisonerOfColony;
            if (OrderToolsUtility.Friendly(victim))
            {
                ThoughtUtility.GiveThoughtsForPawnExecuted(victim, pawn, PawnExecutionKind.GenericBrutal);
            }

            if (victim.RaceProps != null && victim.RaceProps.Animal)
            {
                pawn.records.Increment(RecordDefOf.AnimalsSlaughtered);
            }

            if (prisoner)
            {
                TaleRecorder.RecordTale(TaleDefOf.ExecutedPrisoner, pawn, victim);
            }
        }
    }

    // 정착민을 고르고 쓰러진 생물을 우클릭했을 때의 "마무리" 항목. 소집 중에도 나온다.
    public class FloatMenuOptionProvider_FinishOff : FloatMenuOptionProvider
    {
        protected override bool Drafted => true;

        protected override bool Undrafted => true;

        protected override bool Multiselect => false;

        protected override bool RequiresManipulation => true;

        protected override bool AppliesInt(FloatMenuContext context)
        {
            return OrderToolsUtility.Active;
        }

        protected override FloatMenuOption GetSingleOptionFor(Pawn clickedPawn, FloatMenuContext context)
        {
            Pawn selected = context.FirstSelectedPawn;
            if (!Designator_FinishOff.ValidTarget(clickedPawn) || selected == clickedPawn)
            {
                return null;
            }

            JobFailReason.Clear();
            WorkGiver_FinishOff giver = WorkGiver_FinishOff.Create();
            Job job = giver.JobOnThing(selected, clickedPawn, true);
            string label = "Yuudong2.OrderTools.FinishOff.Menu".Translate(clickedPawn.LabelShort);
            if (job == null)
            {
                return new FloatMenuOption(JobFailReason.HaveReason ? label + " (" + JobFailReason.Reason + ")" : label, null);
            }

            return FloatMenuUtility.DecoratePrioritizedTask(new FloatMenuOption(label, () => selected.jobs.TryTakeOrderedJobPrioritizedWork(job, giver, clickedPawn.Position)), selected, clickedPawn);
        }
    }
}
