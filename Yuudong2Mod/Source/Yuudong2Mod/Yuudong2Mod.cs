using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace Yuudong2Mod
{
    [StaticConstructorOnStartup]
    public static class Yuudong2Mod
    {
        // 게임 시작 시 실제로 적용한 기능. 설정을 바꿔도 재시작 전까지는 이 목록이 유지된다.
        public static readonly HashSet<string> AppliedFeatures = new HashSet<string>();

        // 실제 적용 상태와 사용자가 요청한 설정은 다르다 (예: Allow Tool이 설치된 경우).
        internal static readonly HashSet<string> RequestedAtStartup = new HashSet<string>();

        static Yuudong2Mod()
        {
            Harmony harmony = new Harmony("yuudong2.yuudong2mod");
            Assembly assembly = typeof(Yuudong2Mod).Assembly;
            ApplyCategory(assembly, BillToolsUtility.StorageCategory);
            ApplyCategory(assembly, SaveCompatibility.Category);
            foreach (FeatureGroup group in Features.Groups)
            {
                foreach (string feature in group.features)
                {
                    if (!Features.Enabled(feature)) continue;
                    RequestedAtStartup.Add(feature);
                    if (feature == Features.OrderTools && ModsConfig.IsActive(OrderTools.OrderToolsUtility.AllowToolPackageId))
                    {
                        Log.Message("Yuudong2.OrderTools.SkippedForAllowTool".Translate());
                        continue;
                    }

                    if (ApplyCategory(assembly, feature))
                    {
                        AppliedFeatures.Add(feature);
                    }
                }
            }

            WhenEnabled(Features.ShelfNoSlowdown, ShelfUtility.RemoveShelfPathCosts);
            WhenEnabled(Features.ShelfAcceptAll, ShelfUtility.AcceptEverything);
            WhenEnabled(Features.EpoeAiCore, EpoeCompatibilityUtility.ApplyDefPatches);
            WhenEnabled(Features.DragonianGenes, DragonianCompatibilityUtility.ApplyDefPatches);
            WhenEnabled(Features.DragonianMix, DragonianOrbRemoval.RegisterRemovedDefs);
            WhenEnabled(Features.FasterBiosculpter, BiosculpterPodTweaks.ApplyDefPatches);
            WhenEnabled(Features.OrbitalTraderFrequency, TradingStockUtility.ApplyStorytellerPatches);
            WhenEnabled(Features.PowerOnDemand, PowerOnDemandDefs.Initialize);
            WhenEnabled(Features.NoIdeologyLimits, NoIdeologyLimitsUtility.ApplyDefPatches);
            WhenEnabled(Features.EmpireGoodwillFix, EmpireGoodwillFixUtility.ApplyDefPatches);
            WhenEnabled(Features.MeatOptimization, MeatOptimizationUtility.FinishLoading);
            // 기능을 꺼도 다시 저장할 때 기존 레벨과 작업대 보관물은 유지한다.
            LongEventHandler.ExecuteWhenFinished(() => Try(Features.RpgLevelUp, Rpg.RpgEffects.Apply));
            WhenEnabled(Features.RealisticRooms, RealisticRoomsUtility.Apply);
            WhenEnabled(Features.GloomyFurnitureFix, GloomyWorkbenchSync.Apply);
            WhenEnabled(Features.MapWideTradeBeacon, MapWideTradeBeacon.ApplyDefChanges);
            WhenEnabled(Features.EquipmentDurability, EquipmentDurabilityUtility.ApplyDefPatches);
            WhenEnabled(Features.QualityDurability, QualityDurabilityUtility.AddStatPart);
            WhenEnabled(Features.ShuttleTraders, ShuttleTraderUtility.ApplyDefPatches);
            LongEventHandler.ExecuteWhenFinished(() => Try(Features.BenchApparelRepair, ApparelRepairUtility.ApplyDefPatches));
            WhenEnabled(Features.MultiHaul, MultiLoadUtility.ApplyDriverClasses);
            WhenEnabled(Features.EnemyGravship, EngineGroupUtility.AddStatParts);
            WhenEnabled(Features.GravshipNoRange, GravshipNoRangeUtility.ApplyDefPatches);
            WhenEnabled(Features.StackLimit, StackLimitUtility.Apply);
            WhenEnabled(Features.RatkinShieldLowShield, RatkinShieldLowShieldUtility.ApplyDefPatches);
            WhenEnabled(Features.UraniumStock, UraniumStockUtility.ApplyDefPatches);

            if (AppliedFeatures.Contains(Features.RealRuinsBases))
                Try(nameof(ImportedPawnHealth), () => ImportedPawnHealth.Register(harmony));

            Try(nameof(TraitDegreeFix), () => TraitDegreeFix.Apply(harmony));

            WhenEnabled(Features.InstalledPartsCount, AwayPawnRegistry.AddComps);

            // 다른 모드가 있을 때만 거는 호환 패치
            if (AppliedFeatures.Contains(Features.AutoCastSpecialistCommands))
            {
                Try(Features.AutoCastSpecialistCommands, () => AutoCastUtility.PatchResearchReinvented(harmony));
            }

            if (AppliedFeatures.Contains(Features.EndlessGrowth))
            {
                Try(Features.EndlessGrowth, () => EndlessGrowthUtility.PatchModCompatibility(harmony));
            }

            if (AppliedFeatures.Contains(Features.GeneAssistant))
            {
                Try(Features.GeneAssistant, () => GeneAssistant.SettingsRef.PatchOtherMods(harmony));
            }
        }

        // 같은 메서드를 여러 기능이 패치하므로 실패한 카테고리의 소유자만 되돌린다.
        private static bool ApplyCategory(Assembly assembly, string category)
        {
            var owner = new Harmony("yuudong2.yuudong2mod." + category);
            try
            {
                owner.PatchCategory(assembly, category);
                return true;
            }
            catch (Exception failure)
            {
                Log.Error($"[Yuudong2Mod] {category} 패치 실패: {failure}");
                foreach (var method in new List<MethodBase>(owner.GetPatchedMethods()))
                {
                    Try(category + " rollback " + method.Name,
                        () => owner.Unpatch(method, HarmonyPatchType.All, owner.Id));
                }
                return false;
            }
        }

        // 패치가 실패한 기능은 그 뒤 Def 작업도 하지 않는다.
        private static void WhenEnabled(string feature, Action action)
        {
            if (AppliedFeatures.Contains(feature))
            {
                LongEventHandler.ExecuteWhenFinished(() => Try(feature, action));
            }
        }

        // 기능 하나의 실패(게임·다른 모드 업데이트로 패치 위치를 못 찾는 등)가 다른 기능까지 막지 않게 한다.
        private static bool Try(string feature, Action action)
        {
            try
            {
                action();
                return true;
            }
            catch (Exception e)
            {
                Log.Error("[Yuudong2Mod] '" + feature + "' 기능을 적용하지 못해 건너뜁니다: " + e);
                return false;
            }
        }
    }
}
