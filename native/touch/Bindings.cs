// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    public static class Bindings
    {
        // An input may start and end between physics steps. Each clock consumes
        // transitions in order. Reads within one step always see the same value.
        struct Sample
        {
            int pending;
            public bool held, previous;
            public void Push() { ++pending; }
            public void Advance()
            {
                previous = held;
                if (pending != 0) { held = !held; --pending; }
            }
            public bool Idle { get { return !held && !previous && pending == 0; } }
        }

        sealed class Button
        {
            public bool pressed;
            public Sample update, physics;
            public string action, name;
            public KeyBinding binding;
            public KeyCode code;
            public int slot;

            public void Set(bool value)
            {
                if (value == pressed) return;
                pressed = value;
                update.Push();
                physics.Push();
            }

            public bool Matches(KeyCodeExtended key)
            {
                return key != null && key.code == code && key.name == name;
            }

            public Sample Read() { return Time.inFixedTimeStep ? physics : update; }
        }

        sealed class Stick
        {
            public string action;
            public AxisBinding axis;
            public float value, physical;
            public bool sampled, pending;
        }

        static readonly Dictionary<string, FieldInfo> fields = new Dictionary<string, FieldInfo>();
        static readonly Dictionary<KeyBinding, Button> actions = new Dictionary<KeyBinding, Button>();
        static readonly Dictionary<KeyCode, Button> keys = new Dictionary<KeyCode, Button>();
        static readonly Dictionary<AxisBinding, Stick> axes = new Dictionary<AxisBinding, Stick>();
        static readonly List<Button> buttons = new List<Button>();
        static readonly List<Stick> sticks = new List<Stick>();
        static int lastFrame = -1;
        static Stick releasedThrottle;
        static bool throttleDue;

        static object Resolve(string action)
        {
            if (String.IsNullOrEmpty(action)) return null;
            FieldInfo field;
            if (!fields.TryGetValue(action, out field))
            {
                const string prefix = "AXIS_CUSTOM[";
                if (action.StartsWith(prefix, StringComparison.Ordinal))
                {
                    int end = action.IndexOf(']'), index;
                    AxisKeyBindingList list = GameSettings.AXIS_CUSTOM;
                    if (list == null || end <= prefix.Length ||
                        !Int32.TryParse(action.Substring(prefix.Length, end - prefix.Length), out index) ||
                        index < 0 || index >= list.Length) return null;
                    AxisKeyBinding entry = list[index];
                    if (entry == null) return null;
                    switch (action.Substring(end + 1))
                    {
                        case "": case ".axisBinding": return entry.axisBinding;
                        case ".plusKeyBinding": return entry.plusKeyBinding;
                        case ".minusKeyBinding": return entry.minusKeyBinding;
                        default: return null;
                    }
                }
                field = typeof(GameSettings).GetField(action, BindingFlags.Public | BindingFlags.Static);
                fields[action] = field;
            }
            return field == null ? null : field.GetValue(null);
        }

        static int Slot(KeyBinding binding)
        {
            if (binding.primary != null && !binding.primary.isNone &&
                binding.CompareSwitchState(binding.switchState)) return 0;
            if (binding.secondary != null && !binding.secondary.isNone &&
                binding.CompareSwitchState(binding.switchStateSecondary)) return 1;
            return -1;
        }

        public static string Label(string action)
        {
            KeyBinding binding = Resolve(action) as KeyBinding;
            if (binding == null) return "";
            int slot = Slot(binding);
            return slot == 0 ? binding.primary.ToString() : slot == 1 ? binding.secondary.ToString() : "";
        }

        public static void Hold(string action, bool pressed)
        {
            KeyBinding binding = Resolve(action) as KeyBinding;
            if (binding == null) return;
            Button button;
            if (!actions.TryGetValue(binding, out button))
            {
                if (!pressed || binding.IsLocked()) return;
                int slot = Slot(binding);
                if (slot == -1) return;
                KeyCodeExtended key = slot == 0 ? binding.primary : binding.secondary;
                button = new Button { binding = binding, slot = slot, code = key.code, name = key.name, action = action };
                actions.Add(binding, button);
                buttons.Add(button);
            }
            button.Set(pressed);
        }

        public static void Key(KeyCode key, bool pressed)
        {
            if (key == KeyCode.None) return;
            Button button;
            if (!keys.TryGetValue(key, out button))
            {
                if (!pressed) return;
                button = new Button { code = key };
                keys.Add(key, button);
                buttons.Add(button);
            }
            button.Set(pressed);
        }

        static bool Allowed(AxisBinding axis)
        {
            AxisBinding_Single primary = axis.primary, secondary = axis.secondary;
            if (primary != null && !primary.IsLocked() && primary.CompareSwitchState(primary.switchState)) return true;
            // Unassigned secondaries default to Any and must not defeat primary mode restrictions.
            return secondary != null && !String.IsNullOrEmpty(secondary.idTag) && secondary.idTag != "None" &&
                !secondary.IsLocked() && secondary.CompareSwitchState(secondary.switchState);
        }

        public static void Axis(string action, float value, bool active)
        {
            AxisBinding axis = Resolve(action) as AxisBinding;
            if (axis == null) return;
            Stick stick;
            axes.TryGetValue(axis, out stick);
            if (!active || Single.IsNaN(value) || Single.IsInfinity(value) || !Allowed(axis))
            {
                if (stick != null)
                {
                    if (!active && action == "AXIS_THROTTLE" && stick.pending)
                    {
                        // A complete drag may fit between two physics steps.
                        releasedThrottle = stick;
                        throttleDue = false;
                    }
                    axes.Remove(axis);
                    sticks.Remove(stick);
                }
                return;
            }
            if (stick == null)
            {
                stick = new Stick { axis = axis, action = action };
                axes.Add(axis, stick);
                sticks.Add(stick);
            }
            if (action == "AXIS_THROTTLE")
            {
                releasedThrottle = null;
                value = value * 2f - 1f;
            }
            stick.value = Math.Max(-1f, Math.Min(1f, value));
            stick.pending = true;
        }

        public static void CancelThrottle()
        {
            Axis("AXIS_THROTTLE", 0f, false);
            releasedThrottle = null;
        }

        public static void Reset()
        {
            buttons.Clear();
            sticks.Clear();
            keys.Clear();
            actions.Clear();
            axes.Clear();
            releasedThrottle = null;
            lastFrame = -1;
        }

        public static void Tick(int frame)
        {
            if (lastFrame == frame) return;
            lastFrame = frame;
            for (int n = buttons.Count - 1; n >= 0; --n)
            {
                Button b = buttons[n];
                KeyBinding k = b.binding;
                b.update.Advance();
                // A held control must never migrate to a new assignment.
                if ((b.update.Idle && b.physics.Idle) || (k != null &&
                    (Resolve(b.action) != k || k.IsLocked() || Slot(k) != b.slot ||
                     !b.Matches(b.slot == 0 ? k.primary : k.secondary))))
                {
                    if (k != null) actions.Remove(k); else keys.Remove(b.code);
                    buttons.RemoveAt(n);
                }
            }
            for (int n = sticks.Count - 1; n >= 0; --n)
            {
                Stick s = sticks[n];
                if (Resolve(s.action) == s.axis && Allowed(s.axis)) continue;
                axes.Remove(s.axis);
                sticks.RemoveAt(n);
            }
        }

        public static void FixedTick()
        {
            for (int i = 0; i < buttons.Count; ++i) buttons[i].physics.Advance();
            // Expire even when KSP skips its locked absolute throttle block.
            if (throttleDue) releasedThrottle = null;
            throttleDue = releasedThrottle != null;
        }

        // Called after ExtendedInput, before the original slot mode test. Do
        // not publish action holds as global keys shared by unrelated actions.
        public static bool Bound(bool physical, object source, int slot, int phase)
        {
            Button b;
            KeyBinding k = (KeyBinding)source;
            if (actions.Count == 0 || !actions.TryGetValue(k, out b) || b.slot != slot) return physical;
            KeyCodeExtended key = slot == 0 ? k.primary : k.secondary;
            if (!b.Matches(key)) return physical;
            return Merge(physical, b.Read(), phase, key, b.code, null, false);
        }

        // SAS reads primary and secondary via ExtendedInput directly. Only a
        // matching, still-enabled action may supplement that physical sample.
        public static bool DirectHeld(bool physical, object source, int slot)
        {
            if (physical || !Bound(false, source, slot, 0)) return physical;
            var binding = (KeyBinding)source;
            return !binding.IsLocked() && Slot(binding) == slot;
        }

        [ThreadStatic] static bool readingDevice;

        public static bool Raw(bool physical, KeyCode code, int phase)
        {
            Button b;
            if (readingDevice || keys.Count == 0 || !keys.TryGetValue(code, out b)) return physical;
            return Merge(physical, b.Read(), phase, null, code, null);
        }

        public static bool Named(bool physical, string name, int phase)
        {
            KeyCode code;
            Button b;
            if (readingDevice || keys.Count == 0 || String.IsNullOrEmpty(name) ||
                !Names.Map.TryGetValue(name, out code) || !keys.TryGetValue(code, out b)) return physical;
            return Merge(physical, b.Read(), phase, null, code, name);
        }

        // The two Android keyboard exceptions bypass Unity.Input entirely.
        public static bool Special(bool physical, KeyCode code, int phase)
        {
            Button b;
            if (readingDevice || keys.Count == 0 || !keys.TryGetValue(code, out b)) return physical;
            return Merge(physical, b.Read(), phase, new KeyCodeExtended(code), code, null);
        }

        static bool Merge(bool physical, Sample sample, int phase, KeyCodeExtended key, KeyCode code, string name, bool raw = true)
        {
            if (phase == 0) return physical || sample.held;
            bool down = phase == 1;
            if (down ? sample.previous : sample.held) return false;
            if (physical || sample.previous == sample.held) return physical;
            // Virtual edge only. Check the other source, excluding the raw
            // hook's own contribution. Bound() still sees a held raw key.
            bool previous = readingDevice;
            if (raw) readingDevice = true;
            try
            {
                if (key != null) return !ExtendedInput.GetKey(key) && (!down || !ExtendedInput.GetKeyUp(key));
                if (name != null) return !Input.GetKey(name) && (!down || !Input.GetKeyUp(name));
                return !Input.GetKey(code) && (!down || !Input.GetKeyUp(code));
            }
            finally { readingDevice = previous; }
        }

        static class Names
        {
            public static readonly Dictionary<string, KeyCode> Map = Build();
            static Dictionary<string, KeyCode> Build()
            {
                var map = new Dictionary<string, KeyCode>(StringComparer.OrdinalIgnoreCase);
                foreach (string name in Enum.GetNames(typeof(KeyCode)))
                {
                    KeyCode key = (KeyCode)Enum.Parse(typeof(KeyCode), name);
                    map[name] = key;
                    int i = (int)key;
                    if (i >= 32 && i <= 126) map[((char)i).ToString()] = key;
                    if (i >= 256 && i <= 265) map["[" + (i - 256) + "]"] = key;
                    if (i >= 323 && i <= 329) map["mouse " + (i - 323)] = key;
                    if (i >= 330 && i <= 509)
                        map["joystick " + (i >= 350 ? ((i - 330) / 20) + " " : "") + "button " + ((i - 330) % 20)] = key;
                }
                var other = new[] { "[.]", "[/]", "[*]", "[-]", "[+]", "enter", "[=]",
                                    "up", "down", "right", "left" };
                for (int n = 0; n < other.Length; ++n) map[other[n]] = (KeyCode)(266 + n);
                var modifiers = new[] { "numlock", "caps lock", "scroll lock", "right shift", "left shift",
                    "right ctrl", "left ctrl", "right alt", "left alt", "right cmd", "left cmd", "left windows",
                    "right windows", "alt gr" };
                for (int n = 0; n < modifiers.Length; ++n) map[modifiers[n]] = (KeyCode)(300 + n);
                map["page up"] = KeyCode.PageUp;
                map["page down"] = KeyCode.PageDown;
                map["left control"] = KeyCode.LeftControl;
                map["right control"] = KeyCode.RightControl;
                map["left command"] = KeyCode.LeftCommand;
                map["right command"] = KeyCode.RightCommand;
                map["[enter]"] = KeyCode.KeypadEnter;
                map["[equals]"] = KeyCode.KeypadEquals; // BDArmory's recording format.
                return map;
            }
        }

        public static float MergeAxis(float physical, object source)
        {
            Stick s;
            if (axes.Count == 0 || !axes.TryGetValue((AxisBinding)source, out s)) return physical;
            s.physical = physical;
            s.sampled = Allowed(s.axis);
            if (!s.sampled) return physical;
            // Both inputs have already applied their own scale and dead zone.
            if (s.action == "AXIS_THROTTLE") return s.value;
            return Math.Abs(s.value) > Math.Abs(physical) ? s.value : physical;
        }

        public static bool Neutral(bool physical, object source)
        {
            return physical && MergeAxis(0f, source) == 0f;
        }

        // Called in the unlocked absolute throttle block immediately after
        // GetAxis(). Give KSP the real hardware sample for its takeover logic.
        // Otherwise releasing the slider would look like a jump to neutral.
        public static float SampleThrottle(float sample, ref float throttle)
        {
            if (releasedThrottle != null)
            {
                Stick pending = releasedThrottle;
                releasedThrottle = null;
                if (pending.axis == GameSettings.AXIS_THROTTLE && Allowed(pending.axis))
                    throttle = pending.value;
                return sample;
            }
            Stick s;
            if (axes.Count == 0 || !axes.TryGetValue(GameSettings.AXIS_THROTTLE, out s) || !s.sampled) return sample;
            s.pending = false;
            throttle = sample;
            return s.physical;
        }
    }
}
