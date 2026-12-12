using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Yuudong2Mod
{
    [DefOf]
    public static class FactionWarDefOf
    {
        public static WorldObjectDef Yuudong2_WarArmy;

        static FactionWarDefOf()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(FactionWarDefOf));
        }
    }

    public static class FactionWarUtility
    {
        public static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.FactionWar);

        public static WorldComponent_FactionWar Comp => Find.World?.GetComponent<WorldComponent_FactionWar>();

        // 전쟁에 끼는 세력: 정착지를 가질 수 있는 사람 세력. 숨은 세력(기계, 곤충)과 퀘스트용 임시 세력은 뺀다.
        public static bool IsWarFaction(Faction faction)
        {
            return faction != null && !faction.IsPlayer && !faction.Hidden && !faction.temporary && !faction.defeated && !faction.deactivated
                && faction.def.humanlikeFaction;
        }

        public static float TechFactor(Faction faction)
        {
            return 0.6f + 0.2f * Mathf.Clamp((int)faction.def.techLevel, 1, 7);
        }

        // 우리와 동맹이고, 우리와 적대인 세력을 치는 군대만 우리 전투에 합세한다.
        public static bool CanJoinPlayer(Faction attacker, Faction defender)
        {
            return attacker != null && defender != null && !attacker.IsPlayer && !defender.IsPlayer
                && attacker.PlayerRelationKind == FactionRelationKind.Ally && defender.HostileTo(Faction.OfPlayer);
        }

        public static bool OnSurface(WorldObject worldObject)
        {
            return worldObject.Tile.Valid && worldObject.Tile.Layer.IsRootSurface;
        }

        public static void DrawSettings(Rect rect, Yuudong2Settings s)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(rect);
            listing.Label("Yuudong2.FactionWar.Intensity".Translate(s.factionWarIntensity.ToString("0.##")), -1f, "Yuudong2.FactionWar.Intensity.Desc".Translate());
            s.factionWarIntensity = Mathf.Round(listing.Slider(s.factionWarIntensity, 0.25f, 4f) * 4f) / 4f;
            listing.Label("Yuudong2.FactionWar.MaxArmies".Translate(s.factionWarMaxArmies), -1f, "Yuudong2.FactionWar.MaxArmies.Desc".Translate());
            s.factionWarMaxArmies = Mathf.RoundToInt(listing.Slider(s.factionWarMaxArmies, 1f, 20f));
            listing.Label("Yuudong2.FactionWar.MaxFactions".Translate(s.factionWarMaxFactions), -1f, "Yuudong2.FactionWar.MaxFactions.Desc".Translate());
            s.factionWarMaxFactions = Mathf.RoundToInt(listing.Slider(s.factionWarMaxFactions, 0f, 40f));
            listing.Label("Yuudong2.FactionWar.RuinDays".Translate(s.factionWarRuinDays), -1f, "Yuudong2.FactionWar.RuinDays.Desc".Translate());
            s.factionWarRuinDays = Mathf.RoundToInt(listing.Slider(s.factionWarRuinDays, 0f, 60f));
            listing.Gap();
            listing.CheckboxLabeled("Yuudong2.FactionWar.AttackPlayer".Translate(), ref s.factionWarAttackPlayer, "Yuudong2.FactionWar.AttackPlayer.Desc".Translate());
            listing.CheckboxLabeled("Yuudong2.FactionWar.ReplaceRaids".Translate(), ref s.factionWarReplaceRaids, "Yuudong2.FactionWar.ReplaceRaids.Desc".Translate());
            listing.End();
        }
    }

    // 세계 지도 위를 걸어가는 군대. 경로는 출발할 때 한 번만 구하고, 일정 틱마다 다음 타일로 옮긴다.
    public class WorldObject_WarArmy : WorldObject
    {
        public const int TicksPerTile = 3000;

        // 목표 맵에 플레이어가 들어가 있으면 이 간격으로 다시 확인하며 기다린다.
        public const int ArrivalRetryTicks = 2500;

        public const int MaxWaitTicks = GenDate.TicksPerDay * 3;

        public WorldObject target;

        public List<PlanetTile> path = new List<PlanetTile>();

        public int pathIndex;

        public int ticksOnTile;

        public int waitedTicks;

        public float strength;

        // 출발할 때 자기 세력의 정착지 한 곳 몫에 견준 군대 크기. 내 전투에 합세할 때 병력 규모가 된다.
        public float sizeFactor = DefaultSizeFactor;

        // 내가 기습해서 열린 전투. 전투가 끝날 때까지 군대는 멈춰 있다(Source/ArmyAttack.cs).
        public WorldObject_ArmyBattle battle;

        // 중력선이 이 군대를 노리고 날아오는 동안 붙잡아 두는 시한.
        public int heldUntilTick;

        public bool Engaged => (battle != null && !battle.Destroyed) || Find.TickManager.TicksGame < heldUntilTick;

        private const float DefaultSizeFactor = 0.7f;

        private Material cachedMat;

        public bool AtDestination => path == null || pathIndex >= path.Count - 1;

        public int TicksToArrival => AtDestination ? 0 : (path.Count - 1 - pathIndex) * TicksPerTile - ticksOnTile;

        public override string Label => Faction != null ? "Yuudong2.FactionWar.ArmyLabel".Translate(Faction.Name) : base.Label;

        public override Material Material
        {
            get
            {
                if (cachedMat == null)
                {
                    cachedMat = MaterialPool.MatFrom(def.texture, ShaderDatabase.WorldOverlayTransparentLit, Faction?.Color ?? Color.white, 3600);
                }
                return cachedMat;
            }
        }

        public override Color ExpandingIconColor => Faction?.Color ?? Color.white;

        public override Vector3 DrawPos
        {
            get
            {
                if (AtDestination)
                {
                    return base.DrawPos;
                }
                WorldGrid grid = Find.WorldGrid;
                Vector3 from = grid.GetTileCenter(path[pathIndex]);
                Vector3 to = grid.GetTileCenter(path[pathIndex + 1]);
                return Tile.Layer.Origin + Vector3.Slerp(from, to, Mathf.Clamp01((float)ticksOnTile / TicksPerTile));
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref target, "target");
            Scribe_Collections.Look(ref path, "path", LookMode.Value);
            Scribe_Values.Look(ref pathIndex, "pathIndex", 0);
            Scribe_Values.Look(ref ticksOnTile, "ticksOnTile", 0);
            Scribe_Values.Look(ref waitedTicks, "waitedTicks", 0);
            Scribe_Values.Look(ref strength, "strength", 0f);
            Scribe_Values.Look(ref sizeFactor, "sizeFactor", DefaultSizeFactor);
            Scribe_References.Look(ref battle, "battle");
            Scribe_Values.Look(ref heldUntilTick, "heldUntilTick", 0);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                path ??= new List<PlanetTile>();
            }
        }

        protected override void TickInterval(int delta)
        {
            base.TickInterval(delta);
            WorldComponent_FactionWar comp = FactionWarUtility.Active ? FactionWarUtility.Comp : null;
            if (comp == null)
            {
                Destroy();
                return;
            }

            if (Engaged)
            {
                return;
            }

            ticksOnTile += delta;
            if (!AtDestination)
            {
                while (ticksOnTile >= TicksPerTile && !AtDestination)
                {
                    ticksOnTile -= TicksPerTile;
                    pathIndex++;
                    Tile = path[pathIndex];
                }
                if (AtDestination)
                {
                    ticksOnTile = 0;
                    comp.ArmyArrived(this);
                }
                return;
            }

            if (ticksOnTile >= ArrivalRetryTicks)
            {
                waitedTicks += ticksOnTile;
                ticksOnTile = 0;
                comp.ArmyArrived(this);
            }
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo gizmo in base.GetGizmos())
            {
                yield return gizmo;
            }

            if (Faction == null || !Faction.HostileTo(Faction.OfPlayer))
            {
                yield break;
            }

            List<Caravan> caravans = ArmyAttackUtility.CaravansInReach(this);
            Command_Action attack = new Command_Action
            {
                defaultLabel = "Yuudong2.ArmyAttack.Command".Translate(),
                defaultDesc = "Yuudong2.ArmyAttack.CommandDesc".Translate(),
                icon = ArmyAttackUtility.AttackTex,
                action = () => ArmyAttackUtility.AttackWithCaravans(this, caravans),
            };
            AcceptanceReport report = ArmyAttackUtility.CanAttack(this, ArmyAttackUtility.BattleTile(this, caravans));
            if (!report.Accepted)
            {
                attack.Disable(report.Reason);
            }
            else if (caravans.Count == 0)
            {
                attack.Disable("Yuudong2.ArmyAttack.NoCaravan".Translate());
            }

            yield return attack;
        }

        public override IEnumerable<FloatMenuOption> GetTransportersFloatMenuOptions(IEnumerable<IThingHolder> pods, System.Action<PlanetTile, TransportersArrivalAction> launchAction)
        {
            foreach (FloatMenuOption option in base.GetTransportersFloatMenuOptions(pods, launchAction))
            {
                yield return option;
            }

            foreach (FloatMenuOption option in ArmyAttackUtility.TransporterOptions(this, pods, launchAction))
            {
                yield return option;
            }
        }

        public override IEnumerable<FloatMenuOption> GetShuttleFloatMenuOptions(IEnumerable<IThingHolder> pods, System.Action<PlanetTile, TransportersArrivalAction> launchAction)
        {
            foreach (FloatMenuOption option in base.GetShuttleFloatMenuOptions(pods, launchAction))
            {
                yield return option;
            }

            foreach (FloatMenuOption option in ArmyAttackUtility.TransporterOptions(this, pods, launchAction))
            {
                yield return option;
            }
        }

        public override string GetInspectString()
        {
            StringBuilder sb = new StringBuilder(base.GetInspectString());
            if (sb.Length > 0)
            {
                sb.AppendLine();
            }
            sb.AppendLine("Yuudong2.FactionWar.ArmyStrength".Translate(Mathf.RoundToInt(strength)));
            if (target != null && !target.Destroyed)
            {
                sb.AppendLine("Yuudong2.FactionWar.ArmyTarget".Translate(target.Label, target.Faction?.Name ?? "-"));
                sb.Append(AtDestination
                    ? "Yuudong2.FactionWar.ArmyWaiting".Translate()
                    : "Yuudong2.FactionWar.ArmyArrival".Translate(TicksToArrival.ToStringTicksToPeriod()));
                if (FactionWarUtility.CanJoinPlayer(Faction, target.Faction))
                {
                    sb.AppendLine();
                    sb.Append("Yuudong2.FactionWar.ArmyAllyHint".Translate());
                }
            }
            return sb.ToString().TrimEndNewlines();
        }
    }
}
