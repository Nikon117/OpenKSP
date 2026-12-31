// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;

namespace OpenKSP.TouchLayer
{
    // The pad and its editor share the stock actions available in each scene.
    public static partial class Contexts
    {
        public static bool Active(string action)
        {
            switch (action)
            {
                case "RCS_TOGGLE": return Rcs;
                case "SAS_TOGGLE": return Sas;
                case "PRECISION_CTRL": return current.Precision;
                case "UIMODE_DOCKING": return current.PanelReady && current.Panel == FlightUIMode.DOCKING;
                case "UIMODE_STAGING": return current.PanelReady && current.Panel == FlightUIMode.STAGING;
                case "Docking_toggleRotLin": return Active("UIMODE_DOCKING") && current.Rotation;
                case "MAP_VIEW_TOGGLE": return Mode == "Map";
                case "CAMERA_MODE": return Mode == "IVA";
                case "CAMERA_MOUSE_TOGGLE": return current.MouseLook;
                case "NAVBALL_TOGGLE": return current.Navball;
                case "TOGGLE_UI": return current.UIHidden;
                case "TOGGLE_LABELS": return current.Labels;
                case "TOGGLE_TEMP_GAUGES": return current.HeatGauges;
                case "TOGGLE_TEMP_OVERLAY": return current.HeatOverlay;
                case "TOGGLE_FLIGHT_FORCES": return current.Forces;
                case "TOGGLE_SPACENAV_FLIGHT_CONTROL": return current.SpaceNav;
                case "EVA_TogglePack": return Pack;
                case "EVA_Lights": return current.Lamp;
                case "EVA_Helmet": return current.Helmet;
                case "EVA_ToggleMovementMode": return current.CharacterFrame;
                case "EVA_CONSTRUCTION_MODE_TOGGLE": return current.Construction;
                case "EVA_ChuteDeploy": return current.Chute;
                case "PAUSE": return current.Paused;
                case "Editor_toggleAngleSnap": return current.Snap;
                case "Editor_modePlace": return IsEditor && current.EditorTool == ConstructionMode.Place;
                case "Editor_modeOffset": return IsEditor && current.EditorTool == ConstructionMode.Move;
                case "Editor_modeRotate": return IsEditor && current.EditorTool == ConstructionMode.Rotate;
                case "Editor_modeRoot": return IsEditor && current.EditorTool == ConstructionMode.Root;
            }
            KSPActionGroup group;
            return FlightView && action != null && switches.TryGetValue(action, out group) && (current.Switches & group) != 0;
        }

        private static readonly Dictionary<string, KSPActionGroup> switches = new Dictionary<string, KSPActionGroup> {
            { "LANDING_GEAR", KSPActionGroup.Gear }, { "HEADLIGHT_TOGGLE", KSPActionGroup.Light },
            { "BRAKES", KSPActionGroup.Brakes }
        };

        // Each row gives alternating exact GameSettings names and short captions.
        // Scope.None actions require separate protected controls, never slide menus.
        [Flags]
        private enum Scope
        {
            None = 0, Center = 1, Tracking = 2, Editor = 4, Ship = 8, Eva = 16,
            Map = 32, Camera = 64, Docking = 128, Jetpack = 256, Thrust = 512,
            Translate = 1024, Board = 2048, Rover = 4096, Cockpit = 8192, Internal = 16384, Navigator = 32768,
            Flying = Ship | Eva | Map, World = Center | Tracking | Flying, Common = World | Editor
        }

        private sealed class Row
        {
            public string Group;
            public Scope Scope;
            public string[] Fields;
        }

        private static readonly List<Row> rows = new List<Row>();
        private static readonly Dictionary<string, string> titles = new Dictionary<string, string>();
        private static readonly List<string> fields = new List<string>();
        private static readonly string[] none = new string[0];
        private static string[] groups = none;
        private static readonly Dictionary<string, string[]> actions = new Dictionary<string, string[]>();
        private static Scope shown;

        private static void Register(string group, Scope scope, string pairs)
        {
            var words = pairs.Split(' ');
            var names = new string[words.Length / 2];
            for (int i = 0; i < words.Length; i += 2)
            {
                titles.Add(words[i], words[i + 1]);
                fields.Add(words[i]);
                names[i / 2] = words[i];
            }
            rows.Add(new Row { Group = group, Scope = scope, Fields = names });
        }

