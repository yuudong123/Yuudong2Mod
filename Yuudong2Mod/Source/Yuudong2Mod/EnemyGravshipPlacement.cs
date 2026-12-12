using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Xml;
using HarmonyLib;
using LudeonTK;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    public static class EnemyGravshipUtility
    {
        private const int SiteStride = 2;
        private const int EdgeMargin = 8;
        private const int SubstructureGap = 3;
        private const float Oversize = 1.25f;
        private const float PointsPerCell = 5f;
        private const int VarietyPool = 10;
        private const int PlaceablePool = 4;
        private const float VarietySpread = 0.3f;

        private static readonly MethodInfo ResolveFaction = AccessTools.Method(typeof(IncidentWorker_Raid), "TryResolveRaidFaction");
        private static readonly MethodInfo ResolvePoints = AccessTools.Method(typeof(IncidentWorker_Raid), "ResolveRaidPoints");
        private static readonly MethodInfo ExecuteWorker = AccessTools.Method(typeof(IncidentWorker), "TryExecuteWorker");

        private static bool[] freeCells;
        private static readonly System.WeakReference<Map> freeMap = new System.WeakReference<Map>(null);
        private static int freeTick;

        public static bool executingRaid;
        private static List<Thing> LastShipThings => Current.Game.GetComponent<GameComponent_EnemyGravship>().placedThings;
        public static List<IntVec3> lastShipCells = new List<IntVec3>();
        public static string lastReport = "";
        public static string lastSource;

        public static bool Active => Yuudong2Mod.AppliedFeatures.Contains(Features.EnemyGravship) && ModsConfig.OdysseyActive;

        public static void DrawSettings(Rect rect, Yuudong2Settings s)
        {
            Listing_Standard listing = new Listing_Standard();
            listing.Begin(rect);
            listing.Label("Yuudong2.EnemyGravship.Chance".Translate(s.enemyGravshipChance), -1f, "Yuudong2.EnemyGravship.Chance.Desc".Translate());
            s.enemyGravshipChance = Mathf.RoundToInt(listing.Slider(s.enemyGravshipChance, 0f, 100f));
            listing.CheckboxLabeled("Yuudong2.EnemyGravship.Cutscene".Translate(), ref s.enemyGravshipCutscene, "Yuudong2.EnemyGravship.Cutscene.Desc".Translate());
            listing.Gap();
            listing.Label(ShipLibrary.Ready
                ? "Yuudong2.EnemyGravship.Found".Translate(ShipLibrary.Count)
                : "Yuudong2.EnemyGravship.Scanning".Translate());
            listing.End();
        }

        // 습격 포인트 1,000이면 200칸쯤 되는 배를 노린다.
        public static int TargetCells(float points) => Mathf.Max(ShipLibrary.MinCells, Mathf.RoundToInt(points / PointsPerCell));

        // 인덱스의 하부 구조 면적순으로 일부만 열고, 실제로 잘라낸 크기로 후보를 정렬한다.
        // 착륙 가능한 배가 나오면 뒤의 파일은 읽지 않는다.
        private static IEnumerable<ShipDesign> Candidates(int target)
        {
            var files = ShipLibrary.Files.OrderBy(file => Mathf.Abs(ShipLibrary.Estimate(file) - target)
                + Rand.Range(0f, target * 0.15f));
            List<ShipDesign> larger = new List<ShipDesign>();
            // 맞는 배가 VarietyPool척 모일 때까지 묶음을 더 읽은 뒤 섞는다. 큰 습격에서는 한 묶음에 맞는 배가 몇 척뿐이라
            // 묶음마다 섞으면 같은 두세 척만 번갈아 온다.
            List<ShipDesign> fit = new List<ShipDesign>();
            bool pooled = false;
            foreach (string[] batch in files.Chunk(VarietyPool * 2))
            {
                foreach (string file in batch)
                {
                    ShipDesign design = ShipLibrary.TryLoad(file);
                    if (design == null)
                    {
                        continue;
                    }
                    if (design.cells.Count > target * Oversize)
                    {
                        larger.Add(design);
                    }
                    else
                    {
                        fit.Add(design);
                    }
                }
                if (fit.Count == 0 || (!pooled && fit.Count < VarietyPool))
                {
                    continue;
                }
                foreach (ShipDesign choice in Ordered(fit, target, !pooled))
                {
                    yield return choice;
                }
                pooled = true;
                fit.Clear();
            }
            foreach (ShipDesign choice in Ordered(fit, target, !pooled))
            {
                yield return choice;
            }
            foreach (ShipDesign choice in larger.OrderBy(d => d.cells.Count))
            {
                yield return choice;
            }
        }

        // 목표 크기에 가까운 순서. shuffle이면 앞쪽의 비슷한 크기 몇 척은 순서를 섞는다.
        private static List<ShipDesign> Ordered(List<ShipDesign> fit, int target, bool shuffle)
        {
            List<ShipDesign> sorted = fit.OrderBy(d => Mathf.Abs(d.cells.Count - target)).ToList();
            if (!shuffle || sorted.Count == 0)
            {
                return sorted;
            }
            float limit = Mathf.Abs(sorted[0].cells.Count - target) + target * VarietySpread;
            int pool = sorted.Take(VarietyPool).Count(d => Mathf.Abs(d.cells.Count - target) <= limit);
            return sorted.Take(pool).InRandomOrder().Concat(sorted.Skip(pool)).ToList();
        }

        // 목표 크기에 가까운 배부터 놓을 자리를 찾는다. 목표보다 많이 큰 배는 빼고, 자리가 없으면 점점 작은 배로 내려간다.
        public static bool TryPlan(Map map, float points, out ShipDesign design, out IntVec3 root)
        {
            design = null;
            root = IntVec3.Invalid;
            if (!ShipLibrary.Ready || ShipLibrary.Count == 0)
            {
                return false;
            }

            int target = TargetCells(points);
            // 크기가 가까운 배부터 이 맵에 내릴 자리가 있는 배를 몇 척 모은 뒤 그중에서 고른다. 직전에 온 배는 다른 배가 없을 때만 다시 온다.
            // 자리 없는 배까지 섞어 고르면, 큰 습격처럼 내릴 수 있는 배가 적을 때 같은 두세 척만 번갈아 온다.
            List<(ShipDesign design, IntVec3 site)> placeable = new List<(ShipDesign, IntVec3)>();
            // 목표보다 많이 큰 배(Candidates의 뒤쪽)는 맞는 크기의 배가 하나도 내릴 수 없을 때만 쓴다.
            float oversize = target * Oversize;
            foreach (ShipDesign candidate in Candidates(target))
            {
                bool larger = candidate.cells.Count > oversize;
                if (larger && placeable.Count > 0)
                {
                    break;
                }
                if (TryFindSite(map, candidate, out IntVec3 site))
                {
                    placeable.Add((candidate, site));
                    if (larger || placeable.Count >= PlaceablePool)
                    {
                        break;
                    }
                }
            }

            if (placeable.Count == 0)
            {
                lastReport = $"no landing site: no suitable design in {ShipLibrary.Count} files";
                return false;
            }

            List<(ShipDesign design, IntVec3 site)> fresh = placeable.Where(p => p.design.source != lastSource).ToList();
            (ShipDesign design, IntVec3 site) pick = (fresh.Count > 0 ? fresh : placeable).RandomElement();
            design = pick.design;
            root = pick.site;
            lastSource = design.source;
            return true;
        }

        // 맵 전체를 두 칸 간격으로 훑어, 배의 모든 칸이 비어 있는 자리 중 정착지 중심에 가장 가까운 곳을 고른다.
        public static bool TryFindSite(Map map, ShipDesign design, out IntVec3 root)
        {
            root = IntVec3.Invalid;
            int maxX = map.Size.x - EdgeMargin - design.size.x;
            int maxZ = map.Size.z - EdgeMargin - design.size.z;
            if (maxX <= EdgeMargin || maxZ <= EdgeMargin)
            {
                return false;
            }

            bool[] free = FreeCells(map);
            int width = map.Size.x;
            int[] offsets = new int[design.cells.Count];
            for (int i = 0; i < offsets.Length; i++)
            {
                offsets[i] = design.cells[i].z * width + design.cells[i].x;
            }

            IntVec3 colony = ColonyCenter(map);
            int halfX = design.size.x / 2;
            int halfZ = design.size.z / 2;
            float best = float.MaxValue;
            for (int z = EdgeMargin + Rand.Range(0, SiteStride); z <= maxZ; z += SiteStride)
            {
                for (int x = EdgeMargin + Rand.Range(0, SiteStride); x <= maxX; x += SiteStride)
                {
                    float dx = x + halfX - colony.x;
                    float dz = z + halfZ - colony.z;
                    float distance = dx * dx + dz * dz;
                    if (distance >= best)
                    {
                        continue;
                    }

                    int origin = z * width + x;
                    bool fits = true;
                    for (int i = 0; i < offsets.Length; i++)
                    {
                        if (!free[origin + offsets[i]])
                        {
                            fits = false;
                            break;
                        }
                    }

                    if (fits)
                    {
                        best = distance;
                        root = new IntVec3(x, 0, z);
                    }
                }
            }

            return root.IsValid;
        }

        private static IntVec3 ColonyCenter(Map map)
        {
            List<Building> buildings = map.listerBuildings.allBuildingsColonist;
            if (buildings.Count == 0)
            {
                return map.Center;
            }

            long x = 0;
            long z = 0;
            foreach (Building building in buildings)
            {
                x += building.Position.x;
                z += building.Position.z;
            }

            return new IntVec3((int)(x / buildings.Count), 0, (int)(z / buildings.Count));
        }

        // 배의 칸이 놓일 수 있는 맵 칸. 같은 틱 안에서는 한 번만 계산한다.
        private static bool[] FreeCells(Map map)
        {
            int tick = Find.TickManager.TicksGame;
            if (freeCells != null && freeTick == tick && freeMap.TryGetTarget(out Map previous) && previous == map)
            {
                return freeCells;
            }

            TerrainAffordanceDef needed = TerrainDefOf.Substructure.terrainAffordanceNeeded;
            bool[] free = new bool[map.cellIndices.NumGridCells];
            List<IntVec3> substructure = new List<IntVec3>();
            foreach (IntVec3 c in map.AllCells)
            {
                TerrainDef foundation = map.terrainGrid.FoundationAt(c);
                if (foundation != null)
                {
                    if (foundation.IsSubstructure)
                    {
                        substructure.Add(c);
                    }

                    continue;
                }

                if (c.Fogged(map) || c.Roofed(map) || map.terrainGrid.UnderTerrainAt(c) != null)
                {
                    continue;
                }

                if (needed != null && !map.terrainGrid.TerrainAt(c).affordances.Contains(needed))
                {
                    continue;
                }

                bool clear = true;
                List<Thing> things = map.thingGrid.ThingsListAtFast(c);
                for (int i = 0; i < things.Count; i++)
                {
                    ThingCategory category = things[i].def.category;
                    if (category != ThingCategory.Plant && category != ThingCategory.Filth && category != ThingCategory.Mote && category != ThingCategory.Ethereal && category != ThingCategory.Item)
                    {
                        clear = false;
                        break;
                    }
                }

                free[map.cellIndices.CellToIndex(c)] = clear;
            }

            // 이미 있는 하부 구조와 붙으면 두 배가 한 척으로 이어진다.
            foreach (IntVec3 c in substructure)
            {
                foreach (IntVec3 near in CellRect.CenteredOn(c, SubstructureGap).ClipInsideMap(map))
                {
                    free[map.cellIndices.CellToIndex(near)] = false;
                }
            }

            freeCells = free;
            freeMap.SetTarget(map);
            freeTick = tick;
            return free;
        }

        public static Building_GravEngine Place(Map map, ShipDesign design, IntVec3 root, Faction faction)
        {
            freeCells = null;
            HashSet<IntVec3> occupied = new HashSet<IntVec3>(design.cells.Select(local => root + local));
            CellRect outer = CellRect.FromCellList(occupied).ExpandedBy(1).ClipInsideMap(map);
            foreach (IntVec3 local in design.cells)
            {
                IntVec3 c = root + local;
                map.zoneManager.ZoneAt(c)?.RemoveCell(c);
                List<Thing> things = map.thingGrid.ThingsListAt(c);
                for (int i = things.Count - 1; i >= 0; i--)
                {
                    Thing thing = things[i];
                    if (thing.def.category == ThingCategory.Plant || thing.def.category == ThingCategory.Filth)
                    {
                        thing.Destroy();
                    }
                    else if (thing.def.category == ThingCategory.Item)
                    {
                        // 바닥에 놓인 물건과 돌덩이는 배 밖 가장 가까운 곳으로 밀어낸다.
                        thing.DeSpawn();
                        if (!GenPlace.TryPlaceThing(thing, NearestEdge(outer, c), map, ThingPlaceMode.Near, null, cell => !occupied.Contains(cell)))
                        {
                            GenSpawn.Spawn(thing, c, map);
                        }
                    }
                }

                map.snowGrid.SetDepth(c, 0f);
                map.terrainGrid.SetFoundation(c, TerrainDefOf.Substructure);
                if (design.floors.TryGetValue(local, out TerrainDef floor))
                {
                    map.terrainGrid.SetTerrain(c, floor);
                }
            }

            Building_GravEngine engine = null;
            List<Thing> lastShipThings = LastShipThings;
            lastShipThings.Clear();
            foreach (ShipThing entry in design.things.OrderBy(SpawnOrder))
            {
                IntVec3 pos = root + entry.pos;
                CellRect rect = GenAdj.OccupiedRect(pos, entry.rot, entry.def.size);
                if (!rect.Cells.All(occupied.Contains) || (entry.def.IsEdifice() && rect.Cells.Any(c => c.GetEdifice(map) != null)))
                {
                    continue;
                }

                try
                {
                    Thing thing = ThingMaker.MakeThing(entry.def, entry.stuff);
                    if (entry.def.CanHaveFaction)
                    {
                        thing.SetFactionDirect(faction);
                    }

                    thing.TryGetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, ArtGenerationContext.Outsider);
                    Thing spawned = GenSpawn.Spawn(thing, pos, map, entry.rot);
                    lastShipThings.Add(spawned);
                    if (spawned is Building_GravEngine made)
                    {
                        engine = made;
                    }
                }
                catch (Exception e)
                {
                    Log.Warning($"[Yuudong2Mod] gravship part {entry.def.defName} could not be placed: {e.Message}");
                }
            }

            foreach (IntVec3 local in design.roofs)
            {
                map.roofGrid.SetRoof(root + local, RoofDefOf.RoofConstructed);
            }

            map.substructureGrid.MarkDirty();
            map.powerNetManager.UpdatePowerNetsAndConnections_First();
            // 마스크 레이어가 다시 그려지는 도중에 하부 구조 계산이 시작되면 레이어가 겹쳐 그려진다. 여기서 먼저 계산해 둔다.
            if (engine != null)
            {
                engine.ForceSubstructureDirty();
                _ = engine.ValidSubstructureNoRegen;
            }
            lastShipCells = occupied.ToList();
            return engine;
        }

        public static void GiveShipTo(Faction faction)
        {
            List<Thing> lastShipThings = LastShipThings;
            foreach (Thing thing in lastShipThings)
            {
                if (thing.Spawned && thing.def.CanHaveFaction && thing.Faction != faction)
                {
                    thing.SetFaction(faction);
                }
            }
            lastShipThings.Clear();
        }

        private static IntVec3 NearestEdge(CellRect rect, IntVec3 c)
        {
            int left = c.x - rect.minX;
            int right = rect.maxX - c.x;
            int bottom = c.z - rect.minZ;
            int top = rect.maxZ - c.z;
            int nearest = Mathf.Min(Mathf.Min(left, right), Mathf.Min(bottom, top));
            if (nearest == left)
            {
                return new IntVec3(rect.minX, 0, c.z);
            }

            if (nearest == right)
            {
                return new IntVec3(rect.maxX, 0, c.z);
            }

            return nearest == bottom ? new IntVec3(c.x, 0, rect.minZ) : new IntVec3(c.x, 0, rect.maxZ);
        }

        private static int SpawnOrder(ShipThing entry)
        {
            if (entry.def.building.isAttachment)
            {
                return 2;
            }

            return entry.def.passability == Traversability.Impassable ? 0 : 1;
        }

        // 배 안에서 설 수 있고 문을 지나 밖으로 나갈 수 있는 칸.
        public static List<IntVec3> BoardingCells(Map map, List<IntVec3> shipCells)
        {
            HashSet<IntVec3> ship = new HashSet<IntVec3>(shipCells);
            List<IntVec3> standable = shipCells.Where(c => c.InBounds(map) && c.Standable(map) && c.GetFirstPawn(map) == null).ToList();
            if (standable.Count == 0)
            {
                return standable;
            }

            CellRect bounds = CellRect.FromCellList(shipCells).ExpandedBy(4).ClipInsideMap(map);
            IntVec3 outside = bounds.EdgeCells.Where(c => !ship.Contains(c) && c.Standable(map)).RandomElementWithFallback(IntVec3.Invalid);
            if (!outside.IsValid)
            {
                return standable;
            }

            TraverseParms traverse = TraverseParms.For(TraverseMode.PassDoors, Danger.Deadly);
            List<IntVec3> reachable = standable.Where(c => map.reachability.CanReach(c, outside, PathEndMode.OnCell, traverse)).ToList();
            return reachable.Count > 0 ? reachable : standable;
        }

        public static bool Eligible(IncidentWorker_Raid worker, IncidentParms parms)
        {
            if (!Active || executingRaid || EnemyGravshipLanding.Active)
            {
                return false;
            }

            // 바로 공격으로 정해 둔 습격(통신기 모욕 습격 등)도 중력선으로 올 수 있다. 중력선 습격도 착륙한 뒤 바로 공격한다.
            if (!(parms.target is Map map) || !map.IsPlayerHome || parms.quest != null || parms.raidArrivalMode != null || parms.pawnGroups != null
                || (parms.raidStrategy != null && parms.raidStrategy != RaidStrategyDefOf.ImmediateAttack))
            {
                return false;
            }

            ShipLibrary.EnsureScanStarted();
            return ShipLibrary.Ready && ShipLibrary.Count > 0;
        }

        // 습격을 중력선 습격으로 바꿀 수 있으면 착륙을 시작하고 true를 돌려준다. 병력은 착륙이 끝난 뒤 바닐라 습격 절차로 만든다.
        public static bool TryStartRaid(IncidentWorker_Raid worker, IncidentParms parms, bool cutscene)
        {
            Map map = (Map)parms.target;
            ResolvePoints.Invoke(worker, new object[] { parms });
            if (parms.faction == null && !(bool)ResolveFaction.Invoke(worker, new object[] { parms }))
            {
                return false;
            }

            Faction faction = parms.faction;
            if (faction == null || !faction.def.humanlikeFaction || (int)faction.def.techLevel < (int)TechLevel.Industrial)
            {
                lastReport = $"faction {faction?.Name ?? "none"} does not fly gravships";
                return false;
            }

            if (!TryPlan(map, parms.points, out ShipDesign design, out IntVec3 root))
            {
                return false;
            }

            EnemyGravshipLanding.Begin(map, design, root, faction, cutscene, engine =>
            {
                parms.raidArrivalMode = EnemyGravshipDefOf.Yuudong2_GravshipLanding;
                parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
                parms.spawnCenter = CellRect.FromCellList(lastShipCells).CenterCell;
                parms.spawnRotation = Rot4.Random;
                executingRaid = true;
                try
                {
                    bool done = (bool)ExecuteWorker.Invoke(worker, new object[] { parms });
                    lastReport = $"{design.source} {design.cells.Count} cells (aimed at {TargetCells(parms.points)}) at {root}, engine {(engine != null ? "placed" : "missing")}, raid {(done ? "arrived" : "failed")}";
                    Log.Message($"[Yuudong2Mod] enemy gravship: {lastReport}, landing {EnemyGravshipLanding.lastMode}");
                    if (!done)
                    {
                        Log.Warning("[Yuudong2Mod] enemy gravship landed but the raid could not be generated: " + parms);
                    }
                }
                finally
                {
                    executingRaid = false;
                }
            });
            return true;
        }

        [DebugAction("Yuudong2", "Enemy gravship raid", actionType = DebugActionType.Action, allowedGameStates = AllowedGameStates.PlayingOnMap)]
        private static void DebugRaid()
        {
            Map map = Find.CurrentMap;
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            if (!ShipLibrary.WaitForScan(60000) || !TryStartRaid((IncidentWorker_Raid)IncidentDefOf.RaidEnemy.Worker, parms, Yuudong2Settings.Current.enemyGravshipCutscene))
            {
                Messages.Message("Yuudong2.EnemyGravship.NoSite".Translate(), MessageTypeDefOf.RejectInput, false);
            }
        }
    }
}
