using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace Yuudong2Mod
{
    // 세력 기술 수준이 플레이어 재산 최고점을 따라 오른다.
    // - 재산 최고점 100만에서 중세, 200만에서 산업, 350만에서 우주(Spacer). 원래 더 높은 세력은 그대로 둔다.
    // - 사람 세력(플레이어 제외)의 FactionDef.techLevel을 직접 올린다. 드롭포드·셔틀 같은 도착 방식과 세력 정보가 모두 이 값을 본다.
    // - 새로 만드는 폰의 무기·옷·소지품·이식물은 같은 역할(근접/원거리)에 전투력이 가까운, 그 기술 수준 장비를 쓰는 폰 종류의 것으로 만든다.
    //   이름·외형·종족·배경은 원래 폰 종류 그대로다.
    public static class FactionTechScalingUtility
    {
        public static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.FactionTechScaling);

        private static readonly (float wealth, TechLevel tech)[] Steps =
        {
            (3500000f, TechLevel.Spacer),
            (2000000f, TechLevel.Industrial),
            (1000000f, TechLevel.Medieval),
        };

        // 게임을 바꿔 불러도 원래 값으로 돌아갈 수 있게 처음 본 값을 기억한다.
        private static Dictionary<FactionDef, TechLevel> original;

        public static TechLevel TierFor(float peakWealth)
        {
            foreach (var step in Steps)
            {
                if (peakWealth >= step.wealth)
                {
                    return step.tech;
                }
            }
            return TechLevel.Undefined;
        }

        public static TechLevel OriginalTech(FactionDef def)
        {
            return original != null && original.TryGetValue(def, out TechLevel tech) ? tech : def.techLevel;
        }

        private static bool Scales(FactionDef def) => def.humanlikeFaction && !def.isPlayer;

        // 모든 사람 세력 정의를 tier 이상으로 올린다. Undefined면 원래대로 되돌린다.
        public static void ApplyTier(TechLevel tier)
        {
            original ??= DefDatabase<FactionDef>.AllDefsListForReading.ToDictionary(d => d, d => d.techLevel);
            foreach (KeyValuePair<FactionDef, TechLevel> pair in original)
            {
                FactionDef def = pair.Key;
                def.techLevel = Scales(def) && tier > pair.Value ? tier : pair.Value;
            }
        }

        public static float CurrentWealth()
        {
            float total = 0f;
            foreach (Map map in Find.Maps)
            {
                if (map.IsPlayerHome)
                {
                    total += map.wealthWatcher.WealthTotal;
                }
            }
            return total;
        }

        // 폰 종류가 가진 무기 태그로 만들 수 있는 가장 높은 무기 기술 수준과, 원거리 무기가 있는지.
        private static Dictionary<PawnKindDef, (TechLevel tech, bool ranged)> gearCache;
        private static List<PawnKindDef> pool;

        private static (TechLevel tech, bool ranged) Gear(PawnKindDef kind)
        {
            if (gearCache == null)
            {
                gearCache = new Dictionary<PawnKindDef, (TechLevel, bool)>();
            }
            if (gearCache.TryGetValue(kind, out var cached))
            {
                return cached;
            }

            TechLevel tech = TechLevel.Undefined;
            bool ranged = false;
            if (!kind.weaponTags.NullOrEmpty())
            {
                foreach (ThingDef weapon in DefDatabase<ThingDef>.AllDefsListForReading)
                {
                    if (weapon.IsWeapon && weapon.weaponTags != null && weapon.weaponTags.Any(kind.weaponTags.Contains))
                    {
                        if (weapon.techLevel > tech)
                        {
                            tech = weapon.techLevel;
                        }
                        ranged |= weapon.IsRangedWeapon;
                    }
                }
            }
            var result = (tech, ranged);
            gearCache[kind] = result;
            return result;
        }

        // 세력 무리 구성에 실제로 나오는 사람 전투 폰 종류. 귀족 칭호가 붙는 종류는 뺀다.
        private static List<PawnKindDef> Pool()
        {
            if (pool != null)
            {
                return pool;
            }
            HashSet<PawnKindDef> kinds = new HashSet<PawnKindDef>();
            foreach (FactionDef faction in DefDatabase<FactionDef>.AllDefsListForReading)
            {
                if (!faction.humanlikeFaction || faction.isPlayer || faction.pawnGroupMakers == null)
                {
                    continue;
                }
                foreach (PawnGroupMaker maker in faction.pawnGroupMakers)
                {
                    foreach (PawnGenOption option in maker.options ?? Enumerable.Empty<PawnGenOption>())
                    {
                        PawnKindDef kind = option.kind;
                        if (kind?.RaceProps?.Humanlike == true && kind.isFighter && kind.titleRequired == null && kind.titleSelectOne.NullOrEmpty() && Gear(kind).tech != TechLevel.Undefined)
                        {
                            kinds.Add(kind);
                        }
                    }
                }
            }
            pool = kinds.ToList();
            return pool;
        }

        // 원래 폰 종류보다 tier에 맞는 장비 폰 종류. 맞는 게 없으면 null.
        public static PawnKindDef ReplacementFor(PawnKindDef kind, TechLevel tier)
        {
            if (kind == null || kind.weaponTags.NullOrEmpty())
            {
                return null;
            }
            var own = Gear(kind);
            if (own.tech == TechLevel.Undefined || own.tech >= tier)
            {
                return null;
            }

            List<PawnKindDef> sameRole = Pool().Where(k => Gear(k).ranged == own.ranged && Gear(k).tech > own.tech && Gear(k).tech <= tier).ToList();
            if (sameRole.Count == 0)
            {
                return null;
            }
            // 가장 높은 기술(가능하면 tier)에서, 사람 종족 폰 종류를 먼저, 전투력이 가까운 셋 중 하나.
            TechLevel best = sameRole.Max(k => Gear(k).tech);
            List<PawnKindDef> top = sameRole.Where(k => Gear(k).tech == best).ToList();
            if (top.Any(k => k.race == ThingDefOf.Human))
            {
                top = top.Where(k => k.race == ThingDefOf.Human).ToList();
            }
            return top.OrderBy(k => Mathf.Abs(k.combatPower - kind.combatPower)).Take(3).RandomElement();
        }

        // 이 폰의 장비를 만들 때 쓸 대체 폰 종류.
        public static PawnKindDef ReplacementFor(Pawn pawn)
        {
            if (!Active || pawn?.kindDef == null || pawn.Faction == null || pawn.Faction.IsPlayer || !pawn.RaceProps.Humanlike)
            {
                return null;
            }
            FactionDef def = pawn.Faction.def;
            if (!Scales(def) || def.techLevel <= OriginalTech(def))
            {
                return null;
            }
            return ReplacementFor(pawn.kindDef, def.techLevel);
        }
    }

    public class GameComponent_FactionTechScaling : GameComponent
    {
        private float peakWealth;
        private TechLevel appliedTier = TechLevel.Undefined;

        public float PeakWealth => peakWealth;

        public GameComponent_FactionTechScaling(Game game)
        {
            // 다른 게임에서 올려 둔 값이 남지 않게 먼저 되돌린다.
            FactionTechScalingUtility.ApplyTier(TechLevel.Undefined);
        }

        public override void FinalizeInit()
        {
            base.FinalizeInit();
            appliedTier = TechLevel.Undefined;
            FactionTechScalingUtility.ApplyTier(TechLevel.Undefined);
            Refresh(announce: false);
        }

        public override void GameComponentTick()
        {
            if (Find.TickManager.TicksGame % GenTicks.TickLongInterval == 0)
            {
                Refresh(announce: true);
            }
        }

        public void Refresh(bool announce)
        {
            if (!FactionTechScalingUtility.Active)
            {
                return;
            }
            peakWealth = Mathf.Max(peakWealth, FactionTechScalingUtility.CurrentWealth());
            TechLevel tier = FactionTechScalingUtility.TierFor(peakWealth);
            if (tier == appliedTier)
            {
                return;
            }
            bool raised = tier > appliedTier;
            FactionTechScalingUtility.ApplyTier(tier);
            appliedTier = tier;
            if (announce && raised)
            {
                Messages.Message("Yuudong2.FactionTechScaling.Raised".Translate(tier.ToStringHuman(), peakWealth.ToString("N0")), MessageTypeDefOf.NeutralEvent, historical: false);
            }
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref peakWealth, "peakWealth");
        }
    }

    [HarmonyPatchCategory(Features.FactionTechScaling)]
    [HarmonyPatch(typeof(PawnGenerator), "GenerateGearFor")]
    internal static class PawnGenerator_GenerateGearFor_TechScaling_Patch
    {
        private static void Prefix(Pawn pawn, out PawnKindDef __state)
        {
            __state = null;
            PawnKindDef replacement = FactionTechScalingUtility.ReplacementFor(pawn);
            if (replacement != null)
            {
                __state = pawn.kindDef;
                pawn.kindDef = replacement;
            }
        }

        private static void Finalizer(Pawn pawn, PawnGenerationRequest request, PawnKindDef __state)
        {
            if (__state == null)
            {
                return;
            }
            pawn.kindDef = __state;
            // 종족 옷 제한으로 대체 폰 종류의 옷을 하나도 못 입었으면 원래 폰 종류의 옷을 입힌다.
            if (pawn.apparel != null && pawn.apparel.WornApparelCount == 0 && (!__state.apparelTags.NullOrEmpty() || !__state.apparelRequired.NullOrEmpty()))
            {
                PawnApparelGenerator.GenerateStartingApparelFor(pawn, request);
            }
        }
    }

    [HarmonyPatchCategory(Features.FactionTechScaling)]
    [HarmonyPatch(typeof(PawnTechHediffsGenerator), nameof(PawnTechHediffsGenerator.GenerateTechHediffsFor))]
    internal static class PawnTechHediffsGenerator_TechScaling_Patch
    {
        private static void Prefix(Pawn pawn, out PawnKindDef __state)
        {
            __state = null;
            PawnKindDef replacement = FactionTechScalingUtility.ReplacementFor(pawn);
            if (replacement != null)
            {
                __state = pawn.kindDef;
                pawn.kindDef = replacement;
            }
        }

        private static void Finalizer(Pawn pawn, PawnKindDef __state)
        {
            if (__state != null)
            {
                pawn.kindDef = __state;
            }
        }
    }
}
