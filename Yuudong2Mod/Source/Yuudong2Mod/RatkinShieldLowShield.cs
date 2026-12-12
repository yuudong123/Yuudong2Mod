using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace Yuudong2Mod
{
    // 랫킨 에너지 방패(NewRatkinPlus RK_EnergyShield)의 "에너지 부스트" 능력을 저각 보호막 전개로 바꾼다.
    // 원래 능력은 사이링크와 초집중을 써서 방패 에너지를 잠깐 늘리고 채우는 것이라 쓸모가 적었다.
    // 바뀐 능력은 사이링크 없이 누구나 쓰고, 저각 보호막 팩과 같은 보호막(30초 뒤 소진)을 펼치는데 이 보호막은 시전자를 따라다닌다(Ratkin/Defs/FollowingLowShield.xml).
    // 이미 입고 있는 방패에 저장된 능력도 같은 Def를 쓰므로 세이브를 불러오면 바로 바뀐다.
    public static class RatkinShieldLowShieldUtility
    {
        public const string AbilityName = "RK_Ability_EnergyShieldBoost";

        // 쿨타임 12시간(30,000틱). 보호막 하나가 30초 가니 교전 한 번에 한 번꼴로 쓴다.
        public const int CooldownTicks = 30000;

        private static ThingDef shieldDef;

        public static ThingDef ShieldDef => shieldDef ??= DefDatabase<ThingDef>.GetNamedSilentFail("Y2_FollowingLowShield");

        public static void ApplyDefPatches()
        {
            AbilityDef ability = DefDatabase<AbilityDef>.GetNamedSilentFail(AbilityName);
            if (ability == null)
            {
                return;
            }

            ability.comps = new List<AbilityCompProperties> { new CompProperties_AbilityDeployLowShield() };
            ability.statBases?.RemoveAll(s => s.stat == StatDefOf.Ability_PsyfocusCost || s.stat == StatDefOf.Ability_EntropyGain);
            ability.cooldownTicksRange = new IntRange(CooldownTicks, CooldownTicks);
            ability.label = "Yuudong2.RatkinLowShield.Label".Translate();
            ability.description = "Yuudong2.RatkinLowShield.Desc".Translate(CooldownTicks.ToStringTicksToPeriod());
            ability.ClearCachedData();
        }
    }

    public class CompProperties_AbilityDeployLowShield : CompProperties_AbilityEffect
    {
        public CompProperties_AbilityDeployLowShield()
        {
            compClass = typeof(CompAbilityEffect_DeployLowShield);
        }
    }

    // 시전자 자리에 따라다니는 저각 보호막을 펼친다. 바닐라 저각 보호막 팩과 같은 효과·소리를 낸다.
    public class CompAbilityEffect_DeployLowShield : CompAbilityEffect
    {
        public override bool GizmoDisabled(out string reason)
        {
            if (RatkinShieldLowShieldUtility.ShieldDef == null)
            {
                reason = "Yuudong2.RatkinLowShield.NeedsRoyalty".Translate();
                return true;
            }
            return base.GizmoDisabled(out reason);
        }

        public override void Apply(LocalTargetInfo target, LocalTargetInfo dest)
        {
            base.Apply(target, dest);
            Pawn pawn = parent.pawn;
            ThingDef def = RatkinShieldLowShieldUtility.ShieldDef;
            if (pawn == null || !pawn.Spawned || def == null)
            {
                return;
            }

            FollowingLowShield shield = (FollowingLowShield)ThingMaker.MakeThing(def);
            shield.SetTarget(pawn);
            GenSpawn.Spawn(shield, pawn.Position, pawn.Map);
            if (def.CanHaveFaction && pawn.Faction != null)
            {
                shield.SetFaction(pawn.Faction);
            }
            FleckMaker.Static(pawn.TrueCenter(), pawn.Map, FleckDefOf.BroadshieldActivation);
            SoundDefOf.Broadshield_Startup.PlayOneShot(new TargetInfo(pawn.Position, pawn.Map));
        }
    }

    // 대상 폰을 따라다니는 보호막(바닐라 MechShield와 같은 방식). 대상이 쓰러지거나 죽거나 다른 맵으로 가면 사라진다.
    public class FollowingLowShield : ThingWithComps
    {
        private Pawn target;

        public Pawn Target => target;

        public override Vector3 DrawPos => target != null && target.Spawned ? target.DrawPos : base.DrawPos;

        public void SetTarget(Pawn pawn)
        {
            target = pawn;
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            Comps_PostDraw();
        }

        protected override void Tick()
        {
            if (target == null || !target.Spawned || target.Dead || target.Downed || target.Map != Map)
            {
                if (!Destroyed)
                {
                    Destroy();
                }
                return;
            }

            if (Position != target.Position)
            {
                Position = target.Position;
            }
            base.Tick();
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref target, "target");
        }
    }
}
