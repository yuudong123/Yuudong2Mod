using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace Yuudong2Mod
{
    [StaticConstructorOnStartup]
    public class Designator_ReplaceStuff : Designator
    {
        private static readonly Texture2D Icon = ContentFinder<Texture2D>.Get("UI/Designators/Paint_Top");
        private static readonly Vector2 DragPriceDrawOffset = new Vector2(19f, 17f);

        private ThingDef stuffDef = ThingDefOf.WoodLog;

        public Designator_ReplaceStuff()
        {
            soundDragSustain = SoundDefOf.Designate_DragBuilding;
            soundDragChanged = SoundDefOf.Designate_DragStandard_Changed;
            soundSucceeded = SoundDefOf.Designate_PlaceBuilding;
            defaultLabel = "Yuudong2.Replace.Label".Translate();
            defaultDesc = "Yuudong2.Replace.Desc".Translate();
            icon = Icon;
        }

        public override DrawStyleCategoryDef DrawStyleCategory => DrawStyleCategoryDefOf.FilledRectangle;

        public override GizmoResult GizmoOnGUI(Vector2 topLeft, float maxWidth, GizmoRenderParms parms)
        {
            GizmoResult result = base.GizmoOnGUI(topLeft, maxWidth, parms);
            float width = GetWidth(maxWidth);
            Widgets.ThingIcon(new Rect(topLeft.x + width / 2f, topLeft.y, width / 2f, width / 2f), stuffDef);
            return result;
        }

        public override void ProcessInput(Event ev)
        {
            if (!CheckCanInteract())
            {
                return;
            }

            List<FloatMenuOption> options = new List<FloatMenuOption>();
            foreach (ThingDef stuff in Map.resourceCounter.AllCountedAmounts.Keys)
            {
                if (!stuff.IsStuff || (!DebugSettings.godMode && Map.listerThings.ThingsOfDef(stuff).Count == 0))
                {
                    continue;
                }

                ThingDef chosen = stuff;
                options.Add(new FloatMenuOption(stuff.LabelCap, () =>
                {
                    base.ProcessInput(ev);
                    Find.DesignatorManager.Select(this);
                    stuffDef = chosen;
                }, stuff));
            }

            if (options.Count == 0)
            {
                Messages.Message("NoStuffsToBuildWith".Translate(), MessageTypeDefOf.RejectInput, false);
                return;
            }

            Find.WindowStack.Add(new FloatMenu(options) { vanishIfMouseDistant = true });
            Find.DesignatorManager.Select(this);
        }

        public override AcceptanceReport CanDesignateCell(IntVec3 cell)
        {
            if (!cell.InBounds(Map))
            {
                return false;
            }

            return ReplaceStuffUtility.FindReplaceable(cell, Map, stuffDef) != null;
        }

        public override void DesignateSingleCell(IntVec3 cell)
        {
            Thing thing = ReplaceStuffUtility.FindReplaceable(cell, Map, stuffDef);
            if (thing != null)
            {
                ReplaceStuffUtility.DoReplace(thing, stuffDef);
            }
        }

        public override void DrawMouseAttachments()
        {
            base.DrawMouseAttachments();
            if (ArchitectCategoryTab.InfoRect.Contains(UI.MousePositionOnUIInverted))
            {
                return;
            }

            int total = 0;
            foreach (IntVec3 cell in Find.DesignatorManager.Dragger.DragCells)
            {
                Thing thing = ReplaceStuffUtility.FindReplaceable(cell, Map, stuffDef);
                if (thing != null && !(thing is Frame) && !(thing is Blueprint))
                {
                    total += ReplaceStuffUtility.StuffCountFor(GenConstruct.BuiltDefOf(thing.def), stuffDef);
                }
            }

            Vector2 origin = Event.current.mousePosition + DragPriceDrawOffset;
            GUI.color = stuffDef.uiIconColor;
            GUI.DrawTexture(new Rect(origin.x, origin.y, 27f, 27f), stuffDef.uiIcon);
            string text = total.ToString();
            if (Map.resourceCounter.GetCount(stuffDef) < total)
            {
                GUI.color = Color.red;
                text += " (" + "NotEnoughStoredLower".Translate() + ")";
            }
            else
            {
                GUI.color = Color.white;
            }

            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(new Rect(origin.x + 29f, origin.y, 999f, 29f), text);
            Text.Anchor = TextAnchor.UpperLeft;
            GUI.color = Color.white;
        }

        public override void SelectedUpdate()
        {
            if (ArchitectCategoryTab.InfoRect.Contains(UI.MousePositionOnUIInverted))
            {
                return;
            }

            IntVec3 cell = UI.MouseCell();
            if (cell.InBounds(Map))
            {
                Color color = CanDesignateCell(cell).Accepted ? new Color(0.5f, 1f, 0.6f, 0.4f) : new Color(1f, 0f, 0f, 0.4f);
                GhostDrawer.DrawGhostThing(cell, Rot4.North, stuffDef, null, color, AltitudeLayer.Blueprint);
            }
        }

        public override void DrawPanelReadout(ref float curY, float width)
        {
            Widgets.InfoCardButton(width - 24f - 6f, 6f, stuffDef);
            Text.Font = GameFont.Tiny;
        }

        public override void RenderHighlight(List<IntVec3> dragCells)
        {
            DesignatorUtility.RenderHighlightOverSelectableCells(this, dragCells);
        }
    }

    // ---------- Frame의 비가상 메서드를 교체 프레임용으로 돌린다 ----------
}
