// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace OpenKSP.TouchLayer
{
    // Read once per Update on Unity's main thread. No input sampling, gameplay
    // writes, or retained Unity objects across scene and vessel changes.
    public static partial class Contexts
    {
        public static string Mode { get; private set; } = "Loading";
        public static string Subject { get; private set; } = "";
        public static bool FlightView { get; private set; }
        internal static bool WheelDrive { get {return FlightView && current.Type==VesselType.Rover;} }
        public static bool Rcs { get; private set; }
        public static bool Sas { get; private set; }
        public static bool Pack { get; private set; }
        public static bool TextEntry { get; private set; }
        public static bool Locked { get; private set; }
        public static bool InSettings { get { return current.Scene == GameScenes.SETTINGS; } }

        // Value-only snapshots also allow replay without a running player.
        internal struct Frame
        {
            internal GameScenes Scene;
            internal EditorFacility Facility;
            internal ConstructionMode EditorTool;
            internal Guid VesselId;
            internal int VesselInstance, CrewInstance;
            internal VesselType Type;
            internal FlightUIMode Panel;
            internal KSPActionGroup Switches;
            internal ControlTypes Locks;
            internal bool Paused, Modal, Text, Ready, Map, Inside, PanelReady;
            internal bool HasPack, Jetpack, Lamp, Helmet, Construction, CharacterFrame, Chute, Airlock;
            internal bool Precision, Rotation, HasSpaceNav, SpaceNav, MouseLook, Navball, Snap, UIHidden;
            internal bool Labels, HeatGauges, HeatOverlay, Forces;
        }

        private static Frame current;

        // KSP 1.12.5 has no public modal list or airlock property. Read the
        // same collections as UIMasterController and KerbalEVA.SetupFSM.
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static readonly FieldInfo Dialogs = typeof(KSP.UI.UIMasterController).GetField("modalDialogs", Private);
        private static readonly FieldInfo Airlock = typeof(KerbalEVA).GetField("currentAirlockPart", Private);
        private static readonly FieldInfo Ladders = typeof(KerbalEVA).GetField("currentLadderTriggers", Private);

        private static bool InputFocused()
        {
            var system = EventSystem.current;
            var selected = system == null ? null : system.currentSelectedGameObject;
            if (selected == null) return false;
            var tmp = selected.GetComponent<TMPro.TMP_InputField>();
            if (tmp != null && tmp.isFocused) return true;
            var field = selected.GetComponent<InputField>();
            return field != null && field.isFocused;
        }

        private static bool ModalOpen(KSP.UI.UIMasterController ui)
        {
            var dialogs = Dialogs?.GetValue(ui) as List<CanvasGroup>;
            if (dialogs != null)
                for (int i = dialogs.Count - 1; i >= 0; --i)
                    if (dialogs[i] != null && dialogs[i].isActiveAndEnabled) return true;
            return false;
        }

        private static void ReadEVA(KerbalEVA eva, ref Frame f)
        {
            if (eva == null || !eva.Ready || eva.fsm == null || !eva.fsm.Started) return;
            f.Ready = true;
            f.CrewInstance = eva.GetInstanceID();
            f.HasPack = eva.HasJetpack;
            f.Jetpack = eva.JetpackDeployed;
            f.Lamp = eva.lampOn;
            f.Construction = eva.InConstructionMode;
            // CharacterFrameMode is forced on while the jetpack is out. The
            // movement toggle itself is persisted independently by KSP.
            f.CharacterFrame = eva.CharacterFrameModeToggle;
            f.Chute = eva.IsChuteState;
            var crew = eva.part == null ? null : eva.part.protoModuleCrew;
            f.Helmet = crew != null && crew.Count > 0 && crew[0] != null && crew[0].hasHelmetOn;
            var triggers = Ladders?.GetValue(eva) as List<Collider>;
            f.Airlock = (Airlock?.GetValue(eva) as Part) != null &&
                (eva.fsm.CurrentState == eva.st_ladder_idle || triggers == null || triggers.Count == 0) &&
                !EVAConstructionModeController.MovementRestricted;
        }

        private static void ReadFlight(ref Frame f)
        {
            if (!FlightGlobals.ready || FlightGlobals.fetch == null) return;
            var ship = FlightGlobals.ActiveVessel;
            if (ship == null) return;
            f.VesselId = ship.id;
            f.VesselInstance = ship.GetInstanceID();
            f.Type = ship.vesselType;
            f.Map = MapView.MapIsEnabled;
            var camera = CameraManager.Instance;
            f.Inside = camera != null && (camera.currentCameraMode == CameraManager.CameraMode.IVA ||
                                           camera.currentCameraMode == CameraManager.CameraMode.Internal);
            if (f.Inside && camera.IVACameraActiveKerbal != null)
                f.CrewInstance = camera.IVACameraActiveKerbal.GetInstanceID();
            var ui = FlightUIModeController.Instance;
            if (ui != null)
            {
                f.PanelReady = true;
                f.Panel = ui.Mode;
                var panel = ui.navBall as KSP.UI.UIPanelTransitionToggle;
                f.Navball = panel != null && panel.expanded;
            }
            f.Labels = GameSettings.FLT_VESSEL_LABELS;
            f.HeatGauges = GameSettings.TEMPERATURE_GAUGES_MODE != 0;
            if (PhysicsGlobals.Instance != null)
            {
                f.HeatOverlay = PhysicsGlobals.ThermalColorsDebug;
                f.Forces = PhysicsGlobals.AeroForceDisplay;
            }
            if (ship.isEVA)
            {
                ReadEVA(ship.evaController, ref f);
                return;
            }
            var groups = ship.ActionGroups;
            if (groups == null || groups.groups == null || groups.groups.Count < BaseAction.ActionGroupsLength) return;
            f.Ready = true;
            for (int flag = (int)KSPActionGroup.Gear; flag <= (int)KSPActionGroup.Custom10; flag <<= 1)
                if (groups[(KSPActionGroup)flag]) f.Switches |= (KSPActionGroup)flag;
            var input = FlightInputHandler.fetch;
            f.Precision = input != null && input.precisionMode;
            f.Rotation = InputBinding.linRotState;
            f.HasSpaceNav = SpaceNavigator.Available && SpaceNavigator.Instance != null &&
                            !(SpaceNavigator.Instance is SpaceNavigatorNoDevice);
            f.SpaceNav = f.HasSpaceNav && FlightInputHandler.SPACENAV_USE_AS_FLIGHT_CONTROL;
        }

        public static void Refresh()
        {
            var f = new Frame { Scene = HighLogic.LoadedScene };
            if (f.Scene != GameScenes.LOADING && f.Scene != GameScenes.LOADINGBUFFER && f.Scene != GameScenes.PSYSTEM)
            {
                f.Text = InputFocused();
                f.Locks = (ControlTypes)InputLockManager.LockMask;
                f.Paused = (PauseMenu.exists && PauseMenu.isOpen) || (f.Scene == GameScenes.FLIGHT && FlightDriver.Pause);
                var ui = KSP.UI.UIMasterController.Instance;
                if (ui != null)
                {
                    f.Modal = ModalOpen(ui);
                    f.UIHidden = !ui.IsUIShowing;
                }
                f.MouseLook = CameraMouseLook.MouseLocked;
                if (f.Scene == GameScenes.EDITOR)
                {
                    f.Facility = EditorDriver.editorFacility;
                    f.Ready = EditorLogic.fetch != null;
                    if (f.Ready) f.EditorTool = EditorLogic.fetch.EditorConstructionMode;
                    f.Snap = GameSettings.VAB_USE_ANGLE_SNAP;
                }
                else if (f.Scene == GameScenes.FLIGHT) ReadFlight(ref f);
            }
            Apply(f);
        }

        private static string SceneMode(Frame f)
        {
            if (f.Paused) return "Paused";
            switch (f.Scene)
            {
                case GameScenes.LOADING:
                case GameScenes.LOADINGBUFFER:
                case GameScenes.PSYSTEM: return "Loading";
                case GameScenes.SPACECENTER: return "KSC";
                case GameScenes.TRACKSTATION: return "Tracking";
                case GameScenes.EDITOR:
                    if (!f.Ready) return "Loading";
                    return f.Facility == EditorFacility.SPH ? "SPH" : f.Facility == EditorFacility.VAB ? "VAB" : "Loading";
                case GameScenes.FLIGHT:
                    if (!f.Ready) return "Loading";
                    if (f.Map) return "Map";
                    if (f.Type == VesselType.EVA) return "EVA";
                    if (f.Inside) return "IVA";
                    if (f.PanelReady && f.Panel == FlightUIMode.DOCKING) return "Docking";
                    return f.Type == VesselType.Rover ? "Rover" : "Flight";
                default: return "Menu";
            }
        }

        private static bool AllLocked(ControlTypes mask, ControlTypes controls)
        {
            return (mask & controls) == controls;
        }

        internal static void Apply(Frame f)
        {
            bool ready = f.Scene == GameScenes.FLIGHT && f.Ready;
            bool eva = ready && f.Type == VesselType.EVA;
            if (!ready) Subject = "";
            else if (Subject.Length == 0 || f.VesselId != current.VesselId ||
                     f.VesselInstance != current.VesselInstance || f.CrewInstance != current.CrewInstance)
                Subject = f.VesselId.ToString("N") + "/" + f.VesselInstance + "/" + f.CrewInstance;
            current = f;
            Mode = SceneMode(f);
            TextEntry = f.Text;
            // IsLocked(composite) means ANY bit, including a single staging or
            // camera lock. Leave partial restrictions to KSP's input handlers.
            // MAPVIEW includes EVA_INPUT. Its controls must remain available
            // for leaving the map even when the selected vessel is an EVA.
            Locked = f.Paused || f.Modal || AllLocked(f.Locks, ControlTypes.All) ||
                     (ready && AllLocked(f.Locks, ControlTypes.ALL_SHIP_CONTROLS)) ||
                     (Mode == "EVA" && AllLocked(f.Locks, ControlTypes.EVA_INPUT));
            FlightView = ready && !eva && !f.Paused;
            Rcs = FlightView && (f.Switches & KSPActionGroup.RCS) != 0;
            Sas = FlightView && (f.Switches & KSPActionGroup.SAS) != 0;
            Pack = Mode == "EVA" && f.HasPack && f.Jetpack;
            AuditActions();
        }

        static partial void AuditActions();
#if OPENKSP_CONTROLS
        internal static bool Switched(KSPActionGroup group) { return (current.Switches & group) != 0; }
#endif
        internal static bool IsEditor { get { return Mode == "VAB" || Mode == "SPH"; } }
        internal static bool Placing { get { return IsEditor && current.EditorTool == ConstructionMode.Place; } }
    }
}
