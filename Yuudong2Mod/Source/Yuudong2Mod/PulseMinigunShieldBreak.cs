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
    // 쏜 쪽이 지키는 보호막은 깨지 않는다. 세력이 있는 보호막(메카노이드 생성기, 따라다니는 보호막)은 바닐라가 적대 탄만 막으니 그대로 맞다.
    // 저각 보호막 팩이 펼친 보호막은 세력이 없어 아군 탄도 막는다(바닐라). 그래서 원 안에 쏜 쪽의 적이 있고 쏜 쪽 편이 없을 때만 깬다.
    // 비어 있거나 아군이 들어 있는 보호막을 밖에서 가로질러 쏘면 탄은 바닐라대로 막히지만 보호막은 켜진 채로 둔다.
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

        // 세력 없는 보호막 원 안에 쏜 쪽의 적이 있고, 쏜 쪽 편(적대하지 않는 세력의 사람·동물·기계)은 없는가.
        public static bool ShieldsEnemyOf(Thing generator, float radius, Thing launcher)
        {
            if (launcher == null || !generator.Spawned)
            {
                return true;
            }
            bool enemy = false;
            IReadOnlyList<Pawn> pawns = generator.Map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn pawn = pawns[i];
                if (pawn == launcher || pawn.Faction == null || pawn.Position.DistanceTo(generator.Position) > radius)
                {
                    continue;
                }
                if (pawn.HostileTo(launcher))
                {
                    enemy = true;
                }
                else
                {
                    return false;
                }
            }
            return enemy;
        }

        public static void TryBreak(CompProjectileInterceptor shield, Projectile projectile)
        {
            Thing generator = shield.parent;
            if (Bullet == null || projectile?.def != Bullet || generator == null || generator.Destroyed || !IsLowShield(generator.def) || shield.Props.disarmedByEmpForTicks <= 0)
            {
                return;
            }
            if (generator.Faction == null && !ShieldsEnemyOf(generator, shield.Props.radius, projectile.Launcher))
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