        static Contexts()
        {
            Register("", Scope.None, "LAUNCH_STAGES 分级 AbortActionGroup 中止 QUICKLOAD 快读 EVA_ChuteDeploy 开伞");
            Register("设备", Scope.Ship, "LANDING_GEAR 起落架 BRAKES 刹车 HEADLIGHT_TOGGLE 灯光 RCS_TOGGLE RCS SAS_TOGGLE SAS SAS_HOLD 按住SAS PRECISION_CTRL 精细");
            Register("驾驶", Scope.Ship, "UIMODE_STAGING 分级模式 UIMODE_DOCKING 对接模式");
            Register("驾驶", Scope.Docking, "Docking_toggleRotLin 转动平移");
            Register("平移", Scope.Translate, "TRANSLATE_UP 上移 TRANSLATE_DOWN 下移 TRANSLATE_LEFT 左移 TRANSLATE_RIGHT 右移 TRANSLATE_FWD 前进 TRANSLATE_BACK 后退");
            Register("车轮", Scope.Ship, "WHEEL_STEER_LEFT 左转 WHEEL_STEER_RIGHT 右转 WHEEL_THROTTLE_UP 驱动 WHEEL_THROTTLE_DOWN 倒车");
            Register("姿态", Scope.Ship, "PITCH_DOWN 低头 PITCH_UP 抬头 YAW_LEFT 左偏 YAW_RIGHT 右偏 ROLL_LEFT 左滚 ROLL_RIGHT 右滚");
            Register("油门", Scope.Ship, "THROTTLE_UP 增大 THROTTLE_DOWN 减小 THROTTLE_FULL 全油门 THROTTLE_CUTOFF 切断");
            string custom = "";
            for (int i = 1; i <= 10; ++i)
            {
                string field = "CustomActionGroup" + i;
                switches.Add(field, (KSPActionGroup)((int)KSPActionGroup.Custom01 << (i - 1)));
                custom += field + " 动作" + i + " ";
            }
            Register("动作组", Scope.Ship, custom + "AGROUP_SELECT_PREV 上一组 AGROUP_SELECT_NEXT 下一组");
            Register("行走", Scope.Eva, "EVA_forward 前行 EVA_back 后退 EVA_left 左移 EVA_right 右移 EVA_yaw_left 左转 EVA_yaw_right 右转 EVA_Jump 跳跃 EVA_Run 奔跑 EVA_ToggleMovementMode 换朝向");
            Register("宇航服", Scope.Jetpack, "EVA_TogglePack 背包");
            Register("宇航服", Scope.Eva, "EVA_Lights 头灯 EVA_Helmet 头盔 EVA_CONSTRUCTION_MODE_TOGGLE 建造 EVA_Use 抓取使用 EVA_Orient 调正");
            Register("宇航服", Scope.Board, "EVA_Board 登舱");
            Register("背包", Scope.Thrust, "EVA_Pack_up 上升 EVA_Pack_down 下降 EVA_Pack_left 左移 EVA_Pack_right 右移 EVA_Pack_forward 前进 EVA_Pack_back 后退");
            Register("编辑", Scope.Editor, "Editor_modePlace 放置 Editor_modeOffset 偏移 Editor_modeRotate 旋转 Editor_modeRoot 根部件 Editor_coordSystem 坐标系 Editor_partSearch 搜索");
            Register("对称", Scope.Editor, "Editor_toggleSymMethod 对称方式 Editor_toggleSymMode 对称数 Editor_toggleAngleSnap 吸附 Editor_fineTweak 微调 Editor_zoomScrollModifier 缩放键");
            Register("旋转", Scope.Editor, "Editor_pitchUp 上转 Editor_pitchDown 下转 Editor_yawLeft 左偏 Editor_yawRight 右偏 Editor_rollLeft 左滚 Editor_rollRight 右滚 Editor_resetRotation 复位");
            Register("视角", Scope.Flying, "MAP_VIEW_TOGGLE 地图 NAVBALL_TOGGLE 导航球");
            Register("视角", Scope.Cockpit, "CAMERA_MODE 舱内外");
            Register("视角", Scope.Camera, "CAMERA_NEXT 换视角 CAMERA_MOUSE_TOGGLE 鼠标视角");
            // SpaceCenterCamera2 uses literal key codes and the mouse wheel.
            Register("视角", Scope.Tracking | Scope.Flying | Scope.Editor, "ZOOM_IN 拉近 ZOOM_OUT 拉远 CAMERA_ORBIT_UP 仰视 CAMERA_ORBIT_DOWN 俯视 CAMERA_ORBIT_LEFT 左旋 CAMERA_ORBIT_RIGHT 右旋");
            Register("视角", Scope.Tracking | Scope.Map | Scope.Internal, "CAMERA_RESET 重置");
            Register("视角", Scope.Editor, "SCROLL_VIEW_UP 视图上移 SCROLL_VIEW_DOWN 视图下移");
            Register("视角", Scope.Editor | Scope.Ship, "SCROLL_ICONS_UP 分级上移 SCROLL_ICONS_DOWN 分级下移");
            // VesselSwitching.Update returns before reading these keys in map
            // view. PlanetariumCamera reads Tab / Shift+Tab directly instead.
            Register("焦点", Scope.Camera, "FOCUS_PREV_VESSEL 上一船 FOCUS_NEXT_VESSEL 下一船");
            Register("时间", Scope.World, "TIME_WARP_INCREASE 加速 TIME_WARP_DECREASE 减速 TIME_WARP_STOP 常速");
            Register("时间", Scope.Common, "PAUSE 暂停");
            Register("存档", Scope.Center | Scope.Flying, "QUICKSAVE 快存");
            Register("显示", Scope.Common, "TOGGLE_UI 界面 TAKE_SCREENSHOT 截图 MODIFIER_KEY 修饰键");
            Register("显示", Scope.Flying, "TOGGLE_STATUS_SCREEN 飞行报告 TOGGLE_LABELS 标签 TOGGLE_TEMP_GAUGES 温度条 TOGGLE_TEMP_OVERLAY 热成像 TOGGLE_FLIGHT_FORCES 受力");
            Register("外设", Scope.Navigator, "TOGGLE_SPACENAV_FLIGHT_CONTROL 三维控制 TOGGLE_SPACENAV_ROLL_LOCK 滚转锁");
        }

