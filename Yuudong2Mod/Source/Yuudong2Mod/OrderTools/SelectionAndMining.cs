using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod.OrderTools
{
    // 지금 선택한 것과 같은 종류(재료 포함)만 드래그로 골라 선택한다. 한 칸만 누르면 그 물건을 새 기준으로 삼는다.
    public class Designator_SelectSimilar : Designator_Things
    {
        private const int SelectionLimit = 200;

        private readonly HashSet<(ThingDef, ThingDef)> constraints = new HashSet<(ThingDef, ThingDef)>();

        private string constraintLabel = string.Empty;

        public Designator_SelectSimilar() : base("SelectSimilar", "selectSimilar")
        {
            soundSucceeded = SoundDefOf.ThingSelected;
        }

        public override IEnumerable<FloatMenuOption> RightClickFloatMenuOptions
        {
            get
            {
                yield return new FloatMenuOption("Yuudong2.OrderTools.SelectSimilar.Map".Translate(), () => SelectOnMap(null));
                yield return new FloatMenuOption("Yuudong2.OrderTools.SelectSimilar.Visible".Translate(), () =>
                {
                    CellRect view = OrderToolsUtility.VisibleRect();
                    SelectOnMap(t => view.Contains(t.Position));
                });
                yield return new FloatMenuOption("Yuudong2.OrderTools.SelectSimilar.Home".Translate(), () =>
                {
                    Area home = Find.CurrentMap.areaManager.Home;
                    SelectOnMap(t => home[t.Position]);
                });
            }
        }

        public override void Selected()
        {
            base.Selected();
            Reindex();
        }

        public void Reindex()
        {
            constraints.Clear();
            List<string> labels = new List<string>();
            foreach (object obj in Find.Selector.SelectedObjects)
            {
                if (obj is Thing thing && thing.def != null && thing.def.selectable && constraints.Add((thing.def, thing.Stuff)))
                {
                    labels.Add(thing.Stuff == null ? thing.def.LabelCap.ToString() : thing.def.LabelCap + " (" + thing.Stuff.LabelCap + ")");
                }
            }

            constraintLabel = labels.Count <= 4 ? string.Join(", ", labels) : string.Join(", ", labels.Take(4)) + " " + "Yuudong2.OrderTools.SelectSimilar.More".Translate(labels.Count - 4);
        }

        private static bool Selectable(Thing thing)
        {
            return thing.def != null && thing.def.selectable && thing.def.label != null && thing.Spawned && (!thing.Position.Fogged(thing.Map) || DebugSettings.godMode);
        }

        private bool Matches(Thing thing)
        {
            return constraints.Count == 0 || constraints.Contains((thing.def, thing.Stuff));
        }

        public override AcceptanceReport CanDesignateThing(Thing t)
        {
            return Selectable(t);
        }

        public override void DesignateThing(Thing t)
        {
            TrySelect(t);
        }

        public bool TrySelect(Thing thing)
        {
            Selector selector = Find.Selector;
            if (!Selectable(thing) || selector.IsSelected(thing) || selector.NumSelected >= SelectionLimit)
            {
                return false;
            }

            selector.Select(thing, false, false);
            return true;
        }

        public override void DesignateMultiCell(IEnumerable<IntVec3> cells)
        {
            List<IntVec3> list = cells.Where(c => c.InBounds(Map)).ToList();
            int selected = 0;
            if (list.Count == 1)
            {
                if (!OrderToolsUtility.ShiftHeld)
                {
                    Find.Selector.ClearSelection();
                }

                foreach (Thing thing in list[0].GetThingList(Map).ToList())
                {
                    if (TrySelect(thing))
                    {
                        selected++;
                        break;
                    }
                }
            }
            else
            {
                Reindex();
                foreach (IntVec3 cell in list)
                {
                    if (cell.Fogged(Map) && !DebugSettings.godMode)
                    {
                        continue;
                    }

                    foreach (Thing thing in cell.GetThingList(Map).ToList())
                    {
                        if (Matches(thing) && TrySelect(thing))
                        {
                            selected++;
                        }
                    }
                }
            }

            Reindex();
            Finalize(selected > 0);
            if (Find.Selector.NumSelected > 0 && Find.MainTabsRoot.OpenTab == MainButtonDefOf.Architect)
            {
                Find.MainTabsRoot.EscapeCurrentTab(false);
            }
        }

        private void SelectOnMap(System.Predicate<Thing> filter)
        {
            Map map = Find.CurrentMap;
            Reindex();
            if (constraints.Count == 0)
            {
                Messages.Message("Yuudong2.OrderTools.SelectSimilar.Nothing".Translate(), MessageTypeDefOf.RejectInput, false);
                return;
            }

            List<Thing> candidates = new List<Thing>();
            foreach ((ThingDef def, ThingDef stuff) in constraints)
            {
                foreach (Thing thing in map.listerThings.ThingsOfDef(def))
                {
                    if (thing.Stuff == stuff && Selectable(thing) && !Find.Selector.IsSelected(thing) && (filter == null || filter(thing)))
                    {
                        candidates.Add(thing);
                    }
                }
            }

            IntVec3 center = Find.CameraDriver.MapPosition;
            candidates.SortBy(t => t.Position.DistanceToSquared(center));
            int count = 0;
            foreach (Thing thing in candidates)
            {
                if (TrySelect(thing))
                {
                    count++;
                }
            }

            if (count < candidates.Count)
            {
                Messages.Message("Yuudong2.OrderTools.SelectSimilar.Part".Translate(count, candidates.Count), MessageTypeDefOf.SilentInput, false);
            }
            else
            {
                Messages.Message("Yuudong2.OrderTools.SelectSimilar.Done".Translate(count), MessageTypeDefOf.SilentInput, false);
            }
        }

        public override void DrawMouseAttachments()
        {
            base.DrawMouseAttachments();
            string text = Find.Selector.NumSelected >= SelectionLimit ? "Yuudong2.OrderTools.SelectSimilar.Limit".Translate().ToString()
                : constraints.Count == 0 ? "Yuudong2.OrderTools.SelectSimilar.Pick".Translate().ToString()
                : "Yuudong2.OrderTools.SelectSimilar.Now".Translate(constraintLabel).ToString();
            OrderToolsUtility.DrawMouseLabel(text);
        }
    }

    // 물건을 선택했을 때 뜨는 "비슷한 것 선택" 버튼. 누르면 드래그 도구를 집어 든다.
    public class Designator_SelectSimilarReverse : Designator_SelectSimilar
    {
        public override AcceptanceReport CanDesignateThing(Thing t)
        {
            return t.def != null && t.def.selectable && t.def.label != null && t.Spawned && !(t is Pawn);
        }

        public override void DesignateThing(Thing t)
        {
        }

        protected override void FinalizeDesignationSucceeded()
        {
            base.FinalizeDesignationSucceeded();
            Find.DesignatorManager.Select(new Designator_SelectSimilar());
        }
    }

    // 채굴 지정을 격자 모양으로 깔아 숨은 광석을 찾는다. 간격은 도구를 우클릭해서 바꾼다.
    public class Designator_StripMine : Designator
    {
        private static readonly int[] Spacings = { 2, 3, 4, 5, 6, 8, 10 };

        public override DrawStyleCategoryDef DrawStyleCategory => DrawStyleCategoryDefOf.FilledRectangle;

        public override bool DragDrawMeasurements => true;

        public override bool Visible => OrderToolsUtility.Active;

        protected override DesignationDef Designation => DesignationDefOf.Mine;

        public Designator_StripMine()
        {
            defaultLabel = "Yuudong2.OrderTools.StripMine".Translate();
            defaultDesc = "Yuudong2.OrderTools.StripMine.Desc".Translate();
            icon = OrderToolsUtility.Icon("stripMine");
            soundDragSustain = SoundDefOf.Designate_DragStandard;
            soundDragChanged = SoundDefOf.Designate_DragStandard_Changed;
            soundSucceeded = SoundDefOf.Designate_Mine;
            useMouseIcon = true;
        }

        public override IEnumerable<FloatMenuOption> RightClickFloatMenuOptions
        {
            get
            {
                GameComponent_OrderTools settings = GameComponent_OrderTools.Instance;
                if (settings == null)
                {
                    yield break;
                }

                foreach (int spacing in Spacings)
                {
                    int chosen = spacing;
                    string mark = settings.stripSpacingX == chosen && settings.stripSpacingZ == chosen ? " ✔" : string.Empty;
                    yield return new FloatMenuOption("Yuudong2.OrderTools.StripMine.Spacing".Translate(chosen) + mark, () =>
                    {
                        settings.stripSpacingX = chosen;
                        settings.stripSpacingZ = chosen;
                    });
                }
            }
        }

        public override AcceptanceReport CanDesignateCell(IntVec3 c)
        {
            return c.InBounds(Map);
        }

        private static bool Mineable(Map map, IntVec3 c)
        {
            return c.Fogged(map) || (c.GetFirstMineable(map)?.def.mineable ?? false);
        }

        // 드래그한 사각형의 왼쪽 아래 모서리에서 시작하는 격자 선 위의 칸.
        private static IEnumerable<IntVec3> GridCells(List<IntVec3> cells)
        {
            if (cells.Count == 0)
            {
                yield break;
            }

            GameComponent_OrderTools settings = GameComponent_OrderTools.Instance;
            int stepX = (settings?.stripSpacingX ?? 5) + 1;
            int stepZ = (settings?.stripSpacingZ ?? 5) + 1;
            int minX = int.MaxValue;
            int minZ = int.MaxValue;
            for (int i = 0; i < cells.Count; i++)
            {
                minX = Mathf.Min(minX, cells[i].x);
                minZ = Mathf.Min(minZ, cells[i].z);
            }

            for (int i = 0; i < cells.Count; i++)
            {
                if ((cells[i].x - minX) % stepX == 0 || (cells[i].z - minZ) % stepZ == 0)
                {
                    yield return cells[i];
                }
            }
        }

        public override void DesignateMultiCell(IEnumerable<IntVec3> cells)
        {
            Map map = Map;
            int count = 0;
            foreach (IntVec3 cell in GridCells(cells.Where(c => c.InBounds(map)).ToList()))
            {
                if (Mineable(map, cell) && map.designationManager.DesignationAt(cell, DesignationDefOf.Mine) == null)
                {
                    map.designationManager.AddDesignation(new Designation(cell, DesignationDefOf.Mine));
                    count++;
                }
            }

            Finalize(count > 0);
        }

        public override void DesignateSingleCell(IntVec3 c)
        {
        }

        public override void RenderHighlight(List<IntVec3> dragCells)
        {
            Map map = Map;
            float y = AltitudeLayer.MetaOverlays.AltitudeFor();
            foreach (IntVec3 cell in GridCells(dragCells))
            {
                if (cell.InBounds(map) && Mineable(map, cell))
                {
                    Graphics.DrawMesh(MeshPool.plane10, new Vector3(cell.x + 0.5f, y, cell.z + 0.5f), Quaternion.identity, DesignatorUtility.DragHighlightCellMat, 0);
                }
            }
        }
    }
}
