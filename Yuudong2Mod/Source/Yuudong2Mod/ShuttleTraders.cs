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
    // 우주 정착지 왕복선 상단.
    // 바닐라 상단은 궤도 층에 올 수 없다(궤도는 허용된 사건만 일어나고, 통신기 요청은 -75도라 막힌다).
    // 상인과 호위는 바닐라 왕복선 한 대를 타고, 상품은 큰 화물 왕복선에 실려 온다. 상품 무게가 많을수록 화물선이 여러 대 온다.
    // 왕복선은 바닐라 왕복선 착륙 자리 판단으로 내리고, 화물선은 그 근처 빈자리에 내린다.
    // 상단은 걸어 나와 상단 도착 지점(없으면 바닐라 자리)에 머물며 거래하고, 다시 왕복선에 타면 화물선과 함께 떠난다.
    // 상품은 화물선에 실린 채 거래 창에 나오고, 산 물건은 상인 옆에 내려지고, 판 물건은 화물선에 실린다.
    // 짐 동물과 판매용 동물은 진공에서 살 수 없어 데려오지 않는다. 사람은 바닐라가 진공복을 입혀 보낸다.
    // 방문객도 같은 왕복선으로 오가고(화물선 없이), 통신기 군사 지원 요청이 우주에서도 되며, 바닐라가 우주에서도 받아도 된다고 표시해 둔 퀘스트 몇 개를 궤도 층에도 연다.
    // 우주 맵은 가장자리가 지나갈 수 없는 우주라 걸어서 떠날 수 없으므로, 떠나려다 막힌 비적대 무리는 맵 밖으로 데려간다.
    internal static class TransportShipAccess
    {
        internal static readonly AccessTools.FieldRef<TransportShip, List<ShipJob>> Jobs =
            AccessTools.FieldRefAccess<TransportShip, List<ShipJob>>("shipJobs");
    }

    public static class ShuttleTraderUtility
    {
        internal static readonly AccessTools.FieldRef<Pawn_TraderTracker, Pawn> PawnRef = AccessTools.FieldRefAccess<Pawn_TraderTracker, Pawn>("pawn");

        public const int MinIntervalDays = 4;
        public const int MaxIntervalDays = 8;
        public const int MinVisitorIntervalDays = 5;
        public const int MaxVisitorIntervalDays = 10;

        // 바닐라가 우주에서도 받아도 된다고(everAcceptableInSpace) 표시했지만 궤도 층 허용 목록에 없어 우주 정착지에는 안 오는 퀘스트.
        // 교역 요청도 그렇게 표시돼 있지만 궤도에서는 가까운 지상 정착지를 찾지 못해 만들어지지 않으므로 넣지 않는다.
        public static readonly string[] SpaceQuests = { "OpportunitySite_BanditCamp", "Mission_BanditCamp", "PollutionDump" };

        // 성물 찾기(이념)가 우주 정착지에도 내주는 하위 임무 가운데 왕복선이 데리러 오는 것.
        // 바닐라는 우주에서 받을 수 있다고 표시하지 않아서, 받으면 왕복선을 보낼 맵을 못 찾고 오류로 끝나 왕복선이 오지 않는다.
        // 같은 방식인 로열티 산적 기지 임무(Mission_BanditCamp)는 우주에서도 받을 수 있게 표시돼 있으므로 똑같이 맞춘다.
        public static readonly string[] SpaceMissions = { "AncientComplex_Mission" };

        public static void ApplyDefPatches()
        {
            foreach (string name in SpaceQuests)
            {
                QuestScriptDef quest = DefDatabase<QuestScriptDef>.GetNamedSilentFail(name);
                if (quest != null && quest.everAcceptableInSpace && quest.layerWhitelist.NullOrEmpty())
                {
                    quest.canOccurOnAllPlanetLayers = true;
                }
            }

            foreach (string name in SpaceMissions)
            {
                QuestScriptDef quest = DefDatabase<QuestScriptDef>.GetNamedSilentFail(name);
                if (quest != null && quest.layerWhitelist.NullOrEmpty() && !quest.neverPossibleInSpace)
                {
                    quest.everAcceptableInSpace = true;
                }
            }
        }

        // 위 임무를 이 수정 전에 받아 왕복선 도착 지시가 오류로 끝난 퀘스트는, 불러올 때 그 지시를 한 번 다시 보낸다.
        // 받는 순간(퀘스트 시작 신호)에 내려야 했던 도착 지시 가운데 배가 아직 아무 일도 받지 않은 것만 고른다(배는 시작됨으로 표시돼 있어도 할 일이 비어 있다).
        public static int ResendFailedMissionShuttles()
        {
            int resent = 0;
            foreach (Quest quest in Find.QuestManager.QuestsListForReading)
            {
                if (quest.State != QuestState.Ongoing || quest.root == null || !SpaceMissions.Contains(quest.root.defName))
                {
                    continue;
                }

                foreach (RimWorld.QuestGen.QuestPart_AddShipJob_Arrive part in quest.PartsListForReading.OfType<RimWorld.QuestGen.QuestPart_AddShipJob_Arrive>().ToList())
                {
                    TransportShip ship = part.transportShip;
                    if (part.inSignal != quest.InitiateSignal || ship == null || ship.Disposed || ship.curJob != null
                        || ship.ShipExistsAndIsSpawned || TransportShipAccess.Jobs(ship).Count > 0)
                    {
                        continue;
                    }

                    // 실패할 때 바닐라가 내릴 맵을 null로 지워 두었다. 그대로 다시 보내면 바닐라가 받을 수 있는 정착지 맵을 다시 찾는다.
                    if (part.mapOfPawn == null && (part.mapParent == null || !part.mapParent.HasMap) && quest.TryFindNewSuitableMapParentForRetarget() == null)
                    {
                        continue;
                    }

                    part.Notify_QuestSignalReceived(new Signal(part.inSignal));
                    resent++;
                    Log.Message($"[Yuudong2Mod] ShuttleTraders: sent the missing shuttle for the quest '{quest.name}' that was accepted in space.");
                }
            }

            return resent;
        }

        public static ThingDef CargoShuttleDef => DefDatabase<ThingDef>.GetNamedSilentFail("Yuudong2_CargoShuttle");

        public static TransportShipDef CargoShipDef => DefDatabase<TransportShipDef>.GetNamedSilentFail("Yuudong2_Ship_CargoShuttle");

        // 화물선 한 대가 싣는 무게: 화물선 정의(Defs/ShuttleTraders.xml)의 massCapacity.
        public static float CargoCapacity => CargoShuttleDef?.GetCompProperties<CompProperties_Transporter>()?.massCapacity ?? 40000f;

        public static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.ShuttleTraders) && ModsConfig.RoyaltyActive && ModsConfig.OdysseyActive
            && CargoShipDef != null && TransportShipDefOf.Ship_Shuttle != null;

        public static bool InSpace(Map map)
        {
            return SpaceQuestUtility.InSpace(map);
        }

        public static bool Applies(Map map)
        {
            return Active && map != null && map.IsPlayerHome && InSpace(map);
        }

        private static bool CanSendGroup(Faction f, PawnGroupKindDef kind)
        {
            return f != null && !f.IsPlayer && !f.defeated && !f.temporary && !f.Hidden && !f.HostileTo(Faction.OfPlayer)
                && f.def.humanlikeFaction && f.def.techLevel >= TechLevel.Industrial
                && f.def.pawnGroupMakers != null && f.def.pawnGroupMakers.Any(m => m.kindDef == kind);
        }

        public static bool CanSendShuttleTrader(Faction f)
        {
            return CanSendGroup(f, PawnGroupKindDefOf.Trader) && !f.def.caravanTraderKinds.NullOrEmpty();
        }

        public static bool CanSendVisitors(Faction f) => CanSendGroup(f, PawnGroupKindDefOf.Peaceful);

        // 다른 상단이 와 있거나 맵에 적이 있으면 지금은 보내지 않는다.
        public static bool CanVisitNow(Map map)
        {
            GameComponent_ShuttleTraders comp = GameComponent_ShuttleTraders.Instance;
            return (comp == null || !comp.visits.Any(v => v.map == map)) && !GenHostility.AnyHostileActiveThreatToPlayer(map, countDormantPawnsAsHostile: true);
        }

        private static readonly MethodInfo TraderKindCommonality = AccessTools.Method(typeof(IncidentWorker_TraderCaravanArrival), "TraderKindCommonality");
        private static readonly MethodInfo ResolveParmsPoints = AccessTools.Method(typeof(IncidentWorker_TraderCaravanArrival), "ResolveParmsPoints");
        private static readonly MethodInfo ResolveVisitorPoints = AccessTools.Method(typeof(IncidentWorker_VisitorGroup), "ResolveParmsPoints");

        private static float Commonality(TraderKindDef kind, Map map, Faction faction)
        {
            return (float)TraderKindCommonality.Invoke(IncidentDefOf.TraderCaravanArrival.Worker, new object[] { kind, map, faction });
        }

        // 바닐라가 정하는 것(세력, 상단 종류, 호위 점수)을 채운다. 세력·종류가 정해져 와도(통신기 요청) 그대로 쓴다.
        public static bool TryResolve(IncidentParms parms, Map map)
        {
            parms.target = map;
            if (parms.faction == null)
            {
                List<Faction> candidates = Find.FactionManager.AllFactionsListForReading
                    .Where(f => CanSendShuttleTrader(f) && f.def.caravanTraderKinds.Any(k => Commonality(k, map, f) > 0f)).ToList();
                if (!candidates.TryRandomElement(out parms.faction))
                {
                    return false;
                }
            }
            if (parms.faction.HostileTo(Faction.OfPlayer))
            {
                return false;
            }
            if (parms.traderKind == null && !parms.faction.def.caravanTraderKinds.TryRandomElementByWeight(k => Commonality(k, map, parms.faction), out parms.traderKind))
            {
                return false;
            }
            ResolveParmsPoints.Invoke(IncidentDefOf.TraderCaravanArrival.Worker, new object[] { parms });
            return true;
        }

        public static float Mass(Thing thing)
        {
            return thing.GetStatValue(StatDefOf.Mass) * thing.stackCount;
        }

        public static int CargoShipCount(float mass)
        {
            return Mathf.Max(1, Mathf.CeilToInt(mass / CargoCapacity));
        }

        // 화물선이 내릴 자리: 왕복선 근처, 지붕·건물·물건이 없고, 서로 겹치지 않으며, 왕복선에서 걸어갈 수 있는 곳.
        public static bool TryFindCargoSpot(Map map, IntVec3 near, List<CellRect> taken, out IntVec3 result)
        {
            IntVec2 size = CargoShuttleDef.Size;
            bool Valid(IntVec3 c)
            {
                CellRect rect = GenAdj.OccupiedRect(c, Rot4.North, size).ExpandedBy(1);
                if (taken.Any(r => r.Overlaps(rect)))
                {
                    return false;
                }
                foreach (IntVec3 cell in rect)
                {
                    if (!cell.InBounds(map) || !cell.Standable(map) || cell.Fogged(map) || cell.Roofed(map) || cell.GetEdifice(map) != null || cell.GetFirstItem(map) != null
                        || !cell.GetTerrain(map).affordances.Contains(TerrainAffordanceDefOf.Light))
                    {
                        return false;
                    }
                }
                return map.reachability.CanReach(c, near, PathEndMode.Touch, TraverseParms.For(TraverseMode.PassDoors));
            }
            foreach (int radius in new[] { 12, 25, 45 })
            {
                if (CellFinder.TryFindRandomCellNear(near, map, radius, Valid, out result))
                {
                    return true;
                }
            }
            result = IntVec3.Invalid;
            return false;
        }

        // 왕복선 상단을 보낸다. report에는 개발 모드 로그와 게임 테스트용 설명이 들어간다.
        public static bool StartVisit(Map map, IncidentParms parms, out string report)
        {
            if (!TryResolve(parms, map))
            {
                report = "no faction can send a shuttle trader";
                return false;
            }
            // 바닐라 상단 무리는 그 타일 생물군계에 짐 동물이 살 수 없으면 만들어지지 않는다(우주는 늘 그렇다). 타일 없이 만들고, 짐 동물은 아래에서 뺀다.
            PawnGroupMakerParms groupParms = IncidentParmsUtility.GetDefaultPawnGroupMakerParms(PawnGroupKindDefOf.Trader, parms, true);
            groupParms.tile = PlanetTile.Invalid;
            List<Pawn> generated = PawnGroupMakerUtility.GeneratePawns(groupParms, false).ToList();
            List<Pawn> passengers = new List<Pawn>();
            List<Thing> goods = new List<Thing>();
            foreach (Pawn pawn in generated)
            {
                TraderCaravanRole role = pawn.GetTraderCaravanRole();
                if (role == TraderCaravanRole.Carrier || !pawn.RaceProps.Humanlike)
                {
                    if (role == TraderCaravanRole.Carrier)
                    {
                        goods.AddRange(pawn.inventory.innerContainer.ToList());
                        pawn.inventory.innerContainer.Clear();
                    }
                    Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Discard);
                    continue;
                }
                EnsureVacuumGear(pawn, map.Tile);
                if (pawn.needs?.food != null)
                {
                    pawn.needs.food.CurLevel = pawn.needs.food.MaxLevel;
                }
                passengers.Add(pawn);
            }
            Pawn trader = passengers.FirstOrDefault(p => p.TraderKind != null);
            if (trader == null)
            {
                foreach (Pawn pawn in passengers)
                {
                    Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Discard);
                }
                report = $"no trader generated: {parms.faction?.Name} {parms.traderKind?.defName} {parms.points:F0} points, generated {generated.Count}: "
                    + string.Join(", ", generated.Select(p => $"{p.kindDef.defName} {p.GetTraderCaravanRole()} trader {p.TraderKind?.defName ?? "-"}"));
                return false;
            }
            // 짐 동물이 없으면 바닐라는 상품을 상인 소지품에 넣는다. 그것도 화물선으로 옮긴다(상인이 직접 쓰는 물건은 남긴다).
            foreach (Thing thing in trader.inventory.innerContainer.ToList())
            {
                if (!trader.inventory.NotForSale(thing))
                {
                    trader.inventory.innerContainer.Remove(thing);
                    goods.Add(thing);
                }
            }

            IntVec3 landing = DropCellFinder.GetBestShuttleLandingSpot(map, parms.faction);
            List<CellRect> taken = new List<CellRect> { GenAdj.OccupiedRect(landing, Rot4.North, ThingDefOf.Shuttle.Size).ExpandedBy(1) };
            float mass = goods.Sum(Mass);
            int wanted = CargoShipCount(mass);
            List<IntVec3> cargoSpots = new List<IntVec3>();
            for (int i = 0; i < wanted; i++)
            {
                if (!TryFindCargoSpot(map, landing, taken, out IntVec3 spot))
                {
                    break;
                }
                cargoSpots.Add(spot);
                taken.Add(GenAdj.OccupiedRect(spot, Rot4.North, CargoShuttleDef.Size).ExpandedBy(1));
            }

            // 화물선마다 무게가 고르게 나누어지도록, 무거운 묶음부터 가장 가벼운 배에 싣는다.
            List<List<Thing>> loads = cargoSpots.Select(_ => new List<Thing>()).ToList();
            List<float> loadMass = cargoSpots.Select(_ => 0f).ToList();
            List<Thing> inPassengerShip = new List<Thing>();
            foreach (Thing thing in goods.OrderByDescending(Mass))
            {
                if (loads.Count == 0)
                {
                    inPassengerShip.Add(thing);
                    continue;
                }
                int lightest = loadMass.IndexOf(loadMass.Min());
                loads[lightest].Add(thing);
                loadMass[lightest] += Mass(thing);
            }

            ShuttleTraderVisit visit = Arrive(map, parms.faction, landing, passengers, passengers.Cast<Thing>().Concat(inPassengerShip), false);
            for (int i = 0; i < cargoSpots.Count; i++)
            {
                TransportShip cargo = TransportShipMaker.MakeTransportShip(CargoShipDef, loads[i]);
                Secure(cargo, parms.faction);
                cargo.ArriveAt(cargoSpots[i], map.Parent);
                cargo.AddJob(WaitJob());
                visit.cargoShips.Add(cargo);
            }
            GameComponent_ShuttleTraders.Instance?.visits.Add(visit);
            report = $"shuttle trader {parms.traderKind.label} from {parms.faction.Name}: {passengers.Count} passengers, {goods.Count} stacks {mass:F0} kg in {cargoSpots.Count} cargo ship(s) (wanted {wanted}), {inPassengerShip.Count} stacks in the passenger shuttle";
            return true;
        }

        private static ShuttleTraderVisit Arrive(Map map, Faction faction, IntVec3 landing, List<Pawn> passengers, IEnumerable<Thing> contents, bool visitors)
        {
            TransportShip passengerShip = TransportShipMaker.MakeTransportShip(TransportShipDefOf.Ship_Shuttle, contents);
            Secure(passengerShip, faction);
            passengerShip.ArriveAt(landing, map.Parent);
            ShipJob_Unload unload = (ShipJob_Unload)ShipJobMaker.MakeShipJob(ShipJobDefOf.Unload);
            unload.dropMode = TransportShipDropMode.PawnsOnly;
            passengerShip.AddJob(unload);
            passengerShip.AddJob(WaitJob());

            return new ShuttleTraderVisit
            {
                map = map,
                faction = faction,
                passengerShip = passengerShip,
                passengers = passengers,
                visitors = visitors,
                startTick = Find.TickManager.TicksGame,
            };
        }

        // 왕복선 방문객을 보낸다. 바닐라 방문객 무리(평화적 무리)에서 사람만 태운다.
        public static bool StartVisitors(Map map, IncidentParms parms, out string report)
        {
            parms.target = map;
            if (parms.faction == null && !Find.FactionManager.AllFactionsListForReading.Where(CanSendVisitors).TryRandomElement(out parms.faction))
            {
                report = "no faction can send visitors";
                return false;
            }
            ResolveVisitorPoints.Invoke(IncidentDefOf.VisitorGroup.Worker, new object[] { parms });
            PawnGroupMakerParms groupParms = IncidentParmsUtility.GetDefaultPawnGroupMakerParms(PawnGroupKindDefOf.Peaceful, parms, true);
            groupParms.tile = PlanetTile.Invalid;
            List<Pawn> passengers = new List<Pawn>();
            foreach (Pawn pawn in PawnGroupMakerUtility.GeneratePawns(groupParms, false).ToList())
            {
                if (!pawn.RaceProps.Humanlike)
                {
                    Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Discard);
                    continue;
                }
                EnsureVacuumGear(pawn, map.Tile);
                passengers.Add(pawn);
            }
            if (passengers.Count == 0)
            {
                report = $"no visitors generated for {parms.faction.Name}";
                return false;
            }
            IntVec3 landing = DropCellFinder.GetBestShuttleLandingSpot(map, parms.faction);
            ShuttleTraderVisit visit = Arrive(map, parms.faction, landing, passengers, passengers, true);
            GameComponent_ShuttleTraders.Instance?.visits.Add(visit);
            report = $"shuttle visitors from {parms.faction.Name}: {passengers.Count} passengers";
            return true;
        }

        // 우주 맵의 비적대 무리가 떠나려는데(맵 가장자리로 가는 임무) 가장자리에 갈 수 없으면 맵 밖으로 데려간다. 타고 온 배로 돌아간 것으로 친다.
        public static int SendHomeStuckGuests(Map map)
        {
            int sent = 0;
            foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.ToList())
            {
                if (pawn.Faction == null || pawn.Faction.IsPlayer || pawn.HostileTo(Faction.OfPlayer) || pawn.IsPrisoner || pawn.Downed || pawn.GetLord() == null)
                {
                    continue;
                }
                string duty = pawn.mindState?.duty?.def?.defName;
                if (duty == null || duty.IndexOf("ExitMap", StringComparison.Ordinal) < 0 || pawn.CanReachMapEdge())
                {
                    continue;
                }
                pawn.ExitMap(false, Rot4.Invalid);
                sent++;
            }
            return sent;
        }

        public const float NeededVacuumResistance = 0.9f;

        // 타일 없이 만들어 진공복이 없을 수 있다. 우주 타일 기준으로 옷을 다시 골라 입히고, 그래도 모자라면(헬멧이 빠지는 등) 빠진 진공 장비를 더 입힌다.
        public static void EnsureVacuumGear(Pawn pawn, PlanetTile tile)
        {
            if (pawn.apparel == null || !pawn.ConcernedByVacuum || pawn.GetStatValue(StatDefOf.VacuumResistance) >= NeededVacuumResistance)
            {
                return;
            }
            PawnApparelGenerator.GenerateStartingApparelFor(pawn, new PawnGenerationRequest(pawn.kindDef, pawn.Faction, PawnGenerationContext.NonPlayer, tile));
            IEnumerable<ThingDef> gear = DefDatabase<ThingDef>.AllDefsListForReading
                .Where(d => d.IsApparel && d.apparel.canBeGeneratedToSatisfyVacuumResistance && d.equippedStatOffsets.GetStatOffsetFromList(StatDefOf.VacuumResistance) > 0f)
                .OrderByDescending(d => d.equippedStatOffsets.GetStatOffsetFromList(StatDefOf.VacuumResistance));
            foreach (ThingDef def in gear)
            {
                if (pawn.GetStatValue(StatDefOf.VacuumResistance) >= NeededVacuumResistance)
                {
                    break;
                }
                if (!pawn.apparel.CanWearWithoutDroppingAnything(def) || !ApparelUtility.HasPartsToWear(pawn, def))
                {
                    continue;
                }
                Apparel apparel = (Apparel)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
                if (EquipmentUtility.CanEquip(apparel, pawn))
                {
                    pawn.apparel.Wear(apparel, false);
                }
                else
                {
                    apparel.Destroy();
                }
            }
        }

        // 바닐라 왕복선은 태울 사람 목록에 있는 사람만 들인다. 상단 무리(나중에 산 노예 포함)를 목록에 넣는다.
        public static void RequireLordPawns(Thing shuttle, Lord lord)
        {
            CompShuttle comp = shuttle?.TryGetComp<CompShuttle>();
            if (comp == null || lord == null)
            {
                return;
            }
            foreach (Pawn pawn in lord.ownedPawns)
            {
                if (!comp.requiredPawns.Contains(pawn))
                {
                    comp.requiredPawns.Add(pawn);
                }
            }
        }

        // 내린 뒤 기다리는 동안. 바닐라 대기는 "왕복선 보내기" 버튼을 보여 주므로 끈다(버튼을 끄면 적재 버튼도 함께 숨는다).
        private static ShipJob_WaitForever WaitJob()
        {
            ShipJob_WaitForever wait = (ShipJob_WaitForever)ShipJobMaker.MakeShipJob(ShipJobDefOf.WaitForever);
            wait.showGizmos = false;
            return wait;
        }

        // 상단의 배를 플레이어가 다룰 수 없게 한다: 상단 세력의 배로 만들고(세력이 없는 왕복선은 바닐라가 플레이어 것처럼 다뤄 적재 버튼과 내용물 꺼내기가 나온다),
        // 기다리는 중이면 보내기 버튼을 끈다. 이 처리 전 버전에서 온 배도 고친다.
        public static void Secure(TransportShip ship, Faction faction)
        {
            if (ship?.shipThing == null)
            {
                return;
            }
            if (faction != null && ship.shipThing.Faction != faction)
            {
                ship.shipThing.SetFaction(faction);
            }
            if (ship.curJob is ShipJob_Wait wait)
            {
                wait.showGizmos = false;
            }
        }

        // 이 상인의 상품을 실은 배(화물선, 화물선이 못 내렸을 때는 왕복선).
        public static IEnumerable<ThingOwner> CargoHolds(Pawn trader)
        {
            return trader.GetLord()?.LordJob is LordJob_ShuttleTrade job ? job.Holds() : Enumerable.Empty<ThingOwner>();
        }

        public static float SeasonalTempForRequest(MapTemperature temperature)
        {
            Map map = TemperatureMapRef(temperature);
            return Applies(map) ? 21f : temperature.SeasonalTemp;
        }

        private static readonly AccessTools.FieldRef<MapTemperature, Map> TemperatureMapRef = AccessTools.FieldRefAccess<MapTemperature, Map>("map");
    }
}
