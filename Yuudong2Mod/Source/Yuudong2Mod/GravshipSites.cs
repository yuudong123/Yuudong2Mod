using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Yuudong2Mod
{
    // 중력 닻 없이 떠나면 바닐라는 그 타일에 "중력선 발진지" 표시를 영구히 남기고, 그 표시 때문에 다시 착륙할 수 없다.
    // 표시가 정한 날짜보다 오래되면 지워서 그 타일에 다시 내릴 수 있게 한다.
    public static class GravshipLaunchSiteUtility
    {
        public const int MaxDays = 30;
        private const int SweepInterval = 2500;

        public static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.GravshipLaunchSiteExpiry);

        public static int Days => Mathf.Clamp(Yuudong2Settings.Current.gravshipLaunchSiteDays, 0, MaxDays);

        private static readonly List<WorldObject> expired = new List<WorldObject>();

        public static bool Expired(WorldObject launch)
        {
            return Find.TickManager.TicksGame - launch.creationGameTicks >= Days * GenDate.TicksPerDay;
        }

        public static void Sweep()
        {
            if (!Active || !ModsConfig.OdysseyActive || WorldObjectDefOf.GravshipLaunch == null)
            {
                return;
            }
            List<WorldObject> all = Find.WorldObjects.AllWorldObjects;
            for (int i = 0; i < all.Count; i++)
            {
                if (all[i].def == WorldObjectDefOf.GravshipLaunch && Expired(all[i]))
                {
                    expired.Add(all[i]);
                }
            }
            for (int i = 0; i < expired.Count; i++)
            {
                Find.WorldObjects.Remove(expired[i]);
            }
            expired.Clear();
        }

        public static void SweepIfDue()
        {
            if (Find.TickManager.TicksGame % SweepInterval == 0)
            {
                Sweep();
            }
        }

        public static void DrawSettings(Rect rect, Yuudong2Settings s)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(rect);
            listing.Label("Yuudong2.GravshipLaunchSiteExpiry.Days".Translate(s.gravshipLaunchSiteDays), -1f, "Yuudong2.GravshipLaunchSiteExpiry.Days.Desc".Translate());
            s.gravshipLaunchSiteDays = Mathf.RoundToInt(listing.Slider(s.gravshipLaunchSiteDays, 0f, MaxDays));
            listing.End();
        }
    }

    public class WorldComponent_GravshipLaunchSites : WorldComponent
    {
        private Dictionary<int, string> landingNames = new Dictionary<int, string>();

        public void RegisterLanding(Settlement settlement)
        {
            landingNames[settlement.ID] = settlement.Name;
        }

        public bool IsUnchangedLanding(Settlement settlement)
        {
            return landingNames.TryGetValue(settlement.ID, out string originalName)
                && settlement.Name == originalName;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode == LoadSaveMode.Saving && landingNames.Count > 0)
            {
                HashSet<int> present = new HashSet<int>(Find.WorldObjects.Settlements.Where(IsUnchangedLanding).Select(s => s.ID));
                landingNames.RemoveAll(pair => !present.Contains(pair.Key));
            }
            Scribe_Collections.Look(ref landingNames, "yuudong2LandingNames", LookMode.Value, LookMode.Value);
            landingNames ??= new Dictionary<int, string>();
        }

        public WorldComponent_GravshipLaunchSites(World world) : base(world)
        {
        }

        public override void WorldComponentTick()
        {
            GravshipLaunchSiteUtility.SweepIfDue();
        }
    }

    // 목적지를 고르기 직전에도 지워서 시간이 막 지난 타일을 바로 고를 수 있게 한다.
    [HarmonyPatchCategory(Features.GravshipLaunchSiteExpiry)]
    [HarmonyPatch(typeof(CompPilotConsole), nameof(CompPilotConsole.StartChoosingDestination_NewTemp))]
    internal static class CompPilotConsole_StartChoosingDestination_LaunchSite_Patch
    {
        private static void Prefix()
        {
            GravshipLaunchSiteUtility.Sweep();
        }
    }

    // 기존 정착지와 구버전 세이브는 이름만으로 생성 경위를 판별할 수 없어 보존한다.
    [HarmonyPatchCategory(Features.AnchorDeparture)]
    [HarmonyPatch(typeof(GravshipUtility), nameof(GravshipUtility.ArriveNewMap))]
    internal static class GravshipUtility_ArriveNewMap_RegisterLanding_Patch
    {
        private static void Prefix(Gravship gravship, out PlanetTile __state)
        {
            PlanetTile tile = gravship.destinationTile;
            __state = tile.Valid && Find.WorldObjects.MapParentAt(tile) == null ? tile : PlanetTile.Invalid;
        }

        private static void Postfix(PlanetTile __state)
        {
            if (__state.Valid && Find.WorldObjects.MapParentAt(__state) is Settlement settlement
                && settlement.Faction == Faction.OfPlayer && settlement.HasMap && !settlement.Name.NullOrEmpty())
            {
                Find.World.GetComponent<WorldComponent_GravshipLaunchSites>()?.RegisterLanding(settlement);
            }
        }
    }

    // 바닐라는 중력 닻이 있으면 떠난 맵을 그대로 남겨서 계속 틱이 돈다. 닻은 그 자리에 바로 다시 내려오려고 짓는 것이므로,
    // 남는 정착민도 다른 중력 엔진도 없고 이름 붙인 정착지도 아니면 닻 없이 떠날 때처럼 맵을 버리되 발진지 표시는 남기지 않아 바로 다시 착륙할 수 있게 한다.
    // 같은 타일 안에서 자리만 옮길 때는 그 맵에 다시 내리므로 그대로 둔다.
    public static class AnchorDepartureUtility
    {
        private static readonly AccessTools.FieldRef<WorldComponent_GravshipController, Map> MapRef =
            AccessTools.FieldRefAccess<WorldComponent_GravshipController, Map>("map");

        private static readonly AccessTools.FieldRef<WorldComponent_GravshipController, bool> AnchorRef =
            AccessTools.FieldRefAccess<WorldComponent_GravshipController, bool>("mapHasGravAnchor");

        private static readonly AccessTools.FieldRef<WorldComponent_GravshipController, PlanetTile> TakeoffTileRef =
            AccessTools.FieldRefAccess<WorldComponent_GravshipController, PlanetTile>("takeoffTile");

        private static readonly AccessTools.FieldRef<WorldComponent_GravshipController, PlanetTile> LandingTileRef =
            AccessTools.FieldRefAccess<WorldComponent_GravshipController, PlanetTile>("landingTile");

        // 닻이 있으면 바닐라는 "두고 가는 사람" 확인을 띄우지 않으므로, 맵을 버리면 사라질 것이 하나라도 있으면 남긴다:
        // 정착민·죄수·동물·메카노이드, 냉동관 속 정착민, 포켓 맵의 정착민(바닐라가 맵 제거를 막는 폰 판정), 다른 중력 엔진.
        public static bool ShouldLeaveMap(Map map, PlanetTile takeoffTile, PlanetTile landingTile)
        {
            return map != null && takeoffTile != landingTile && !map.mapPawns.AnyPawnBlockingMapRemoval && !KeptSettlement(map.Parent)
                && !map.listerBuildings.allBuildingsColonist.Any(b => b is Building_GravEngine && b.Spawned);
        }

        // 정착지는 남긴다. 중력선이 빈 타일에 내리면 바닐라가 "(배 이름) 착륙 지점"이라는 이름을 붙이는데, 그 이름 그대로인 곳만 잠깐 들른 곳으로 보고 버린다.
        // 플레이어가 이름을 바꾼 곳과 처음 정착지처럼 착륙으로 생기지 않은 정착지는 남긴다.
        public static bool KeptSettlement(MapParent parent)
        {
            return parent is Settlement settlement &&
                Find.World.GetComponent<WorldComponent_GravshipLaunchSites>()?.IsUnchangedLanding(settlement) != true;
        }

        // 버릴 맵이면 닻이 없던 것으로 돌리고 그 타일을 돌려준다. 바닐라가 맵을 버린 뒤 그 타일의 발진지 표시를 지운다.
        public static PlanetTile PrepareTakeoffEnd(WorldComponent_GravshipController controller)
        {
            if (!ModsConfig.OdysseyActive || !AnchorRef(controller))
            {
                return PlanetTile.Invalid;
            }
            PlanetTile takeoff = TakeoffTileRef(controller);
            if (!ShouldLeaveMap(MapRef(controller), takeoff, LandingTileRef(controller)))
            {
                return PlanetTile.Invalid;
            }
            AnchorRef(controller) = false;
            return takeoff;
        }

        public static void RemoveLaunchMarker(PlanetTile tile)
        {
            if (!tile.Valid || WorldObjectDefOf.GravshipLaunch == null)
            {
                return;
            }
            List<WorldObject> here = Find.WorldObjects.ObjectsAt(tile).Where(o => o.def == WorldObjectDefOf.GravshipLaunch).ToList();
            for (int i = 0; i < here.Count; i++)
            {
                Find.WorldObjects.Remove(here[i]);
            }
        }
    }

    [HarmonyPatchCategory(Features.AnchorDeparture)]
    [HarmonyPatch(typeof(WorldComponent_GravshipController), "TakeoffEnded")]
    internal static class WorldComponent_GravshipController_TakeoffEnded_AnchorDeparture_Patch
    {
        private static void Prefix(WorldComponent_GravshipController __instance, out PlanetTile __state)
        {
            __state = AnchorDepartureUtility.PrepareTakeoffEnd(__instance);
        }

        private static void Postfix(PlanetTile __state)
        {
            AnchorDepartureUtility.RemoveLaunchMarker(__state);
        }
    }
}
