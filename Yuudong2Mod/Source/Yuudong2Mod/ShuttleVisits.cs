using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace Yuudong2Mod
{
    public class ShuttleTraderVisit : IExposable
    {
        public Map map;
        public Faction faction;
        public TransportShip passengerShip;
        public List<TransportShip> cargoShips = new List<TransportShip>();
        public List<Pawn> passengers = new List<Pawn>();
        public Lord lord;
        public int startTick;
        public int lordTick = -1;

        // 떠나기 시작했다. 아직 내려오는 중인 배가 있으면 내릴 때까지 기다렸다가 함께 보낸다.
        public bool departing;

        // 상단이 아니라 방문객이다(화물선 없음).
        public bool visitors;

        // 화물선 먼저: 판 물건은 첫 배에 실린다.
        public IEnumerable<TransportShip> AllShips => cargoShips.Append(passengerShip).Where(s => s != null);

        public void ExposeData()
        {
            Scribe_References.Look(ref map, "map");
            Scribe_References.Look(ref faction, "faction");
            Scribe_References.Look(ref passengerShip, "passengerShip");
            Scribe_Collections.Look(ref cargoShips, "cargoShips", LookMode.Reference);
            Scribe_Collections.Look(ref passengers, "passengers", LookMode.Reference);
            Scribe_References.Look(ref lord, "lord");
            Scribe_Values.Look(ref startTick, "startTick");
            Scribe_Values.Look(ref lordTick, "lordTick", -1);
            Scribe_Values.Look(ref departing, "departing", false);
            Scribe_Values.Look(ref visitors, "visitors", false);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                cargoShips ??= new List<TransportShip>();
                cargoShips.RemoveAll(s => s == null);
                passengers ??= new List<Pawn>();
                passengers.RemoveAll(p => p == null);
            }
        }
    }

    public class GameComponent_ShuttleTraders : GameComponent
    {
        public static GameComponent_ShuttleTraders Instance;

        private const int CheckInterval = 60;

        // 내린 뒤 이만큼 지나도 상단이 다 타지 못하면 남은 사람 없이 떠난다.
        private const int MaxStayTicks = 2 * GenDate.TicksPerDay;

        public List<ShuttleTraderVisit> visits = new List<ShuttleTraderVisit>();

        private Dictionary<int, int> nextVisitTick = new Dictionary<int, int>();

        private Dictionary<int, int> nextVisitorTick = new Dictionary<int, int>();

        private const int StuckGuestInterval = 250;

        public GameComponent_ShuttleTraders(Game game)
        {
            Instance = this;
        }

        public override void GameComponentTick()
        {
            int now = Find.TickManager.TicksGame;
            if (now % StuckGuestInterval == 0 && ShuttleTraderUtility.Active)
            {
                foreach (Map map in Find.Maps)
                {
                    if (ShuttleTraderUtility.InSpace(map))
                    {
                        ShuttleTraderUtility.SendHomeStuckGuests(map);
                    }
                }
            }
            if (now % CheckInterval != 0)
            {
                return;
            }
            for (int i = visits.Count - 1; i >= 0; i--)
            {
                if (Update(visits[i], now))
                {
                    visits.RemoveAt(i);
                }
            }
            if (!ShuttleTraderUtility.Active)
            {
                return;
            }
            if (now % GenDate.TicksPerDay == 0)
            {
                nextVisitTick.RemoveAll(e => !Find.Maps.Any(m => m.uniqueID == e.Key));
                nextVisitorTick.RemoveAll(e => !Find.Maps.Any(m => m.uniqueID == e.Key));
            }
            ScheduleVisits(now, nextVisitTick, RandomInterval, ShuttleTraderUtility.StartVisit);
            ScheduleVisits(now, nextVisitorTick, RandomVisitorInterval, ShuttleTraderUtility.StartVisitors);
        }

        private delegate bool StartGroup(Map map, IncidentParms parms, out string report);

        private static void ScheduleVisits(int now, Dictionary<int, int> schedule, Func<int> interval, StartGroup start)
        {
            foreach (Map map in Find.Maps)
            {
                if (!ShuttleTraderUtility.Applies(map))
                {
                    continue;
                }
                if (!schedule.TryGetValue(map.uniqueID, out int due))
                {
                    schedule[map.uniqueID] = now + interval();
                    continue;
                }
                if (now < due)
                {
                    continue;
                }
                if (!ShuttleTraderUtility.CanVisitNow(map))
                {
                    schedule[map.uniqueID] = now + GenDate.TicksPerHour;
                    continue;
                }
                schedule[map.uniqueID] = now + interval();
                start(map, new IncidentParms { target = map, forced = true }, out string report);
                if (Prefs.DevMode)
                {
                    Log.Message("[Yuudong2Mod] " + report);
                }
            }
        }

        // 불러오자마자(일시정지 중에도) 배를 다룰 수 없게 한다.
        public override void LoadedGame()
        {
            foreach (ShuttleTraderVisit visit in visits)
            {
                SecureShips(visit);
            }

            if (Yuudong2Mod.AppliedFeatures.Contains(Features.ShuttleTraders))
            {
                ShuttleTraderUtility.ResendFailedMissionShuttles();
            }
        }

        private static void SecureShips(ShuttleTraderVisit visit)
        {
            foreach (TransportShip ship in visit.AllShips)
            {
                ShuttleTraderUtility.Secure(ship, visit.faction);
            }
        }

        private static int RandomVisitorInterval()
        {
            return Rand.RangeInclusive(ShuttleTraderUtility.MinVisitorIntervalDays * GenDate.TicksPerDay, ShuttleTraderUtility.MaxVisitorIntervalDays * GenDate.TicksPerDay);
        }

        private static int RandomInterval()
        {
            return Rand.RangeInclusive(ShuttleTraderUtility.MinIntervalDays * GenDate.TicksPerDay, ShuttleTraderUtility.MaxIntervalDays * GenDate.TicksPerDay);
        }

        // true면 끝난 방문이다.
        private bool Update(ShuttleTraderVisit visit, int now)
        {
            if (visit.departing)
            {
                return Depart(visit);
            }
            if (visit.map == null || !Find.Maps.Contains(visit.map) || visit.passengerShip == null || visit.passengerShip.Disposed)
            {
                return Finish(visit);
            }
            SecureShips(visit);
            if (visit.lord == null)
            {
                Thing shuttle = visit.passengerShip.shipThing;
                List<Pawn> alive = visit.passengers.Where(p => StillVisiting(visit, p)).ToList();
                if (shuttle == null || !shuttle.Spawned || alive.Any(p => !p.Spawned))
                {
                    if (now - visit.startTick > GenDate.TicksPerDay)
                    {
                        return Finish(visit);
                    }
                    return false;
                }
                if (visit.visitors)
                {
                    Pawn leader = alive.FirstOrDefault();
                    if (leader == null)
                    {
                        return Finish(visit);
                    }
                    if (!RCellFinder.TryFindRandomSpotJustOutsideColony(shuttle.Position, visit.map, leader, out IntVec3 visitSpot, c => alive.All(p => p.CanReach(c, PathEndMode.OnCell, Danger.Deadly))))
                    {
                        visitSpot = shuttle.InteractionCell;
                    }
                    visit.lord = LordMaker.MakeNewLord(visit.faction, new LordJob_ShuttleVisit(visit.faction, visitSpot, shuttle), visit.map, alive);
                    visit.lordTick = now;
                    Find.LetterStack.ReceiveLetter("Yuudong2.ShuttleVisit.LetterLabel".Translate(visit.faction.Name).CapitalizeFirst(),
                        "Yuudong2.ShuttleVisit.LetterText".Translate(visit.faction.NameColored, alive.Count).CapitalizeFirst(), LetterDefOf.NeutralEvent, new LookTargets(leader));
                    return false;
                }
                Pawn trader = alive.FirstOrDefault(p => p.TraderKind != null);
                if (trader == null)
                {
                    return Finish(visit);
                }
                if (!ArrivalSpotUtility.TryFindCaravanChillSpot(shuttle.Position, visit.map, trader, out IntVec3 chill, c => alive.All(p => p.CanReach(c, PathEndMode.OnCell, Danger.Deadly))))
                {
                    chill = shuttle.InteractionCell;
                }
                LordJob_ShuttleTrade job = new LordJob_ShuttleTrade(visit.faction, chill, shuttle, visit.AllShips.Select(s => s.shipThing).Where(t => t != null).ToList());
                visit.lord = LordMaker.MakeNewLord(visit.faction, job, visit.map, alive);
                visit.lordTick = now;
                TaggedString label = "Yuudong2.ShuttleTrader.LetterLabel".Translate(visit.faction.Name, trader.TraderKind.label).CapitalizeFirst();
                TaggedString text = "Yuudong2.ShuttleTrader.LetterText".Translate(visit.faction.NameColored, trader.TraderKind.label, visit.cargoShips.Count).CapitalizeFirst();
                Find.LetterStack.ReceiveLetter(label, text, LetterDefOf.PositiveEvent, new LookTargets(trader));
                return false;
            }

            bool lordGone = !visit.map.lordManager.lords.Contains(visit.lord) || visit.lord.ownedPawns.Count == 0;
            bool leaving = visit.lord.LordJob is IShuttleLordJob shuttleJob && shuttleJob.Leaving;
            if (!lordGone && leaving)
            {
                ShuttleTraderUtility.RequireLordPawns(visit.passengerShip.shipThing, visit.lord);
            }
            bool allAboard = leaving && visit.lord.ownedPawns.All(p => !p.Spawned || p.Dead);
            bool tooLong = visit.lordTick >= 0 && now - visit.lordTick > MaxStayTicks;
            if (lordGone || allAboard || tooLong)
            {
                return Finish(visit);
            }
            return false;
        }

        // 원래 탑승객 중 체포·영입되거나 구조되어 플레이어가 맡은 폰은 방문 관리에서 제외한다.
        private static bool StillVisiting(ShuttleTraderVisit visit, Pawn pawn)
        {
            return pawn != null && !pawn.Destroyed && !pawn.Dead && !pawn.IsPrisoner
                && pawn.Faction != Faction.OfPlayer && pawn.HostFaction != Faction.OfPlayer
                && visit.faction != null && pawn.Faction == visit.faction;
        }

        // 방문을 끝낸다: 배에 타지 못하고 맵에 남은 상단원(왕복선이 부서졌거나 너무 오래 머문 경우)은 맵을 떠난 것으로 치우고, 배를 모두 보낸다.
        public static bool Finish(ShuttleTraderVisit visit)
        {
            visit.departing = true;
            IEnumerable<Pawn> stranded = visit.passengers.Concat(visit.lord?.ownedPawns ?? Enumerable.Empty<Pawn>()).Distinct()
                .Where(p => StillVisiting(visit, p) && p.Spawned && p.Map == visit.map && !p.Downed).ToList();
            foreach (Pawn pawn in stranded)
            {
                pawn.ExitMap(false, Rot4.Invalid);
            }
            return Depart(visit);
        }

        // 내린 배는 모두 떠나게 한다. 아직 내려오는 중인 배가 있으면 false를 돌려주고 다음에 다시 본다.
        public static bool Depart(ShuttleTraderVisit visit)
        {
            bool done = true;
            foreach (TransportShip ship in visit.AllShips)
            {
                if (ship.Disposed || ship.curJob is ShipJob_FlyAway)
                {
                    continue;
                }
                if (ship.ShipExistsAndIsSpawned)
                {
                    ShipJob_FlyAway fly = (ShipJob_FlyAway)ShipJobMaker.MakeShipJob(ShipJobDefOf.FlyAway);
                    fly.dropMode = TransportShipDropMode.None;
                    ship.ForceJob(fly);
                }
                else if (ship.curJob is ShipJob_Arrive)
                {
                    done = false;
                }
            }
            return done;
        }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref visits, "visits", LookMode.Deep);
            Scribe_Collections.Look(ref nextVisitTick, "nextVisitTick", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref nextVisitorTick, "nextVisitorTick", LookMode.Value, LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                visits ??= new List<ShuttleTraderVisit>();
                nextVisitTick ??= new Dictionary<int, int>();
                nextVisitorTick ??= new Dictionary<int, int>();
            }
        }
    }

    // 왕복선으로 온 무리의 행동. 떠나는 단계면 Leaving이다(방문 관리가 다 탔는지 본다).
    public interface IShuttleLordJob
    {
        bool Leaving { get; }
    }
}
