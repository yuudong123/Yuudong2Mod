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
    [DefOf]
    public static class EnemyGravshipDefOf
    {
        public static PawnsArrivalModeDef Yuudong2_GravshipLanding;

        static EnemyGravshipDefOf()
        {
            DefOfHelper.EnsureInitializedInCtor(typeof(EnemyGravshipDefOf));
        }
    }

    public class ShipThing
    {
        public ThingDef def;
        public ThingDef stuff;
        public IntVec3 pos;
        public Rot4 rot;
    }

    // 설계도에서 잘라낸 배 한 척. 좌표는 배를 감싸는 사각형의 왼쪽 아래 구석이 (0,0)이다.
    public class ShipDesign
    {
        public string source;
        public IntVec2 size;
        public List<IntVec3> cells = new List<IntVec3>();
        public Dictionary<IntVec3, TerrainDef> floors = new Dictionary<IntVec3, TerrainDef>();
        public HashSet<IntVec3> roofs = new HashSet<IntVec3>();
        public List<ShipThing> things = new List<ShipThing>();
    }

    // Real Ruins가 내려받아 둔 다른 플레이어의 기지 설계도에서 중력선을 찾아 잘라낸다.
    public static class ShipLibrary
    {
        public const int MinCells = 60;
        private const int MaxFloorPatch = 400;

        private static readonly object Gate = new object();
        private static readonly byte[] EngineMark = Encoding.ASCII.GetBytes("def=\"GravEngine\"");
        private static readonly byte[] SubstructureMark = Encoding.ASCII.GetBytes("def=\"Substructure\"");
        private static Task scan;
        private static volatile List<string> ships;
        private static Dictionary<string, int> estimatedCells;
        internal static int Estimate(string file) => estimatedCells[file];

        public static string Folder => Path.Combine(GenFilePaths.SaveDataFolderPath, "RealRuins");

        private static string IndexPath => Path.Combine(GenFilePaths.ConfigFolderPath, "Yuudong2Mod_GravshipIndex.txt");

        public static bool Ready => ships != null;

        public static int Count => ships?.Count ?? 0;

        public static IReadOnlyList<string> Files => ships ?? new List<string>();

        public static void EnsureScanStarted()
        {
            lock (Gate)
            {
                if ((scan == null || (scan.IsCompleted && !Ready)) && Directory.Exists(Folder))
                {
                    string folder = Folder;
                    string index = IndexPath;
                    scan = Task.Run(() => Scan(folder, index));
                }
            }
        }

        public static bool WaitForScan(int milliseconds)
        {
            EnsureScanStarted();
            return scan != null && scan.Wait(milliseconds) && Ready;
        }

        // 설계도는 수천 개라서 한 번 훑은 결과(파일 이름, 크기, 하부 구조 칸 수)를 적어 두고 새 파일만 다시 읽는다.
        private static void Scan(string folder, string indexPath)
        {
            try
            {
                Dictionary<string, (long length, long modified, int cells)> known = new();
                foreach (string line in BlueprintIndex.ReadIndex(indexPath))
                {
                    string[] parts = line.Split('\t');
                    if (parts.Length == 4 && long.TryParse(parts[1], out long length) && long.TryParse(parts[2], out long modified)
                        && int.TryParse(parts[3], out int cells))
                    {
                        known[parts[0]] = (length, modified, cells);
                    }
                }

                Dictionary<string, int> found = new();
                List<string> lines = new();
                bool changed = false;
                foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles("*.bp"))
                {
                    try
                    {
                        int cells;
                        if (known.TryGetValue(file.Name, out var entry) && BlueprintIndex.Matches(file, entry.length, entry.modified))
                        {
                            cells = entry.cells;
                        }
                        else
                        {
                            changed = true;
                            cells = CountShipCells(file.FullName);
                        }
                        lines.Add($"{file.Name}\t{file.Length}\t{file.LastWriteTimeUtc.Ticks}\t{cells}");
                        if (cells >= MinCells)
                        {
                            found[file.Name] = cells;
                        }
                    }
                    catch (Exception e) when (BlueprintIndex.IsFileError(e) || e is InvalidDataException)
                    {
                        // 다운로드 중 잠겨 있거나 불완전한 파일은 0으로 기록하지 않는다.
                        changed = true;
                    }
                }
                estimatedCells = found;
                ships = found.Keys.ToList();
                if (changed || lines.Count != known.Count)
                {
                    BlueprintIndex.WriteIndex(indexPath, lines);
                }
            }
            catch (Exception e)
            {
                Log.Warning($"[Yuudong2Mod] Gravship scan failed: {e.Message}");
            }
        }

        // 중력 엔진이 없으면 0, 있으면 하부 구조 칸 수.
        private static int CountShipCells(string path)
        {
            ReadOnlySpan<byte> span = ReadAll(path);
            if (span.IndexOf(EngineMark) < 0)
            {
                return 0;
            }
            int count = 0;
            int at;
            while ((at = span.IndexOf(SubstructureMark)) >= 0)
            {
                count++;
                span = span.Slice(at + SubstructureMark.Length);
            }
            return count;
        }

        private static byte[] ReadAll(string path)
        {
            using (Stream source = BlueprintIndex.Open(path))
            using (MemoryStream memory = new MemoryStream())
            {
                source.CopyTo(memory);
                return memory.ToArray();
            }
        }

        private class RawCell
        {
            public string terrain;
            public bool roof;
            public List<(string def, string stuff, int rot)> items;
        }

        private static readonly Queue<string> loadOrder = new Queue<string>();
        private static readonly Dictionary<string, ShipDesign> loaded = new Dictionary<string, ShipDesign>();

        // 한 번 읽은 설계도는 기억해 둔다. 배가 안 나오는 파일은 null로 남는다.
        public static ShipDesign TryLoad(string fileName)
        {
            if (loaded.TryGetValue(fileName, out ShipDesign known))
            {
                return known;
            }

            ShipDesign design = null;
            try
            {
                design = Extract(fileName, ReadAll(Path.Combine(Folder, fileName)));
            }
            catch (Exception e)
            {
                Log.Warning($"[Yuudong2Mod] gravship design {fileName} could not be read: {e.Message}");
                if (BlueprintIndex.IsFileError(e))
                {
                    return null;
                }
            }

            if (loaded.Count >= 128)
            {
                loaded.Remove(loadOrder.Dequeue());
            }
            loadOrder.Enqueue(fileName);
            loaded[fileName] = design;
            return design;
        }

        private static ShipDesign Extract(string fileName, byte[] data)
        {
            Dictionary<IntVec3, RawCell> raw = new Dictionary<IntVec3, RawCell>();
            bool truncated = false;
            int lastZ = 0;
            RawCell current = null;
            // 올라온 설계도는 중간에 잘린 것이 많다. 읽힌 데까지만 쓰고, 잘린 줄에 걸친 배는 버린다.
            try
            {
                using (XmlReader reader = XmlReader.Create(new MemoryStream(data), new XmlReaderSettings { IgnoreWhitespace = true }))
                {
                    while (reader.Read())
                    {
                        if (reader.NodeType != XmlNodeType.Element)
                        {
                            continue;
                        }

                        if (reader.Depth == 1 && reader.Name == "cell")
                        {
                            int x = int.Parse(reader.GetAttribute("x"));
                            lastZ = int.Parse(reader.GetAttribute("z"));
                            current = new RawCell();
                            raw[new IntVec3(x, 0, lastZ)] = current;
                        }
                        else if (reader.Depth == 2 && current != null)
                        {
                            switch (reader.Name)
                            {
                                case "terrain":
                                    current.terrain = reader.GetAttribute("def");
                                    break;
                                case "roof":
                                    current.roof = true;
                                    break;
                                case "item":
                                    int.TryParse(reader.GetAttribute("rot"), out int rot);
                                    (current.items ?? (current.items = new List<(string, string, int)>())).Add((reader.GetAttribute("def"), reader.GetAttribute("stuffDef"), rot));
                                    break;
                            }
                        }
                    }
                }
            }
            catch (XmlException)
            {
                truncated = true;
            }

            IntVec3 enginePos = IntVec3.Invalid;
            foreach (KeyValuePair<IntVec3, RawCell> pair in raw)
            {
                if (pair.Value.items != null && pair.Value.items.Any(i => i.def == "GravEngine"))
                {
                    enginePos = pair.Key;
                    break;
                }
            }

            if (!enginePos.IsValid)
            {
                return null;
            }

            bool IsSubstructure(IntVec3 c) => raw.TryGetValue(c, out RawCell cell) && cell.terrain == "Substructure";
            bool IsFloor(IntVec3 c) => raw.TryGetValue(c, out RawCell cell) && cell.terrain != null && cell.terrain != "Substructure";

            HashSet<IntVec3> hull = new HashSet<IntVec3>();
            Queue<IntVec3> open = new Queue<IntVec3>();
            foreach (IntVec3 c in CellRect.CenteredOn(enginePos, 1))
            {
                if (IsSubstructure(c) && hull.Add(c))
                {
                    open.Enqueue(c);
                }
            }

            while (open.Count > 0)
            {
                IntVec3 c = open.Dequeue();
                foreach (IntVec3 dir in GenAdj.CardinalDirections)
                {
                    IntVec3 n = c + dir;
                    if (IsSubstructure(n) && hull.Add(n))
                    {
                        open.Enqueue(n);
                    }
                }
            }

            // 하부 구조 위에 바닥을 깐 칸은 설계도에 바닥으로만 적힌다. 선체로 완전히 둘러싸인 바닥 덩어리만 배의 일부로 본다.
            Dictionary<IntVec3, string> floored = new Dictionary<IntVec3, string>();
            HashSet<IntVec3> seen = new HashSet<IntVec3>();
            foreach (IntVec3 start in hull.ToList())
            {
                foreach (IntVec3 dir in GenAdj.CardinalDirections)
                {
                    IntVec3 first = start + dir;
                    if (hull.Contains(first) || !IsFloor(first) || !seen.Add(first))
                    {
                        continue;
                    }

                    List<IntVec3> patch = new List<IntVec3> { first };
                    bool enclosed = true;
                    for (int i = 0; i < patch.Count && enclosed; i++)
                    {
                        foreach (IntVec3 d in GenAdj.CardinalDirections)
                        {
                            IntVec3 n = patch[i] + d;
                            if (hull.Contains(n))
                            {
                                continue;
                            }

                            if (!IsFloor(n) || patch.Count > MaxFloorPatch)
                            {
                                enclosed = false;
                                break;
                            }

                            if (seen.Add(n))
                            {
                                patch.Add(n);
                            }
                        }
                    }

                    if (enclosed)
                    {
                        foreach (IntVec3 c in patch)
                        {
                            floored[c] = raw[c].terrain;
                        }
                    }
                }
            }

            foreach (IntVec3 c in floored.Keys)
            {
                hull.Add(c);
            }

            if (hull.Count < MinCells || (truncated && hull.Any(c => c.z >= lastZ)))
            {
                return null;
            }

            CellRect bounds = CellRect.FromCellList(hull);
            IntVec3 origin = bounds.Min;
            ShipDesign design = new ShipDesign { source = fileName, size = new IntVec2(bounds.Width, bounds.Height) };
            bool hasEngine = false;
            foreach (IntVec3 c in hull)
            {
                IntVec3 local = c - origin;
                RawCell cell = raw[c];
                design.cells.Add(local);
                if (cell.roof)
                {
                    design.roofs.Add(local);
                }

                if (floored.TryGetValue(c, out string floorName))
                {
                    TerrainDef floor = DefDatabase<TerrainDef>.GetNamedSilentFail(floorName);
                    if (floor != null && !floor.isFoundation && !floor.temporary && floor.BuildableByPlayer)
                    {
                        design.floors[local] = floor;
                    }
                }

                if (cell.items == null)
                {
                    continue;
                }

                foreach ((string defName, string stuffName, int rot) in cell.items)
                {
                    ThingDef def = defName == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(defName);
                    if (!Usable(def) || (def == ThingDefOf.GravEngine && hasEngine))
                    {
                        continue;
                    }

                    ThingDef stuff = null;
                    if (def.MadeFromStuff)
                    {
                        stuff = stuffName == null ? null : DefDatabase<ThingDef>.GetNamedSilentFail(stuffName);
                        if (stuff == null || !stuff.IsStuff || !def.stuffCategories.Any(cat => stuff.stuffProps.categories.Contains(cat)))
                        {
                            stuff = GenStuff.DefaultStuffFor(def);
                        }
                    }

                    hasEngine |= def == ThingDefOf.GravEngine;
                    design.things.Add(new ShipThing { def = def, stuff = stuff, pos = local, rot = def.rotatable ? new Rot4(rot) : def.defaultPlacingRot });
                }
            }

            return hasEngine ? design : null;
        }

        // 플레이어가 지을 수 있는 건물과 중력 엔진만 옮긴다. 물건, 시체, 폰, 유적 전용 구조물은 뺀다.
        private static bool Usable(ThingDef def)
        {
            return def != null
                && def.category == ThingCategory.Building
                && def.building != null
                && !def.building.isNaturalRock
                && !def.IsFrame
                && !def.IsBlueprint
                && def.destroyable
                && (def.BuildableByPlayer || def == ThingDefOf.GravEngine);
        }
    }
}
