using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace Yuudong2Mod
{
    // 채굴 원정: 장거리 광물 탐색기가 찾은 광물 덩어리(PreciousLump 부지)나 궤도 탐색기가 찾은 자원 소행성을
    // 월드맵에서 우클릭하면, 쓸 수 있는 왕복선(오디세이 여객 왕복선처럼 연료로 나는 플레이어 왕복선)에 정착민 1명을 태워 보낸다.
    // - 갈 때는 왕복선 연료 탱크를 바닐라 발사와 같은 식으로 쓴다. 탱크가 모자라면 그만큼, 돌아올 때 쓸 화학연료는 통째로 창고에서 꺼내 싣는다.
    // - 도착하면 맵을 만들지 않고 채굴 야영지(월드 오브젝트)가 왕복선과 정착민을 맡아 두고, 채굴 시간이 지나면 캔 자원을 싣고 출발한 자리로 돌아온다.
    // - 싣는 양은 왕복선 적재량에서 정착민 1명 무게를 뺀 만큼(광맥이 그보다 작으면 광맥 전부). 남은 광맥은 다시 보낼 수 있고, 다 캐면 부지가 사라진다.
    // - 광맥 크기는 바닐라가 맵을 만들 때 쓰는 값과 같다(덩어리: 가치 3500~5000은, 소행성: 자원별 칸 수 범위). 칸당 산출량은 정착민의 채굴 산출량과 난이도 배율을 따른다.
    // - 채굴 시간은 바닐라 채굴 속도(곡괭이질 100틱마다 80 피해)로 계산한 시간에 운반·휴식 몫 50%를 더한다. 맵을 만들지 않으므로 부지의 위협(동물·기계 등)은 만나지 않는다.
    public static class MiningExpeditionUtility
    {
        private const float WorkOverheadFactor = 1.5f;
        private const float PickDamage = 80f;
        private const float TicksBetweenPicks = 100f;

        public static GameComponent_MiningExpedition Component => Current.Game?.GetComponent<GameComponent_MiningExpedition>();

        public class Deposit
        {
            public ThingDef mineable;
            public int totalCells;
        }

        // 원정 보낼 수 있는 곳이면 광맥(바위 종류, 전체 칸 수)을 돌려준다.
        public static Deposit DepositAt(WorldObject target)
        {
            if (target == null || !target.Spawned || (target is MapParent parent && parent.HasMap))
            {
                return null;
            }

            Rand.PushState(Gen.HashCombineInt(target.ID, 51783));
            try
            {
                if (target is Site site)
                {
                    SitePart part = site.parts?.FirstOrDefault(p => p.def.defName == "PreciousLump" || (p.def.tags != null && p.def.tags.Contains("PreciousLump")));
                    GenStep_PreciousLump genStep = DefDatabase<GenStepDef>.GetNamedSilentFail("PreciousLump")?.genStep as GenStep_PreciousLump;
                    if (part == null || genStep == null)
                    {
                        return null;
                    }

                    ThingDef mineable = part.parms.preciousLumpResources ?? genStep.mineables?.RandomElementWithFallback();
                    if (mineable?.building?.mineableThing == null)
                    {
                        return null;
                    }

                    float value = genStep.totalValueRange.RandomInRange;
                    int cells = Mathf.Max(Mathf.RoundToInt(value / (mineable.building.mineableYield * mineable.building.mineableThing.BaseMarketValue)), 1);
                    return new Deposit { mineable = mineable, totalCells = cells };
                }

                if (target is SpaceMapParent space && space.preciousResource?.building?.mineableThing != null)
                {
                    int cells = 0;
                    MapGeneratorDef generator = space.MapGeneratorDef;
                    foreach (GenStepDef step in generator?.genSteps ?? new List<GenStepDef>())
                    {
                        if (step.genStep is GenStep_Asteroid asteroid && asteroid.mineableCounts != null)
                        {
                            GenStep_Asteroid.MineableCountConfig config = asteroid.mineableCounts.FirstOrDefault(c => c.mineable == space.preciousResource);
                            if (config != null)
                            {
                                cells = config.countRange.RandomInRange;
                                break;
                            }
                        }
                    }
                    return cells > 0 ? new Deposit { mineable = space.preciousResource, totalCells = cells } : null;
                }
            }
            finally
            {
                Rand.PopState();
            }

            return null;
        }

        public static int RemainingCells(WorldObject target, Deposit deposit)
        {
            return Component?.Remaining(target, deposit) ?? 0;
        }

        public static IEnumerable<Building> PlayerShuttles()
        {
            foreach (Map map in Find.Maps)
            {
                foreach (Building building in map.listerBuildings.allBuildingsColonist)
                {
                    if (building.TryGetComp<CompShuttle>() != null && building.TryGetComp<CompLaunchable>() != null
                        && building.TryGetComp<CompTransporter>() != null && building.TryGetComp<CompRefuelable>() != null)
                    {
                        yield return building;
                    }
                }
            }
        }

        public static int Distance(Map from, WorldObject target)
        {
            return Find.WorldGrid.TraversalDistanceBetween(from.Tile, target.Tile, passImpassable: true, int.MaxValue, canTraverseLayers: true);
        }

        public static float AvailableChemfuel(Map map)
        {
            return map.listerThings.ThingsOfDef(ThingDefOf.Chemfuel).Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer)).Sum(t => t.stackCount);
        }

        public class Plan
        {
            public Building shuttle;
            public Pawn pawn;
            public WorldObject target;
            public Deposit deposit;
            public int distance;
            public float outboundFuel;
            public float returnFuel;
            public float tankTopUp;
            public int cells;
            public int units;
            public int miningTicks;
            public int travelTicks;
        }

        // 보낼 수 없으면 이유를 돌려준다. 정착민이 null이면 왕복선만 본다.
        public static string ShuttleProblem(Building shuttle, WorldObject target, out int distance, out float outboundFuel, out float returnFuel, out float tankTopUp)
        {
            distance = Distance(shuttle.Map, target);
            CompLaunchable launchable = shuttle.TryGetComp<CompLaunchable>();
            CompRefuelable refuelable = shuttle.TryGetComp<CompRefuelable>();
            CompTransporter transporter = shuttle.TryGetComp<CompTransporter>();
            outboundFuel = Mathf.Max(launchable.FuelNeededToLaunchAtDist(distance, target.Tile.Layer), 1f);
            returnFuel = Mathf.Max(launchable.FuelNeededToLaunchAtDist(distance, shuttle.Map.Tile.Layer), 1f);
            tankTopUp = Mathf.Max(0f, outboundFuel - refuelable.Fuel);

            if (transporter.LoadingInProgressOrReadyToLaunch || transporter.innerContainer.Any)
            {
                return "Yuudong2.MiningExpedition.ShuttleBusy".Translate();
            }
            if (shuttle.OccupiedRect().Cells.Any(c => shuttle.Map.roofGrid.Roofed(c)))
            {
                return "CommandLaunchGroupFailUnderRoof".Translate();
            }
            int cooldown = launchable.Props.cooldownTicks - Find.TickManager.TicksGame + launchable.lastLaunchTick;
            if (launchable.Props.cooldownTicks > 0 && launchable.lastLaunchTick > 0 && cooldown > 0)
            {
                return "CommandLaunchGroupCooldown".Translate() + " (" + cooldown.ToStringTicksToPeriod() + ")";
            }
            int maxDistance = launchable.MaxLaunchDistanceAtFuelLevel(refuelable.Props.fuelCapacity, target.Tile.Layer);
            if (distance > maxDistance)
            {
                return "Yuudong2.MiningExpedition.TooFar".Translate(distance, maxDistance);
            }
            float needFromStock = tankTopUp + returnFuel;
            float stock = AvailableChemfuel(shuttle.Map);
            if (stock < needFromStock)
            {
                return "Yuudong2.MiningExpedition.NoChemfuel".Translate(Mathf.CeilToInt(needFromStock), Mathf.FloorToInt(stock));
            }
            return null;
        }

        public static bool CanGo(Pawn pawn, out string reason)
        {
            reason = null;
            if (pawn.Downed || pawn.InMentalState || pawn.IsQuestLodger() || !pawn.IsFreeColonist)
            {
                reason = "Yuudong2.MiningExpedition.PawnUnavailable".Translate(pawn.LabelShort);
            }
            else if (pawn.WorkTypeIsDisabled(WorkTypeDefOf.Mining))
            {
                reason = "Yuudong2.MiningExpedition.CannotMine".Translate(pawn.LabelShort);
            }
            else if (StatDefOf.PilotingAbility.Worker.IsDisabledFor(pawn) || pawn.GetStatValue(StatDefOf.PilotingAbility) <= 0.1f)
            {
                reason = "Yuudong2.MiningExpedition.CannotPilot".Translate(pawn.LabelShort);
            }
            return reason == null;
        }

        public static float PawnMass(Pawn pawn)
        {
            return pawn.GetStatValue(StatDefOf.Mass) + MassUtility.GearAndInventoryMass(pawn);
        }

        public static Plan MakePlan(Building shuttle, Pawn pawn, WorldObject target, Deposit deposit)
        {
            ShuttleProblem(shuttle, target, out int distance, out float outboundFuel, out float returnFuel, out float tankTopUp);
            ThingDef ore = deposit.mineable.building.mineableThing;
            float perCell = deposit.mineable.building.EffectiveMineableYield * (deposit.mineable.building.mineableYieldWasteable ? pawn.GetStatValue(StatDefOf.MiningYield) : 1f);
            perCell = Mathf.Max(perCell, 1f);
            float unitMass = Mathf.Max(ore.GetStatValueAbstract(StatDefOf.Mass), 0.001f);
            float capacity = Mathf.Max(shuttle.TryGetComp<CompTransporter>().MassCapacity - PawnMass(pawn), unitMass);
            int remaining = RemainingCells(target, deposit);
            // 마지막 칸까지 캐서 적재량을 채운다(남는 광석은 버린다). 광맥이 모자라면 남은 칸만 캔다.
            int cells = Mathf.Clamp(Mathf.CeilToInt(capacity / (perCell * unitMass)), 1, Mathf.Max(remaining, 1));
            int units = Mathf.Min(Mathf.RoundToInt(cells * perCell), Mathf.FloorToInt(capacity / unitMass));
            float hitPoints = deposit.mineable.GetStatValueAbstract(StatDefOf.MaxHitPoints);
            float ticksPerCell = Mathf.Ceil(hitPoints / PickDamage) * TicksBetweenPicks / Mathf.Max(pawn.GetStatValue(StatDefOf.MiningSpeed), 0.1f);
            Vector3 from = Find.WorldGrid.GetTileCenter(shuttle.Map.Tile).normalized;
            Vector3 to = Find.WorldGrid.GetTileCenter(target.Tile).normalized;
            float arc = GenMath.SphericalDistance(from, to);
            return new Plan
            {
                shuttle = shuttle,
                pawn = pawn,
                target = target,
                deposit = deposit,
                distance = distance,
                outboundFuel = outboundFuel,
                returnFuel = returnFuel,
                tankTopUp = tankTopUp,
                cells = cells,
                units = units,
                miningTicks = Mathf.CeilToInt(cells * ticksPerCell * WorkOverheadFactor),
                travelTicks = arc <= 0f ? 1 : Mathf.CeilToInt(arc / 0.00025f),
            };
        }

        public static List<FloatMenuOption> OptionsFor(WorldObject target)
        {
            List<FloatMenuOption> options = new List<FloatMenuOption>();
            Deposit deposit = DepositAt(target);
            if (deposit == null)
            {
                return options;
            }

            int remaining = RemainingCells(target, deposit);
            string ore = deposit.mineable.building.mineableThing.label;
            if (remaining <= 0)
            {
                options.Add(new FloatMenuOption("Yuudong2.MiningExpedition.Depleted".Translate(ore), null));
                return options;
            }

            List<Building> allShuttles = PlayerShuttles().ToList();
            if (allShuttles.Count == 0)
            {
                options.Add(new FloatMenuOption("Yuudong2.MiningExpedition.NoShuttle".Translate(), null));
                return options;
            }

            // 맵마다 왕복선 1대만 보여 준다(보낼 수 있는 것이 있으면 그것, 없으면 첫 번째 것의 이유).
            List<Building> shuttles = allShuttles.GroupBy(s => s.Map)
                .Select(g => g.FirstOrDefault(s => ShuttleProblem(s, target, out _, out _, out _, out _) == null) ?? g.First())
                .ToList();

            foreach (Building shuttle in shuttles)
            {
                string shuttleName = shuttle.LabelShort + (shuttles.Count > 1 ? " (" + shuttle.Map.Parent.LabelCap + ")" : "");
                string problem = ShuttleProblem(shuttle, target, out _, out _, out _, out _);
                if (problem != null)
                {
                    options.Add(new FloatMenuOption("Yuudong2.MiningExpedition.OptionDisabled".Translate(shuttleName, problem), null));
                    continue;
                }

                List<Pawn> pawns = shuttle.Map.mapPawns.FreeColonistsSpawned.OrderByDescending(p => p.skills?.GetSkill(SkillDefOf.Mining)?.Level ?? 0).ToList();
                bool any = false;
                foreach (Pawn pawn in pawns)
                {
                    if (!CanGo(pawn, out string reason))
                    {
                        continue;
                    }
                    any = true;
                    Plan plan = MakePlan(shuttle, pawn, target, deposit);
                    string label = "Yuudong2.MiningExpedition.Option".Translate(pawn.LabelShort + (shuttles.Count > 1 ? ", " + shuttleName : "")) + " — "
                        + "Yuudong2.MiningExpedition.OptionDetail".Translate(ore, plan.units, (plan.miningTicks + plan.travelTicks * 2).ToStringTicksToPeriod(), pawn.skills?.GetSkill(SkillDefOf.Mining)?.Level ?? 0);
                    options.Add(new FloatMenuOption(label, () => Confirm(plan)));
                }
                if (!any)
                {
                    options.Add(new FloatMenuOption("Yuudong2.MiningExpedition.OptionDisabled".Translate(shuttleName, "Yuudong2.MiningExpedition.NoPawn".Translate()), null));
                }
            }
            return options;
        }

        private static void Confirm(Plan plan)
        {
            string ore = plan.deposit.mineable.building.mineableThing.label;
            int remaining = RemainingCells(plan.target, plan.deposit);
            string text = "Yuudong2.MiningExpedition.Confirm".Translate(
                plan.pawn.LabelShort, plan.shuttle.LabelShort, plan.target.LabelCap, ore, plan.units, plan.cells, remaining,
                plan.travelTicks.ToStringTicksToPeriod(), plan.miningTicks.ToStringTicksToPeriod(),
                Mathf.CeilToInt(plan.outboundFuel), Mathf.CeilToInt(plan.tankTopUp), Mathf.CeilToInt(plan.returnFuel));
            Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(text, () => Send(plan)));
        }

        // 창고의 화학연료를 count만큼 꺼낸다(바닥에 놓인 것도 금지되지 않았으면 쓴다).
        private static List<Thing> TakeChemfuel(Map map, int count)
        {
            List<Thing> taken = new List<Thing>();
            foreach (Thing fuel in map.listerThings.ThingsOfDef(ThingDefOf.Chemfuel).Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer)).OrderByDescending(t => t.IsInAnyStorage()).ToList())
            {
                if (count <= 0)
                {
                    break;
                }
                int take = Mathf.Min(count, fuel.stackCount);
                taken.Add(fuel.SplitOff(take));
                count -= take;
            }
            return taken;
        }

        public static bool Send(Plan plan)
        {
            Building shuttle = plan.shuttle;
            Pawn pawn = plan.pawn;
            Map map = shuttle.Map;
            if (map == null || !pawn.Spawned || pawn.Map != map || ShuttleProblem(shuttle, plan.target, out _, out _, out _, out _) is string problem && problem != null)
            {
                Messages.Message("Yuudong2.MiningExpedition.Failed".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }

            CompLaunchable launchable = shuttle.TryGetComp<CompLaunchable>();
            CompRefuelable refuelable = shuttle.TryGetComp<CompRefuelable>();
            CompTransporter transporter = shuttle.TryGetComp<CompTransporter>();

            int topUp = Mathf.CeilToInt(plan.tankTopUp);
            int carried = Mathf.CeilToInt(plan.returnFuel);
            if (topUp > 0)
            {
                float added = 0f;
                foreach (Thing fuel in TakeChemfuel(map, topUp))
                {
                    added += fuel.stackCount;
                    fuel.Destroy();
                }
                refuelable.Refuel(added);
            }
            foreach (Thing fuel in TakeChemfuel(map, carried))
            {
                transporter.innerContainer.TryAdd(fuel);
            }

            pawn.jobs?.StopAll();
            pawn.carryTracker?.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out _);
            pawn.DeSpawnOrDeselect();
            transporter.innerContainer.TryAdd(pawn);
            transporter.groupID = Find.UniqueIDsManager.GetNextTransporterGroupID();

            AcceptanceReport canLaunch = launchable.CanLaunch();
            if (!canLaunch.Accepted)
            {
                transporter.innerContainer.TryDropAll(shuttle.Position, map, ThingPlaceMode.Near);
                transporter.groupID = -1;
                Messages.Message("Yuudong2.MiningExpedition.Failed".Translate() + ": " + canLaunch.Reason, shuttle, MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }

            Component.Take(plan.target, plan.deposit, plan.cells);
            TransportersArrivalAction_MiningExpedition action = new TransportersArrivalAction_MiningExpedition
            {
                home = map.Parent,
                homeCell = shuttle.Position,
                homeRotation = shuttle.Rotation,
                targetId = plan.target.ID,
                ore = plan.deposit.mineable.building.mineableThing,
                units = plan.units,
                miningTicks = plan.miningTicks,
                returnFuel = carried,
                pawnLabel = pawn.LabelShort,
            };
            launchable.TryLaunch(plan.target.Tile, action);
            Messages.Message("Yuudong2.MiningExpedition.Sent".Translate(pawn.LabelShort, plan.target.LabelCap, plan.deposit.mineable.building.mineableThing.label, plan.units), new GlobalTargetInfo(plan.target), MessageTypeDefOf.TaskCompletion, historical: false);
            return true;
        }

        public static void RemoveIfDepleted(int targetId)
        {
            WorldObject target = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == targetId);
            Deposit deposit = DepositAt(target);
            if (deposit != null && RemainingCells(target, deposit) <= 0)
            {
                target.Destroy();
            }
        }
    }

    // 광맥마다 남은 칸 수. 처음 보내기 전에는 광맥 전체이다.
    public class GameComponent_MiningExpedition : GameComponent
    {
        private Dictionary<int, int> mined = new Dictionary<int, int>();

        public GameComponent_MiningExpedition(Game game)
        {
        }

        public int Remaining(WorldObject target, MiningExpeditionUtility.Deposit deposit)
        {
            mined.TryGetValue(target.ID, out int done);
            return Mathf.Max(deposit.totalCells - done, 0);
        }

        public void Take(WorldObject target, MiningExpeditionUtility.Deposit deposit, int cells)
        {
            mined.TryGetValue(target.ID, out int done);
            mined[target.ID] = done + cells;
        }

        public override void ExposeData()
        {
            Scribe_Collections.Look(ref mined, "mined", LookMode.Value, LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && mined == null)
            {
                mined = new Dictionary<int, int>();
            }
        }
    }

    // 원정 왕복선이 광맥에 닿으면 맵을 만들지 않고 채굴 야영지를 세운다.
    public class TransportersArrivalAction_MiningExpedition : TransportersArrivalAction
    {
        public MapParent home;
        public IntVec3 homeCell;
        public Rot4 homeRotation;
        public int targetId;
        public ThingDef ore;
        public int units;
        public int miningTicks;
        public int returnFuel;
        public string pawnLabel;

        public override bool GeneratesMap => false;

        public override FloatMenuAcceptanceReport StillValid(IEnumerable<IThingHolder> pods, PlanetTile destinationTile)
        {
            return true;
        }

        public override void Arrived(List<ActiveTransporterInfo> transporters, PlanetTile tile)
        {
            MiningExpeditionCamp camp = (MiningExpeditionCamp)WorldObjectMaker.MakeWorldObject(DefDatabase<WorldObjectDef>.GetNamed("Y2_MiningExpeditionCamp"));
            camp.Tile = tile;
            camp.SetFaction(Faction.OfPlayer);
            camp.arrival = this;
            camp.returnTick = Find.TickManager.TicksGame + miningTicks;
            Find.WorldObjects.Add(camp);
            foreach (ActiveTransporterInfo info in transporters)
            {
                camp.AddTransporter(info);
            }
            Messages.Message("Yuudong2.MiningExpedition.Arrived".Translate(pawnLabel, ore.label, miningTicks.ToStringTicksToPeriod()), camp, MessageTypeDefOf.NeutralEvent, historical: false);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_References.Look(ref home, "home");
            Scribe_Values.Look(ref homeCell, "homeCell");
            Scribe_Values.Look(ref homeRotation, "homeRotation");
            Scribe_Values.Look(ref targetId, "targetId");
            Scribe_Defs.Look(ref ore, "ore");
            Scribe_Values.Look(ref units, "units");
            Scribe_Values.Look(ref miningTicks, "miningTicks");
            Scribe_Values.Look(ref returnFuel, "returnFuel");
            Scribe_Values.Look(ref pawnLabel, "pawnLabel");
        }
    }

    // 돌아온 원정 왕복선은 바닐라처럼 지정한 자리에 내린다. 바닐라 플레이어 왕복선은 정착민만 내리고 짐은 남겨 두므로, 광석까지 모두 내리게 바꾼다.
    public class TransportersArrivalAction_MiningExpeditionReturn : TransportersArrivalAction_LandInSpecificCell
    {
        private static readonly AccessTools.FieldRef<TransportShip, List<ShipJob>> ShipJobs = AccessTools.FieldRefAccess<TransportShip, List<ShipJob>>("shipJobs");

        public TransportersArrivalAction_MiningExpeditionReturn()
        {
        }

        public TransportersArrivalAction_MiningExpeditionReturn(MapParent home, IntVec3 cell, Rot4 rotation) : base(home, cell, rotation, landInShuttle: true)
        {
        }

        public override void Arrived(List<ActiveTransporterInfo> transporters, PlanetTile tile)
        {
            Thing shuttle = transporters.FirstOrDefault()?.GetShuttle();
            base.Arrived(transporters, tile);
            TransportShip ship = shuttle?.TryGetComp<CompShuttle>()?.shipParent;
            if (ship == null)
            {
                return;
            }
            foreach (ShipJob job in ShipJobs(ship).Append(ship.curJob))
            {
                if (job is ShipJob_Unload unload)
                {
                    unload.dropMode = TransportShipDropMode.All;
                }
            }
        }
    }

    // 광맥 옆 채굴 야영지. 왕복선과 정착민을 담아 두었다가, 채굴이 끝나면 캔 자원을 싣고 출발한 자리로 돌려보낸다.
    public class MiningExpeditionCamp : WorldObject, IThingHolder
    {
        public TransportersArrivalAction_MiningExpedition arrival;
        public int returnTick;
        private List<ActiveTransporterInfo> transporters = new List<ActiveTransporterInfo>();

        public IEnumerable<Pawn> Pawns => transporters.SelectMany(t => t.innerContainer).OfType<Pawn>();

        public void AddTransporter(ActiveTransporterInfo info)
        {
            info.parent = this;
            info.savePawnsWithReferenceMode = true;
            transporters.Add(info);
        }

        public override string GetInspectString()
        {
            string text = base.GetInspectString();
            if (!text.NullOrEmpty())
            {
                text += "\n";
            }
            int left = Mathf.Max(returnTick - Find.TickManager.TicksGame, 0);
            return text + "Yuudong2.MiningExpedition.CampInspect".Translate(string.Join(", ", Pawns.Select(p => p.LabelShort)), arrival?.ore?.label ?? "?", arrival?.units ?? 0, left.ToStringTicksToPeriod());
        }

        protected override void TickInterval(int delta)
        {
            base.TickInterval(delta);
            if (Find.TickManager.TicksGame >= returnTick)
            {
                TryReturn();
            }
        }

        public bool TryReturn()
        {
            ActiveTransporterInfo info = transporters.FirstOrDefault();
            Thing shuttle = info?.GetShuttle();
            MapParent home = arrival?.home != null && arrival.home.HasMap ? arrival.home : Find.AnyPlayerHomeMap?.Parent;
            if (info == null || shuttle == null || home == null)
            {
                return false;
            }
            IntVec3 cell = home == arrival.home ? arrival.homeCell : DropCellFinder.GetBestShuttleLandingSpot(home.Map, Faction.OfPlayer);

            // 돌아올 연료로 실어 온 화학연료를 쓴다.
            int fuelLeft = arrival.returnFuel;
            foreach (Thing fuel in info.innerContainer.Where(t => t.def == ThingDefOf.Chemfuel).ToList())
            {
                if (fuelLeft <= 0)
                {
                    break;
                }
                int use = Mathf.Min(fuelLeft, fuel.stackCount);
                fuelLeft -= use;
                if (use >= fuel.stackCount)
                {
                    info.innerContainer.Remove(fuel);
                    fuel.Destroy();
                }
                else
                {
                    fuel.stackCount -= use;
                }
            }

            int units = arrival.units;
            while (units > 0 && arrival.ore != null)
            {
                Thing stack = ThingMaker.MakeThing(arrival.ore);
                stack.stackCount = Mathf.Min(units, arrival.ore.stackLimit);
                units -= stack.stackCount;
                info.innerContainer.TryAdd(stack);
            }

            CompLaunchable launchable = shuttle.TryGetComp<CompLaunchable>();
            TravellingTransporters travelling = (TravellingTransporters)WorldObjectMaker.MakeWorldObject(launchable?.Props.worldObjectDef ?? WorldObjectDefOf.TravellingTransporters);
            travelling.SetFaction(Faction.OfPlayer);
            travelling.destinationTile = home.Tile;
            travelling.arrivalAction = new TransportersArrivalAction_MiningExpeditionReturn(home, cell, arrival.homeRotation);
            PlanetTile start = Tile;
            if (start.Layer != home.Tile.Layer)
            {
                start = home.Tile.Layer.GetClosestTile_NewTemp(start);
            }
            travelling.Tile = start;
            transporters.Remove(info);
            travelling.AddTransporter(info, justLeftTheMap: false);
            Find.WorldObjects.Add(travelling);
            if (launchable != null)
            {
                launchable.lastLaunchTick = Find.TickManager.TicksGame;
            }

            Messages.Message("Yuudong2.MiningExpedition.Returning".Translate(arrival.pawnLabel, arrival.ore?.label ?? "?", arrival.units), travelling, MessageTypeDefOf.PositiveEvent);
            int targetId = arrival.targetId;
            transporters.Clear();
            Destroy();
            MiningExpeditionUtility.RemoveIfDepleted(targetId);
            return true;
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref arrival, "arrival");
            Scribe_Values.Look(ref returnTick, "returnTick");
            Scribe_Collections.Look(ref transporters, "pods", LookMode.Deep);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                transporters ??= new List<ActiveTransporterInfo>();
                foreach (ActiveTransporterInfo info in transporters)
                {
                    info.parent = this;
                }
            }
        }

        public ThingOwner GetDirectlyHeldThings()
        {
            return null;
        }

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
            outChildren.AddRange(transporters);
        }
    }

    // 캐러밴을 고르지 않은 채 월드맵의 광맥(광물 덩어리 부지·자원 소행성)을 우클릭하면 채굴 원정 메뉴를 띄운다.
    [HarmonyPatchCategory(Features.MiningExpedition)]
    [HarmonyPatch(typeof(WorldSelector), "HandleWorldClicks")]
    internal static class WorldSelector_HandleWorldClicks_MiningExpedition
    {
        private static bool Prefix(WorldSelector __instance)
        {
            if (Event.current.type != EventType.MouseDown || Event.current.button != 1)
            {
                return true;
            }
            if (__instance.SelectedObjects.Any(o => o is Caravan caravan && caravan.IsPlayerControlled))
            {
                return true;
            }

            foreach (WorldObject target in GenWorldUI.WorldObjectsUnderMouse(UI.MousePositionOnUI))
            {
                List<FloatMenuOption> options = MiningExpeditionUtility.OptionsFor(target);
                if (options.Count > 0)
                {
                    Find.WindowStack.Add(new FloatMenu(options, "Yuudong2.MiningExpedition.MenuTitle".Translate(target.LabelCap)));
                    Event.current.Use();
                    return false;
                }
            }
            return true;
        }
    }
}
