// SPDX-License-Identifier: GPL-3.0-or-later
using KSP.UI.Screens;
using KSP.UI.Screens.Editor;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace OpenKSP.TouchLayer
{
    // Keep ownership from touch-down to release, even across panel boundaries.
    internal sealed class EditorGesture
    {
        internal enum Target { Standard, Building, Palette }
        internal Target Origin { get; private set; }
        internal bool OverInterface {get;private set;}
        internal static bool OverUI(Vector2 point)
        {
            var system=EventSystem.current;
            if(system==null)return false;
            var hits=new System.Collections.Generic.List<RaycastResult>();
            system.RaycastAll(new PointerEventData(system){position=point,pressPosition=point},hits);
            foreach(var hit in hits)if(hit.module is GraphicRaycaster && hit.gameObject!=null)return true;
            return false;
        }
        internal bool Sliding { get; private set; }
        ScrollRect scroll;
        PointerEventData data;
        bool closeDetails, closeSettings;

        internal static bool CanDismiss(bool carrying, bool part)
        {
            return !carrying && !part;
        }

        static bool HasSettings(UIPartActionController actions)
        {
            if (actions == null || actions.windows == null) return false;
            foreach (var window in actions.windows)
                if (window != null && window.isActiveAndEnabled && !window.Pinned) return true;
            return false;
        }

        // Sample before moving the cursor. A normal hover may disappear as
        // soon as the stock UI receives OnPointerExit on the following frame.
        void CheckBlank(Vector2 p)
        {
            var master = PartListTooltipMasterController.Instance;
            bool details = master != null && master.currentTooltip != null && master.displayExtendedInfo;
            bool settings = HasSettings(UIPartActionController.Instance);
            if (!details && !settings) return;
            var logic = EditorLogic.fetch;
            if (logic == null || logic.editorCamera == null) return;
            RaycastHit hit;
            // EditorLogic's pick mask plus layer 21 for unattached parts.
            int mask = LayerUtil.DefaultEquivalent | (1 << 1) | (1 << 8) | (1 << 26) | (1 << 21);
            bool part = Physics.Raycast(logic.editorCamera.ScreenPointToRay(p), out hit, 1000f, mask)
                        && hit.collider != null && hit.collider.GetComponentInParent<Part>() != null;
            if (!CanDismiss(EditorLogic.SelectedPart != null, part)) return;
            closeDetails = details;
            closeSettings = settings;
        }

        internal bool DismissBlankTap()
        {
            if (!closeDetails && !closeSettings) return false;
            if (closeDetails)
            {
                var master = PartListTooltipMasterController.Instance;
                var ui = KSP.UI.UIMasterController.Instance;
                if (master != null) master.displayExtendedInfo = false;
                if (ui != null && ui.CurrentTooltip is PartListTooltipController)
                    ui.DespawnTooltip(ui.CurrentTooltip);
            }
            var actions = UIPartActionController.Instance;
            // Stock SelectPart uses false. The true branch skips crewed
            // inventory modules even when nothing is held in the inventory.
            if (closeSettings && HasSettings(actions)) actions.Deselect(false);
            return true;
        }

        internal static Target Classify(bool palette, bool ui, bool placing)
        {
            if (palette) return Target.Palette;
            return !ui && placing ? Target.Building : Target.Standard;
        }

        internal void Begin(Vector2 p)
        {
            var system = EventSystem.current;
            if (system == null) return;
            var probe = new PointerEventData(system) { position = p, pressPosition = p };
            var hits = new System.Collections.Generic.List<RaycastResult>();
            system.RaycastAll(probe, hits);
            foreach (var hit in hits)
            {
                if (!(hit.module is GraphicRaycaster) || hit.gameObject == null) continue;
                var list = EditorPartList.Instance;
                var panel = list == null ? null : list.partListScrollRect;
                // Preserve native controls, including the scrollbar, search,
                // inspector sliders and controls on top of the palette.
                if (panel != null && panel.isActiveAndEnabled &&
                    hit.gameObject.GetComponentInParent<ScrollRect>() == panel &&
                    hit.gameObject.GetComponentInParent<Scrollbar>() == null &&
                    hit.gameObject.GetComponentInParent<Slider>() == null)
                {
                    scroll = panel;
                    data = probe;
                    data.pointerPressRaycast = hit;
                    data.pointerCurrentRaycast = hit;
                    scroll.StopMovement();
                }
                // A hover tooltip can still cover the build area on the first
                // frame after picking an icon. It disappears as the cursor
                // leaves the list and must not turn preview motion into a drop.
                bool transient = Contexts.Placing && EditorLogic.SelectedPart != null &&
                    hit.gameObject.GetComponentInParent<PartListTooltip>() != null;
                OverInterface=!transient;
                Origin = Classify(scroll != null, !transient, Contexts.Placing);
                return;
            }
            Origin = Classify(false, false, Contexts.Placing);
            CheckBlank(p);
        }

        internal void Slide(Vector2 p)
        {
            bool first = !Sliding;
            Sliding = true;
            if (scroll == null || !scroll.isActiveAndEnabled) return;
            if (first)
            {
                scroll.OnInitializePotentialDrag(data);
                scroll.OnBeginDrag(data);
                data.dragging = true;
            }
            data.delta = p - data.position;
            data.position = p;
            scroll.OnDrag(data);
        }

        internal void Clear()
        {
            if (scroll != null && scroll.isActiveAndEnabled && data != null && data.dragging)
                scroll.OnEndDrag(data);
            data = null;
            scroll = null;
            Sliding = OverInterface = false;
            closeDetails = closeSettings = false;
            Origin = Target.Standard;
        }
    }
}
