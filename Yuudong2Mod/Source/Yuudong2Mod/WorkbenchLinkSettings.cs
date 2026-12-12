using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace Yuudong2Mod
{
    internal static class WorkbenchLinkUtility
    {
        private static int suppressDepth;

        private static readonly Func<Bill, bool> canCopy = AccessTools.PropertyGetter(typeof(Bill), "CanCopy") is System.Reflection.MethodInfo getter
            ? AccessTools.MethodDelegate<Func<Bill, bool>>(getter)
            : null;

        private static readonly AccessTools.FieldRef<Dialog_BillConfig, Bill_Production> dialogBill =
            AccessTools.FieldRefAccess<Dialog_BillConfig, Bill_Production>("bill");

        public static bool Suppressed => suppressDepth > 0;

        public static SuppressScope Suppress()
        {
            suppressDepth++;
            return default;
        }

        public readonly struct SuppressScope : IDisposable
        {
            public void Dispose() => suppressDepth--;
        }

        // 복사할 수 없는 지시서(특정 시체 도살 등)는 제 작업대에만 둔다.
        public static bool Linkable(Bill bill)
        {
            return bill != null && !bill.deleted && bill.recipe != null && (canCopy == null || canCopy(bill));
        }

        // 묶을 때 하나로 합칠 지시서: 레시피가 같고 남은 횟수·일시정지 말고 설정이 같다.
        public static bool SameOrder(Bill a, Bill b)
        {
            return a.recipe == b.recipe && a.GetType() == b.GetType()
                && WorkbenchLinkSettings.Stamp(a, counts: false) == WorkbenchLinkSettings.Stamp(b, counts: false);
        }

        public static Bill DialogBill(Window window)
        {
            return window is Dialog_BillConfig dialog ? dialogBill(dialog) : null;
        }

        // 중력선에 실려 가는 중(맵에서 잠시 빠짐)인 작업대.
        public static bool InTransit(Building_WorkTable bench)
        {
            if (bench.Spawned || bench.Destroyed)
            {
                return false;
            }

            if (Verse.Current.Game?.Gravship is Gravship current && current.Things.Contains(bench))
            {
                return true;
            }

            foreach (WorldObject worldObject in Find.WorldObjects.AllWorldObjects)
            {
                if (worldObject is Gravship gravship && gravship.Things.Contains(bench))
                {
                    return true;
                }
            }

            return false;
        }

        // 게임이 한 작업대 안에서 쓰는 규칙과 같다. 만들다 만 물건이 묶여 있거나, 누가 그 사본으로 작업대를 쓰고 있다.
        public static bool InProgress(Bill copy, Pawn claimant)
        {
            if (copy is Bill_ProductionWithUft uft && uft.BoundUft != null)
            {
                return true;
            }

            if (!(copy.billStack?.billGiver is Thing bench) || !bench.Spawned)
            {
                return false;
            }

            Pawn worker = bench.Map.reservationManager.FirstRespectedReserver(bench, claimant);
            return worker?.CurJob?.bill == copy;
        }

        public static List<Building_WorkTable> SelectedLike(Building_WorkTable bench)
        {
            List<Building_WorkTable> list = new List<Building_WorkTable>();
            foreach (object selected in Find.Selector.SelectedObjectsListForReading)
            {
                if (selected is Building_WorkTable other && other.def == bench.def && other.Map == bench.Map && other.Spawned && other.Faction == Faction.OfPlayer)
                {
                    list.Add(other);
                }
            }

            return list;
        }
    }

    // 지시서의 플레이어 설정: Bill.Clone과 Bill_Production.Clone이 옮기는 필드에 작업 지시서 도구의 "함께 셀 물건"을 더한 것.
    // 만들다 만 물건, 재료 찾기 대기 같은 진행 상태는 사본마다 따로 둔다.
    internal static class WorkbenchLinkSettings
    {
        private static readonly AccessTools.FieldRef<Bill, Pawn> pawnRestriction = AccessTools.FieldRefAccess<Bill, Pawn>("pawnRestriction");
        private static readonly AccessTools.FieldRef<Bill, bool> slavesOnly = AccessTools.FieldRefAccess<Bill, bool>("slavesOnly");
        private static readonly AccessTools.FieldRef<Bill, bool> mechsOnly = AccessTools.FieldRefAccess<Bill, bool>("mechsOnly");
        private static readonly AccessTools.FieldRef<Bill, bool> nonMechsOnly = AccessTools.FieldRefAccess<Bill, bool>("nonMechsOnly");
        private static readonly AccessTools.FieldRef<Bill_Production, BillStoreModeDef> storeMode = AccessTools.FieldRefAccess<Bill_Production, BillStoreModeDef>("storeMode");
        private static readonly AccessTools.FieldRef<Bill_Production, ISlotGroup> storeGroup = AccessTools.FieldRefAccess<Bill_Production, ISlotGroup>("storeGroup");
        private static readonly AccessTools.FieldRef<Bill_Production, ISlotGroup> includeGroup = AccessTools.FieldRefAccess<Bill_Production, ISlotGroup>("includeGroup");
        private static readonly AccessTools.FieldRef<Bill_Production, string> playerCustomName = AccessTools.FieldRefAccess<Bill_Production, string>("playerCustomName");
        private static readonly AccessTools.FieldRef<ThingFilter, HashSet<ThingDef>> allowedDefs = AccessTools.FieldRefAccess<ThingFilter, HashSet<ThingDef>>("allowedDefs");
        private static readonly AccessTools.FieldRef<ThingFilter, List<SpecialThingFilterDef>> disallowedSpecialFilters = AccessTools.FieldRefAccess<ThingFilter, List<SpecialThingFilterDef>>("disallowedSpecialFilters");

        private static bool BillTools => Yuudong2Mod.AppliedFeatures.Contains(Features.BillTools);

        // 할당 없는 해시라 몇 프레임마다 돌려도 된다. counts=false면 남은 횟수와 일시정지를 뺀다(묶을 때 같은 지시서 찾기).
        public static int Stamp(Bill bill, bool counts)
        {
            HashCode hash = new HashCode();
            hash.Add(bill.recipe);
            hash.Add(bill.precept);
            hash.Add(bill.style);
            hash.Add(bill.globalStyle);
            hash.Add(bill.xenogerm);
            hash.Add(bill.suspended);
            hash.Add(bill.ingredientSearchRadius);
            hash.Add(bill.allowedSkillRange.min);
            hash.Add(bill.allowedSkillRange.max);
            hash.Add(pawnRestriction(bill));
            hash.Add(slavesOnly(bill));
            hash.Add(mechsOnly(bill));
            hash.Add(nonMechsOnly(bill));
            hash.Add(FilterStamp(bill.ingredientFilter));
            if (bill is Bill_Production p)
            {
                hash.Add(p.repeatMode);
                if (counts)
                {
                    hash.Add(p.repeatCount);
                    hash.Add(p.paused);
                }

                hash.Add(p.targetCount);
                hash.Add(p.pauseWhenSatisfied);
                hash.Add(p.unpauseWhenYouHave);
                hash.Add(p.includeEquipped);
                hash.Add(p.includeTainted);
                hash.Add(p.hpRange.min);
                hash.Add(p.hpRange.max);
                hash.Add(p.qualityRange.min);
                hash.Add(p.qualityRange.max);
                hash.Add(p.limitToAllowedStuff);
                hash.Add(storeMode(p));
                hash.Add(storeGroup(p));
                hash.Add(includeGroup(p));
                hash.Add(playerCustomName(p));
                if (BillTools)
                {
                    hash.Add(FilterStamp(BillToolsUtility.AlsoCount(p)));
                }
            }

            return hash.ToHashCode();
        }

        public static void Copy(Bill from, Bill to)
        {
            to.precept = from.precept;
            to.style = from.style;
            to.globalStyle = from.globalStyle;
            to.xenogerm = from.xenogerm;
            to.suspended = from.suspended;
            to.ingredientSearchRadius = from.ingredientSearchRadius;
            to.allowedSkillRange = from.allowedSkillRange;
            pawnRestriction(to) = pawnRestriction(from);
            slavesOnly(to) = slavesOnly(from);
            mechsOnly(to) = mechsOnly(from);
            nonMechsOnly(to) = nonMechsOnly(from);
            if (from.ingredientFilter != null && to.ingredientFilter != null && FilterStamp(from.ingredientFilter) != FilterStamp(to.ingredientFilter))
            {
                to.ingredientFilter.CopyAllowancesFrom(from.ingredientFilter);
            }

            if (from is Bill_Production source && to is Bill_Production target)
            {
                target.repeatMode = source.repeatMode;
                target.repeatCount = source.repeatCount;
                target.targetCount = source.targetCount;
                target.pauseWhenSatisfied = source.pauseWhenSatisfied;
                target.unpauseWhenYouHave = source.unpauseWhenYouHave;
                target.includeEquipped = source.includeEquipped;
                target.includeTainted = source.includeTainted;
                target.hpRange = source.hpRange;
                target.qualityRange = source.qualityRange;
                target.limitToAllowedStuff = source.limitToAllowedStuff;
                target.paused = source.paused;
                storeMode(target) = storeMode(source);
                storeGroup(target) = storeGroup(source);
                includeGroup(target) = includeGroup(source);
                playerCustomName(target) = playerCustomName(source);
            }

            CopyExtended(from, to);
        }

        // 작업 지시서 도구의 "함께 셀 물건".
        public static void CopyExtended(Bill from, Bill to)
        {
            if (BillTools && from is Bill_Production source && to is Bill_Production target
                && FilterStamp(BillToolsUtility.AlsoCount(source)) != FilterStamp(BillToolsUtility.AlsoCount(target)))
            {
                BillToolsUtility.CopyAlsoCount(source, target);
            }
        }

        private static int FilterStamp(ThingFilter filter)
        {
            if (filter == null)
            {
                return 0;
            }

            // 순서와 무관하게 같은 허용 목록이면 같은 값이 나오게 더한다.
            long allowed = 0;
            int count = 0;
            foreach (ThingDef def in allowedDefs(filter))
            {
                allowed += Mix(def.shortHash);
                count++;
            }

            long special = 0;
            List<SpecialThingFilterDef> specials = disallowedSpecialFilters(filter);
            if (specials != null)
            {
                foreach (SpecialThingFilterDef def in specials)
                {
                    special += Mix(def.shortHash);
                }
            }

            FloatRange hp = filter.AllowedHitPointsPercents;
            QualityRange quality = filter.AllowedQualityLevels;
            FloatRange mentalBreak = filter.AllowedMentalBreakChance;
            return HashCode.Combine(HashCode.Combine(allowed, count, special), hp.min, hp.max, quality.min, quality.max,
                mentalBreak.min, mentalBreak.max);
        }

        private static long Mix(ushort value)
        {
            ulong x = (value + 1UL) * 0x9E3779B97F4A7C15UL;
            x ^= x >> 29;
            return (long)x;
        }
    }
}
