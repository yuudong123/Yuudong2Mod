using System;
using System.Xml;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace Yuudong2Mod
{
    // Allow Tool 자체가 타입을 제공하면 그쪽 직렬화를 그대로 사용한다.
    [HarmonyPatchCategory(SaveCompatibility.Category)]
    [HarmonyPatch(typeof(BackCompatibility), nameof(BackCompatibility.GetBackCompatibleType))]
    internal static class SaveCompatibility
    {
        internal const string Category = "Yuudong2.LegacySaves";

        private static void Postfix(Type baseType, string providedClassName, ref Type __result)
        {
            if (__result == null && baseType == typeof(WorldComponent) &&
                providedClassName == "AllowTool.Settings.WorldSettings" &&
                !ModsConfig.IsActive(OrderTools.OrderToolsUtility.AllowToolPackageId))
                __result = typeof(LegacyAllowToolSettings);
        }
    }

    // 새 세이브에 이 컴포넌트를 남기지 않는다. 월드는 모든 WorldComponent 하위 클래스를 자동으로 만들어 넣으므로 저장 직전에 뺀다.
    // 남겨 두면 나중에 이 모드를 뺐을 때 "클래스를 찾을 수 없음" 불러오기 오류가 난다.
    [HarmonyPatchCategory(SaveCompatibility.Category)]
    [HarmonyPatch(typeof(World), nameof(World.ExposeData))]
    internal static class World_ExposeData_LegacyAllowTool_Patch
    {
        private static void Prefix(World __instance)
        {
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                __instance.components.RemoveAll(c => c is LegacyAllowToolSettings);
            }
        }
    }

    // 구 저장의 간격만 이관한다. 신규 저장에 중복된 원본 클래스 이름을 남기지 않는다.
    public sealed class LegacyAllowToolSettings : WorldComponent
    {
        private int? horizontal, vertical;

        public LegacyAllowToolSettings(World world) : base(world) { }

        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode != LoadSaveMode.LoadingVars) return;
            XmlNode strip = Scribe.loader.curXmlParent["stripMine"];
            horizontal = Spacing(strip?["hSpacing"]);
            vertical = Spacing(strip?["vSpacing"]);
        }

        private static int? Spacing(XmlNode node) =>
            int.TryParse(node?.InnerText, out int value) && value > 0 && value <= 100 ? value : null;

        public override void FinalizeInit(bool fromLoad)
        {
            base.FinalizeInit(fromLoad);
            var settings = Current.Game?.GetComponent<OrderTools.GameComponent_OrderTools>();
            if (!fromLoad || settings == null) return;
            if (horizontal.HasValue) settings.stripSpacingX = horizontal.Value;
            if (vertical.HasValue) settings.stripSpacingZ = vertical.Value;
            horizontal = vertical = null;
        }
    }
}
