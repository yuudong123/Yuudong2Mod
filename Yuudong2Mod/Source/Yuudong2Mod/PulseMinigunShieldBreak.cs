using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace Yuudong2Mod
{
    // 파동 미니건(랫킨 콘텐츠, Ratkin/Defs/PulseMinigun.xml) 탄이 저각 보호막에 막히면 EMP에 맞은 것처럼 보호막이 바로 꺼진다(무력화).
    // 꺼지는 시간은 바닐라 EMP와 같다(보호막마다 disarmedByEmpForTicks: 휴대용 10초, 메카노이드 생성기 18초).
    // 저각 보호막: 휴대용 저각 보호막 생성기(BroadshieldProjector), 메카노이드 클러스터의 저각 보호막 생성기(ShieldGeneratorBullets), 랫킨 에너지 방패의 따라다니는 저각 보호막(Y2_FollowingLowShield).
    // 고각 보호막(박격포용), 메카노이드 개인 보호막, 중력부양선 보호막은 그대로 둔다.
    public static class PulseMinigunShieldBreakUtility
    {
        private static readonly string[] LowShieldNames = { "BroadshieldProjector", "ShieldGeneratorBullets", "Y2_FollowingLowShield" };

        private static ThingDef bullet;
        private static HashSet<ThingDef> lowShields;

        public static ThingDef Bullet => bullet ??= DefDatabase<ThingDef>.GetNamedSilentFail("Y2_Bullet_PulseMinigun");

        public static bool IsLowShield(ThingDef def)
        {
            if (lowShields == null)
            {
                lowShields = new HashSet<ThingDef>();
                foreach (string name in LowShieldNames)
                {
                    ThingDef found = DefDatabase<ThingDef>.GetNamedSilentFail(name);
                    if (found != null)
                    {
                        lowShields.Add(found);
                    }
                }
            }
            return lowShields.Contains(def);
        }

        private static readonly System.Action<CompProjectileInterceptor, DamageInfo> BreakShieldEmp =
            AccessTools.MethodDelegate<System.Action<CompProjectileInterceptor, DamageInfo>>(AccessTools.Method(typeof(CompProjectileInterceptor), "BreakShieldEmp"));

        public static void TryBreak(CompProjectileInterceptor shield, Projectile projectile)
        {
            Thing generator = shield.parent;
            if (Bullet == null || projectile?.def != Bullet || generator == null || generator.Destroyed || !IsLowShield(generator.def) || shield.Props.disarmedByEmpForTicks <= 0)
            {
                return;
            }
            // 바닐라가 EMP 탄을 막을 때와 똑같이 보호막을 무력화한다(EMP 끊김 효과와 함께).
            BreakShieldEmp(shield, new DamageInfo(DamageDefOf.EMP, DamageDefOf.EMP.defaultDamage, instigator: projectile.Launcher));
        }
    }

    [HarmonyPatchCategory(Features.PulseMinigunShieldBreak)]
    [HarmonyPatch(typeof(CompProjectileInterceptor), nameof(CompProjectileInterceptor.CheckIntercept))]
    internal static class CompProjectileInterceptor_CheckIntercept_PulseMinigun_Patch
    {
        private static void Postfix(CompProjectileInterceptor __instance, Projectile projectile, bool __result)
        {
            if (__result)
            {
                PulseMinigunShieldBreakUtility.TryBreak(__instance, projectile);
            }
        }
    }
}
