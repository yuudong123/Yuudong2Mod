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
    public static class ShuttleTraderUtility
    {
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

        private static readonly AccessTools.FieldRef<TransportShip, List<ShipJob>> ShipJobs = AccessTools.FieldRefAccess<TransportShip, List<ShipJob>>("shipJobs");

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
                        || ship.ShipExistsAndIsSpawned || ShipJobs(ship).Count > 0)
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
            return map != null && map.Tile.Valid && map.Tile.LayerDef.isSpace;
        }

        public static bool Applies(Map map)
        {
            return Active && map != null && map.IsPlayerHome && InSpace(map);
        }

        public static bool CanSendShuttleTrader(Faction f)
        {
            return f != null && !f.IsPlayer && !f.defeated && !f.temporary && !f.Hidden && !f.HostileTo(Faction.OfPlayer)
                && f.def.humanlikeFaction && f.def.techLevel >= TechLevel.Industrial && !f.def.caravanTraderKinds.NullOrEmpty()
                && f.def.pawnGroupMakers != null && f.def.pawnGroupMakers.Any(m => m.kindDef == PawnGroupKindDefOf.Trader);
        }

        public static bool CanSendVisitors(Faction f)
        {
            return f != null && !f.IsPlayer && !f.defeated && !f.temporary && !f.Hidden && !f.HostileTo(Faction.OfPlayer)
                && f.def.humanlikeFaction && f.def.techLevel >= TechLevel.Industrial
                && f.def.pawnGroupMakers != null && f.def.pawnGroupMakers.Any(m => m.kindDef == PawnGroupKindDefOf.Peaceful);
        }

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

            TransportShip passengerShip = TransportShipMaker.MakeTransportShip(TransportShipDefOf.Ship_Shuttle, passengers.Cast<Thing>().Concat(inPassengerShip));
            Secure(passengerShip, parms.faction);
            passengerShip.ArriveAt(landing, map.Parent);
            ShipJob_Unload unload = (ShipJob_Unload)ShipJobMaker.MakeShipJob(ShipJobDefOf.Unload);
            unload.dropMode = TransportShipDropMode.PawnsOnly;
            passengerShip.AddJob(unload);
            passengerShip.AddJob(WaitJob());

            ShuttleTraderVisit visit = new ShuttleTraderVisit
            {
                map = map,
                faction = parms.faction,
                passengerShip = passengerShip,
                passengers = passengers,
                startTick = Find.TickManager.TicksGame,
            };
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
            TransportShip passengerShip = TransportShipMaker.MakeTransportShip(TransportShipDefOf.Ship_Shuttle, passengers);
            Secure(passengerShip, parms.faction);
            passengerShip.ArriveAt(landing, map.Parent);
            ShipJob_Unload unload = (ShipJob_Unload)ShipJobMaker.MakeShipJob(ShipJobDefOf.Unload);
            unload.dropMode = TransportShipDropMode.PawnsOnly;
            passengerShip.AddJob(unload);
            passengerShip.AddJob(WaitJob());
            GameComponent_ShuttleTraders.Instance?.visits.Add(new ShuttleTraderVisit
            {
                map = map,
                faction = parms.faction,
                passengerShip = passengerShip,
                passengers = passengers,
                startTick = Find.TickManager.TicksGame,
                visitors = true,
            });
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
            if (now % StuckGuestInterval == 0)
            {
                foreach (Map map in Find.Maps)
                {
                    if (ShuttleTraderUtility.InSpace(map))
                    {
                        ShuttleTraderUtility.SendHomeStuckGuests(map);
                    }
                }
            }
            if (now % GenDate.TicksPerDay == 0)
            {
                nextVisitTick.RemoveAll(e => !Find.Maps.Any(m => m.uniqueID == e.Key));
                nextVisitorTick.RemoveAll(e => !Find.Maps.Any(m => m.uniqueID == e.Key));
            }
            foreach (Map map in Find.Maps)
            {
                if (!ShuttleTraderUtility.Applies(map))
                {
                    continue;
                }
                if (!nextVisitTick.TryGetValue(map.uniqueID, out int due))
                {
                    nextVisitTick[map.uniqueID] = now + RandomInterval();
                    continue;
                }
                if (now < due)
                {
                    continue;
                }
                if (!ShuttleTraderUtility.CanVisitNow(map))
                {
                    nextVisitTick[map.uniqueID] = now + GenDate.TicksPerHour;
                    continue;
                }
                nextVisitTick[map.uniqueID] = now + RandomInterval();
                ShuttleTraderUtility.StartVisit(map, new IncidentParms { target = map, forced = true }, out string report);
                if (Prefs.DevMode)
                {
                    Log.Message("[Yuudong2Mod] " + report);
                }
            }
            foreach (Map map in Find.Maps)
            {
                if (!ShuttleTraderUtility.Applies(map))
                {
                    continue;
                }
                if (!nextVisitorTick.TryGetValue(map.uniqueID, out int due))
                {
                    nextVisitorTick[map.uniqueID] = now + RandomVisitorInterval();
                    continue;
                }
                if (now < due)
                {
                    continue;
                }
                if (!ShuttleTraderUtility.CanVisitNow(map))
                {
                    nextVisitorTick[map.uniqueID] = now + GenDate.TicksPerHour;
                    continue;
                }
                nextVisitorTick[map.uniqueID] = now + RandomVisitorInterval();
                ShuttleTraderUtility.StartVisitors(map, new IncidentParms { target = map, forced = true }, out string report);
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
                List<Pawn> alive = visit.passengers.Where(p => !p.Destroyed && !p.Dead).ToList();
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

        // 방문을 끝낸다: 배에 타지 못하고 맵에 남은 상단원(왕복선이 부서졌거나 너무 오래 머문 경우)은 맵을 떠난 것으로 치우고, 배를 모두 보낸다.
        public static bool Finish(ShuttleTraderVisit visit)
        {
            visit.departing = true;
            IEnumerable<Pawn> stranded = visit.passengers.Concat(visit.lord?.ownedPawns ?? Enumerable.Empty<Pawn>()).Distinct()
                .Where(p => p.Spawned && !p.Dead && p.Map == visit.map).ToList();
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

    // 바닐라 방문객 행동(머물다가 선물을 주고 떠남)을 따르되, 떠날 때는 맵 가장자리 대신 왕복선에 탄다.
    public class LordJob_ShuttleVisit : LordJob, IShuttleLordJob
    {
        private Faction faction;
        private IntVec3 chillSpot;
        private Thing shuttle;

        public LordJob_ShuttleVisit()
        {
        }

        public LordJob_ShuttleVisit(Faction faction, IntVec3 chillSpot, Thing shuttle)
        {
            this.faction = faction;
            this.chillSpot = chillSpot;
            this.shuttle = shuttle;
        }

        public bool Leaving => lord?.CurLordToil is LordToil_EnterShuttleOrLeave || lord?.CurLordToil is LordToil_ExitMap;

        public override StateGraph CreateGraph()
        {
            StateGraph graph = new StateGraph();
            LordToil_Travel travel = new LordToil_Travel(chillSpot);
            graph.StartingToil = travel;
            LordToil_DefendPoint stay = new LordToil_DefendPoint(chillSpot);
            graph.AddToil(stay);
            LordToil leave = LordJob_ShuttleTrade.LeaveToil(shuttle);
            graph.AddToil(leave);

            Transition arrived = new Transition(travel, stay);
            arrived.AddTrigger(new Trigger_Memo("TravelArrived"));
            graph.AddTransition(arrived);

            Transition done = new Transition(stay, leave);
            done.AddTrigger(new Trigger_TicksPassed(DebugSettings.instantVisitorsGift ? 0 : Rand.Range(8000, 22000)));
            done.AddPreAction(new TransitionAction_Message("VisitorsLeaving".Translate(faction.Name)));
            done.AddPreAction(new TransitionAction_CheckGiveGift());
            done.AddPreAction(new TransitionAction_Custom(() => LordJob_ShuttleTrade.InitiateLoading(shuttle, lord)));
            done.AddPostAction(new TransitionAction_WakeAll());
            graph.AddTransition(done);

            Transition flee = new Transition(stay, leave);
            flee.AddSource(travel);
            flee.AddTrigger(new Trigger_BecamePlayerEnemy());
            flee.AddTrigger(new Trigger_FractionPawnsLost(0.3f));
            flee.AddPreAction(new TransitionAction_Custom(() => LordJob_ShuttleTrade.InitiateLoading(shuttle, lord)));
            flee.AddPostAction(new TransitionAction_WakeAll());
            flee.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(flee);
            return graph;
        }

        public override void ExposeData()
        {
            Scribe_References.Look(ref faction, "faction");
            Scribe_Values.Look(ref chillSpot, "chillSpot");
            Scribe_References.Look(ref shuttle, "shuttle");
        }
    }

    // 바닐라 상단 행동(이동, 머물며 거래, 공격받으면 방어)을 따르되, 떠날 때는 맵 가장자리 대신 왕복선에 탄다.
    // 바닐라의 "상단과 거래 중인 무리" 판정을 그대로 받도록 LordJob_TradeWithColony를 잇는다.
    public class LordJob_ShuttleTrade : LordJob_TradeWithColony, IShuttleLordJob
    {
        // 부모의 faction·chillSpot은 private이라 여기서도 따로 들고 따로 저장한다.
        private Faction faction;
        private IntVec3 chillSpot;
        private Thing shuttle;
        private List<Thing> ships = new List<Thing>();

        public LordJob_ShuttleTrade()
        {
        }

        public LordJob_ShuttleTrade(Faction faction, IntVec3 chillSpot, Thing shuttle, List<Thing> ships) : base(faction, chillSpot)
        {
            this.faction = faction;
            this.chillSpot = chillSpot;
            this.shuttle = shuttle;
            this.ships = ships;
        }

        public IEnumerable<Thing> Ships => ships ?? Enumerable.Empty<Thing>();

        // 상품을 실은 배의 칸(화물선 먼저, 화물선이 못 내렸을 때는 왕복선).
        public IEnumerable<ThingOwner> Holds()
        {
            if (ships == null)
            {
                yield break;
            }
            for (int i = 0; i < ships.Count; i++)
            {
                Thing ship = ships[i];
                CompTransporter transporter = ship == null || ship.Destroyed ? null : ship.TryGetComp<CompTransporter>();
                if (transporter != null)
                {
                    yield return transporter.innerContainer;
                }
            }
        }

        public IEnumerable<Thing> Goods()
        {
            foreach (ThingOwner hold in Holds())
            {
                for (int i = 0; i < hold.Count; i++)
                {
                    if (!(hold[i] is Pawn))
                    {
                        yield return hold[i];
                    }
                }
            }
        }

        public bool Leaving => lord?.CurLordToil is LordToil_EnterShuttleOrLeave || lord?.CurLordToil is LordToil_ExitMap;

        public override StateGraph CreateGraph()
        {
            Pawn trader = TraderCaravanUtility.FindTrader(lord);
            StateGraph graph = new StateGraph();
            LordToil_Travel travel = new LordToil_Travel(chillSpot);
            graph.StartingToil = travel;
            LordToil defend = DefendToil(null);
            graph.AddToil(defend);
            LordToil chill = DefendToil(chillSpot);
            graph.AddToil(chill);
            LordToil leave = LeaveToil(shuttle);
            graph.AddToil(leave);

            Transition harmed = new Transition(travel, defend);
            harmed.AddTrigger(new Trigger_PawnHarmed());
            harmed.AddPreAction(new TransitionAction_SetDefendTrader());
            harmed.AddPostAction(new TransitionAction_WakeAll());
            harmed.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(harmed);

            Transition calm = new Transition(defend, travel);
            calm.AddTrigger(new Trigger_TicksPassedWithoutHarm(1200));
            graph.AddTransition(calm);

            Transition arrived = new Transition(travel, chill);
            arrived.AddTrigger(new Trigger_Memo("TravelArrived"));
            graph.AddTransition(arrived);

            Transition done = new Transition(chill, leave);
            done.AddTrigger(new Trigger_TicksPassed(DebugSettings.instantVisitorsGift ? 0 : Rand.Range(27000, 45000)));
            done.AddPreAction(new TransitionAction_CheckGiveGift());
            done.AddPreAction(new TransitionAction_Message("Yuudong2.ShuttleTrader.Leaving".Translate(faction.Name)));
            done.AddPreAction(new TransitionAction_Custom(InitiateLoading));
            done.AddPostAction(new TransitionAction_WakeAll());
            graph.AddTransition(done);

            Transition dismissed = new Transition(chill, leave);
            dismissed.AddSource(travel);
            dismissed.AddTrigger(new Trigger_Custom(s => s.type == TriggerSignalType.Tick && ((trader?.mindState)?.traderDismissed ?? false)));
            dismissed.AddPreAction(new TransitionAction_Message("MessageTraderCaravanDismissed".Translate(faction.Name)));
            dismissed.AddPreAction(new TransitionAction_Custom(InitiateLoading));
            dismissed.AddPostAction(new TransitionAction_WakeAll());
            dismissed.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(dismissed);

            Transition flee = new Transition(chill, leave);
            flee.AddSources(travel, defend);
            flee.AddTrigger(new Trigger_ImportantTraderCaravanPeopleLost());
            flee.AddTrigger(new Trigger_BecamePlayerEnemy());
            flee.AddPreAction(new TransitionAction_Custom(InitiateLoading));
            flee.AddPostAction(new TransitionAction_WakeAll());
            flee.AddPostAction(new TransitionAction_EndAllJobs());
            graph.AddTransition(flee);
            return graph;
        }

        // 바닐라 상단의 "머물며 지키기" 단계는 internal이라 직접 만들 수 없다.
        private static readonly Type DefendTraderCaravanType = AccessTools.TypeByName("RimWorld.LordToil_DefendTraderCaravan");

        private static LordToil DefendToil(IntVec3? spot)
        {
            return spot.HasValue
                ? (LordToil)Activator.CreateInstance(DefendTraderCaravanType, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new object[] { spot.Value }, null)
                : (LordToil)Activator.CreateInstance(DefendTraderCaravanType, true);
        }

        // 불러온 뒤 왕복선이 없어졌으면(부서짐) 배에 탈 수 없으니 맵을 떠나려 한다. 우주에서 막히면 방문 관리가 맵 밖으로 데려간다.
        public static LordToil LeaveToil(Thing shuttle)
        {
            return shuttle != null && !shuttle.Destroyed
                ? new LordToil_EnterShuttleOrLeave(shuttle, LocomotionUrgency.Walk)
                : (LordToil)new LordToil_ExitMap(LocomotionUrgency.Walk);
        }

        public static void InitiateLoading(Thing shuttle, Lord lord)
        {
            CompTransporter transporter = shuttle?.TryGetComp<CompTransporter>();
            if (transporter != null && shuttle.Spawned && !transporter.LoadingInProgressOrReadyToLaunch)
            {
                TransporterUtility.InitiateLoading(Gen.YieldSingle(transporter));
            }
            ShuttleTraderUtility.RequireLordPawns(shuttle, lord);
        }

        private void InitiateLoading()
        {
            InitiateLoading(shuttle, lord);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref faction, "shuttleFaction");
            Scribe_Values.Look(ref chillSpot, "shuttleChillSpot");
            Scribe_References.Look(ref shuttle, "shuttle");
            Scribe_Collections.Look(ref ships, "ships", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                ships ??= new List<Thing>();
                ships.RemoveAll(t => t == null);
            }
        }
    }

    // 화물선에 실린 물건도 상인의 상품이다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch(typeof(Pawn_TraderTracker), nameof(Pawn_TraderTracker.Goods), MethodType.Getter)]
    internal static class Pawn_TraderTracker_Goods_ShuttleTraders_Patch
    {
        private static readonly AccessTools.FieldRef<Pawn_TraderTracker, Pawn> PawnRef = AccessTools.FieldRefAccess<Pawn_TraderTracker, Pawn>("pawn");

        private static void Postfix(Pawn_TraderTracker __instance, ref IEnumerable<Thing> __result)
        {
            // 거래하러 걸어가는 동안 매 틱 불리므로 복사하지 않고 이어 붙이기만 한다.
            if (PawnRef(__instance)?.GetLord()?.LordJob is LordJob_ShuttleTrade job)
            {
                __result = __result.Concat(job.Goods());
            }
        }
    }

    // 플레이어가 판 물건은 화물선에 싣는다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch(typeof(Pawn_TraderTracker), "AddThingToRandomInventory")]
    internal static class Pawn_TraderTracker_AddThingToRandomInventory_ShuttleTraders_Patch
    {
        private static readonly AccessTools.FieldRef<Pawn_TraderTracker, Pawn> PawnRef = AccessTools.FieldRefAccess<Pawn_TraderTracker, Pawn>("pawn");

        private static bool Prefix(Pawn_TraderTracker __instance, Thing thing)
        {
            Pawn pawn = PawnRef(__instance);
            ThingOwner hold = pawn == null ? null : ShuttleTraderUtility.CargoHolds(pawn).FirstOrDefault();
            if (hold == null)
            {
                return true;
            }
            if (!hold.TryAdd(thing, true))
            {
                thing.Destroy();
            }
            return false;
        }
    }

    // 화물선에서 산 물건은 배(지나갈 수 없는 건물) 옆이 아니라 상인 옆에 내려놓는다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch(typeof(Pawn_TraderTracker), nameof(Pawn_TraderTracker.GiveSoldThingToPlayer))]
    internal static class Pawn_TraderTracker_GiveSoldThingToPlayer_ShuttleTraders_Patch
    {
        private static readonly AccessTools.FieldRef<Pawn_TraderTracker, Pawn> PawnRef = AccessTools.FieldRefAccess<Pawn_TraderTracker, Pawn>("pawn");

        private static bool Prefix(Pawn_TraderTracker __instance, Thing toGive, int countToGive, Pawn playerNegotiator)
        {
            Pawn pawn = PawnRef(__instance);
            if (toGive is Pawn || pawn == null || !pawn.Spawned || !ShuttleTraderUtility.CargoHolds(pawn).Any(h => h.Contains(toGive)))
            {
                return true;
            }
            Thing thing = toGive.SplitOff(countToGive);
            thing.PreTraded(TradeAction.PlayerBuys, playerNegotiator, pawn);
            if (GenPlace.TryPlaceThing(thing, pawn.Position, pawn.Map, ThingPlaceMode.Near))
            {
                pawn.GetLord()?.extraForbiddenThings.Add(thing);
            }
            else
            {
                Log.Error("[Yuudong2Mod] 왕복선 상단: 산 물건 " + thing + "을(를) " + pawn.Position + " 근처에 놓지 못했습니다.");
                thing.Destroy();
            }
            return false;
        }
    }

    // 통신기 상단 요청이나 다른 곳에서 우주 정착지로 바닐라 상단을 부르면 왕복선 상단으로 바꿔 보낸다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch(typeof(IncidentWorker_TraderCaravanArrival), "TryExecuteWorker")]
    internal static class IncidentWorker_TraderCaravanArrival_TryExecuteWorker_ShuttleTraders_Patch
    {
        [HarmonyPriority(Priority.First)]
        private static bool Prefix(IncidentWorker_TraderCaravanArrival __instance, IncidentParms parms, ref bool __result)
        {
            if (__instance.GetType() != typeof(IncidentWorker_TraderCaravanArrival) || !(parms.target is Map map) || !ShuttleTraderUtility.Applies(map))
            {
                return true;
            }
            // 다른 상단이 와 있거나 적이 있으면 한 시간 뒤로 미룬다(요청한 상단을 잃지 않게).
            if (!ShuttleTraderUtility.CanVisitNow(map))
            {
                Find.Storyteller.incidentQueue.Add(IncidentDefOf.TraderCaravanArrival, Find.TickManager.TicksGame + GenDate.TicksPerHour, parms);
                __result = true;
                return false;
            }
            __result = ShuttleTraderUtility.StartVisit(map, parms, out string report);
            if (Prefs.DevMode)
            {
                Log.Message("[Yuudong2Mod] " + report);
            }
            return false;
        }
    }

    // 통신기 상단 요청은 바깥 온도(-75도)를 보고 막는다. 우주 정착지에서는 왕복선으로 오므로 온도를 보지 않는다.
    // 군사 지원 요청도 같은 온도 검사로 막힌다. 지원군은 드롭 포드로 오므로 우주에서도 부를 수 있게 한다.
    [HarmonyPatchCategory(Features.ShuttleTraders)]
    [HarmonyPatch]
    internal static class FactionDialogMaker_RequestTraderOption_ShuttleTraders_Patch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(FactionDialogMaker), "RequestTraderOption");
            yield return AccessTools.Method(typeof(FactionDialogMaker), "RequestMilitaryAidOption");
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, MethodBase original)
        {
            MethodInfo seasonal = AccessTools.PropertyGetter(typeof(MapTemperature), nameof(MapTemperature.SeasonalTemp));
            MethodInfo replacement = AccessTools.Method(typeof(ShuttleTraderUtility), nameof(ShuttleTraderUtility.SeasonalTempForRequest));
            bool done = false;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(seasonal))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                    done = true;
                }
                yield return instruction;
            }
            if (!done)
            {
                Log.Error($"[Yuudong2Mod] 우주 정착지 방문: 통신기 요청(FactionDialogMaker.{original.Name})에서 온도 검사를 찾지 못했습니다. 우주 정착지에서는 이 요청을 할 수 없습니다.");
            }
        }
    }
}