        static partial void AuditActions()
        {
            Scope scope = Scope.None;
            if (!Locked && !TextEntry)
            {
                if (Mode == "KSC") scope = Scope.Center;
                else if (Mode == "Tracking") scope = Scope.Tracking;
                else if (IsEditor) scope = Scope.Editor;
                else if (Mode == "Map") scope = Scope.Map;
                else if (Mode == "EVA")
                {
                    scope = Scope.Eva | Scope.Camera;
                    if (current.HasPack) scope |= Scope.Jetpack;
                    if (Pack) scope |= Scope.Thrust;
                    if (current.Airlock) scope |= Scope.Board;
                }
                if (FlightView)
                {
                    scope |= Scope.Ship;
                    if (Mode != "Map") scope |= Scope.Camera | Scope.Cockpit;
                    if (Mode == "IVA") scope |= Scope.Internal;
                    if (Mode == "Docking") scope |= Scope.Docking;
                    if (Mode == "Rover") scope |= Scope.Rover;
                    if (Rcs) scope |= Scope.Translate;
                    if (current.HasSpaceNav) scope |= Scope.Navigator;
                }
            }
            if (shown == scope) return;
            shown = scope;
            actions.Clear();
            var order = new List<string>();
            if ((scope & Scope.Rover) != 0) order.Add("车轮");
            foreach (var row in rows)
            {
                if ((scope & row.Scope) == 0) continue;
                string[] earlier;
                if (!actions.TryGetValue(row.Group, out earlier))
                {
                    if (!order.Contains(row.Group)) order.Add(row.Group);
                    actions.Add(row.Group, row.Fields);
                }
                else
                {
                    var combined = new string[earlier.Length + row.Fields.Length];
                    earlier.CopyTo(combined, 0);
                    row.Fields.CopyTo(combined, earlier.Length);
                    actions[row.Group] = combined;
                }
            }
            groups = order.ToArray();
        }

        public static string Caption(string action)
        {
            string title;
            return action != null && titles.TryGetValue(action, out title) ? title : action ?? "";
        }

        // Shared arrays are for enumeration only. Clone before editing a layout.
        public static string[] Groups() { return groups; }
        public static string[] Actions(string group)
        {
            string[] items;
            return group != null && actions.TryGetValue(group, out items) ? items : none;
        }

        public static string[] AllActions() { return fields.ToArray(); }
    }
}
