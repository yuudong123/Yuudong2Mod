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

            return CalculateDeposit(target);
        }

        private static SitePart PreciousPart(Site site) => site.parts?.FirstOrDefault(p =>
            p.def.defName == "PreciousLump" || p.def.tags?.Contains("PreciousLump") == true);

        internal static Deposit CalculateDeposit(WorldObject target)
        {
            Rand.PushState(Gen.HashCombineInt(target.ID, 51783));
            try
            {
                if (target is Site site)
                {
                    SitePart part = PreciousPart(site);
                    GenStep_PreciousLump genStep = DefDatabase<GenStepDef>.GetNamedSilentFail("PreciousLump")?.genStep as GenStep_PreciousLump;
                    if (part == null || genStep == null)
                    {
                        return null;
                    }

                    // 원정을 보낼 때 비어 있던 광석 종류를 채워 둔 현장은 처음처럼 무작위 뽑기를 한 번 써야 뒤의 총량 뽑기가 달라지지 않는다.
                    ThingDef preset = part.parms.preciousLumpResources;
                    bool filledByUs = Component?.FilledResource(target) == true;
                    ThingDef drawn = preset == null || filledByUs ? genStep.mineables?.RandomElementWithFallback() : null;
                    ThingDef mineable = preset ?? drawn;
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
            int needFromStock = Mathf.CeilToInt(tankTopUp) + Mathf.CeilToInt(returnFuel);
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
            return MakePlan(shuttle, pawn, target, deposit, new Flight(shuttle, target));
        }

        private sealed class Flight
        {
            public readonly Building shuttle;
            public readonly string problem;
            public readonly int distance;
            public readonly float outboundFuel, returnFuel, tankTopUp;

            public Flight(Building shuttle, WorldObject target)
            {
                this.shuttle = shuttle;
                problem = ShuttleProblem(shuttle, target, out distance, out outboundFuel, out returnFuel, out tankTopUp);
            }
        }

        private static Plan MakePlan(Building shuttle, Pawn pawn, WorldObject target, Deposit deposit, Flight flight)
        {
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
                distance = flight.distance,
                outboundFuel = flight.outboundFuel,
                returnFuel = flight.returnFuel,
                tankTopUp = flight.tankTopUp,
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
            List<Flight> shuttles = new List<Flight>();
            foreach (var group in allShuttles.GroupBy(s => s.Map))
            {
                Flight selected = null;
                foreach (Building candidate in group)
                {
                    Flight flight = new Flight(candidate, target);
                    selected ??= flight;
                    if (flight.problem == null)
                    {
                        selected = flight;
                        break;
                    }
                }
                shuttles.Add(selected);
            }

            foreach (Flight flight in shuttles)
            {
                Building shuttle = flight.shuttle;
                string shuttleName = shuttle.LabelShort + (shuttles.Count > 1 ? " (" + shuttle.Map.Parent.LabelCap + ")" : "");
                string problem = flight.problem;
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
                    Plan plan = MakePlan(shuttle, pawn, target, deposit, flight);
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
            Deposit current = DepositAt(plan.target);
            if (map == null || !pawn.Spawned || pawn.Map != map || !CanGo(pawn, out _) || current == null
                || current.mineable != plan.deposit.mineable || RemainingCells(plan.target, current) < plan.cells)
            {
                Messages.Message("Yuudong2.MiningExpedition.Failed".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            Flight flight = new Flight(shuttle, plan.target);
            Plan updated = MakePlan(shuttle, pawn, plan.target, current, flight);
            if (flight.problem != null || updated.units != plan.units || updated.cells != plan.cells
                || Mathf.CeilToInt(updated.tankTopUp) != Mathf.CeilToInt(plan.tankTopUp)
                || Mathf.CeilToInt(updated.returnFuel) != Mathf.CeilToInt(plan.returnFuel))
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
            bool FailLaunch(string reason = null)
            {
                transporter.innerContainer.TryDropAll(shuttle.Position, map, ThingPlaceMode.Near);
                transporter.groupID = -1;
                string message = "Yuudong2.MiningExpedition.Failed".Translate();
                Messages.Message(reason.NullOrEmpty() ? message : message + ": " + reason, shuttle, MessageTypeDefOf.RejectInput, historical: false);
                return false;
            }
            bool loaded = true;
            foreach (Thing fuel in TakeChemfuel(map, carried))
            {
                if (!transporter.innerContainer.TryAdd(fuel))
                {
                    GenPlace.TryPlaceThing(fuel, shuttle.Position, map, ThingPlaceMode.Near);
                    loaded = false;
                }
            }
            if (!loaded)
            {
                return FailLaunch();
            }

            pawn.jobs?.StopAll();
            if (pawn.carryTracker?.CarriedThing != null &&
                !pawn.carryTracker.TryDropCarriedThing(pawn.Position, ThingPlaceMode.Near, out _))
                return FailLaunch();
            IntVec3 originalPosition = pawn.Position;
            pawn.DeSpawnOrDeselect();
            if (!transporter.innerContainer.TryAdd(pawn))
            {
                GenSpawn.Spawn(pawn, originalPosition, map);
                return FailLaunch();
            }
            transporter.groupID = Find.UniqueIDsManager.GetNextTransporterGroupID();

            AcceptanceReport canLaunch = launchable.CanLaunch();
            if (!canLaunch.Accepted)
            {
                return FailLaunch(canLaunch.Reason);
            }

            plan = updated;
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
            // TryLaunch는 실패해도 반환값이 없다. 실제 이륙한 뒤에만 광맥을 차감한다.
            if (shuttle.Spawned)
            {
                return FailLaunch();
            }
            if (plan.target is Site site)
            {
                // 지정 자원이 없던 부지도 수동 진입 시 원정과 같은 광물을 생성한다.
                var part = PreciousPart(site);
                if (part != null && part.parms.preciousLumpResources == null)
                {
                    part.parms.preciousLumpResources = plan.deposit.mineable;
                    Component.MarkFilledResource(plan.target);
                }
            }
            Component.Take(plan.target, plan.deposit, plan.cells);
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

        // 원정이 광석 종류를 채워 넣은 현장. 총량 계산이 처음과 같은 무작위 순서를 쓰게 한다.
        private HashSet<int> filledResource = new HashSet<int>();

        internal bool FilledResource(WorldObject target) => target != null && filledResource.Contains(target.ID);

        internal void MarkFilledResource(WorldObject target) => filledResource.Add(target.ID);

        public GameComponent_MiningExpedition(Game game)
        {
        }

        internal bool HasMined(WorldObject target) => target != null && mined.ContainsKey(target.ID);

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
            if (Scribe.mode == LoadSaveMode.Saving && mined.Count > 0)
            {
                HashSet<int> present = new HashSet<int>(Find.WorldObjects.AllWorldObjects.Select(o => o.ID));
                mined.RemoveAll(pair => !present.Contains(pair.Key));
                filledResource.RemoveWhere(id => !present.Contains(id));
            }
            Scribe_Collections.Look(ref mined, "mined", LookMode.Value, LookMode.Value);
            Scribe_Collections.Look(ref filledResource, "filledResource", LookMode.Value);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                mined ??= new Dictionary<int, int>();
                filledResource ??= new HashSet<int>();
            }
        }
    }

    // 별도로 원정을 보낸 뒤 직접 방문할 때는 해당 생성 단계가 새로 만든 광맥만 잔량에 맞춘다.
    // 이미 있던 자연 광맥은 건드리지 않는다.
    [HarmonyPatchCategory(Features.MiningExpedition)]
    [HarmonyPatch]
    internal static class MiningExpedition_GeneratedOre_Patch
    {
        private static IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.DeclaredMethod(typeof(GenStep_PreciousLump), nameof(GenStep_PreciousLump.Generate));
            if (ModsConfig.OdysseyActive)
            {
                yield return AccessTools.DeclaredMethod(typeof(GenStep_Asteroid), "SpawnOres");
            }
        }

        private sealed class OreState
        {
            public ThingDef ore;
            public HashSet<Thing> existing;
            public int remaining;
        }

        private static void Prefix(Map map, out OreState __state)
        {
            __state = null;
            var component = MiningExpeditionUtility.Component;
            if (component?.HasMined(map.Parent) != true)
            {
                return;
            }
            var deposit = MiningExpeditionUtility.CalculateDeposit(map.Parent);
            if (deposit == null)
            {
                return;
            }
            __state = new OreState
            {
                ore = deposit.mineable,
                existing = new HashSet<Thing>(map.listerThings.ThingsOfDef(deposit.mineable)),
                remaining = component.Remaining(map.Parent, deposit)
            };
        }

        private static void Postfix(Map map, OreState __state)
        {
            if (__state == null)
            {
                return;
            }
            var excess = map.listerThings.ThingsOfDef(__state.ore)
                .Where(t => !__state.existing.Contains(t)).Skip(__state.remaining).ToList();
            foreach (Thing rock in excess)
            {
                rock.Destroy(DestroyMode.Vanish);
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
            foreach (ShipJob job in TransportShipAccess.Jobs(ship).Append(ship.curJob))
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
