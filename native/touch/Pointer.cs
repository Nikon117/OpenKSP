// SPDX-License-Identifier: GPL-3.0-or-later
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    // All coordinates here are physical Unity screen pixels (bottom left origin).
    public static class Pointer
    {
        const int None = int.MinValue;
        static int first = None, second = None, dragging = -1;
        static Vector2 start, a, b, cursor, motion, pendingDrag, oldRaw, previousCursor;
        static float began, wheel;
        static bool deferred, active, enabled, simulate, release;
        static readonly EditorGesture editor = new EditorGesture();
        static Pair pair;
        internal static bool SingleOrbit {get;set;}
        static bool allowSingle, orbiting, pairRotation, orbitOrigin, orbitMotion;
        internal static bool OrbitArea(float x,float width,bool overRoll)
        {
            return x>=width*.5f && !overRoll;
        }

        static bool InOrbitArea(Vector2 p)
        {
#if OPENKSP_CONTROLS
            return OrbitArea(p.x,Screen.width,Hooks.InRollZone(p));
#else
            return OrbitArea(p.x,Screen.width,false);
#endif
        }
        internal static bool CanOrbit(bool single,bool blocked,bool ui,bool inEditor,bool placing,bool carrying)
        {
            return single && !blocked && !ui && (!inEditor || (placing && !carrying));
        }
        internal static bool VabZoom { get { return pair.zoom && Contexts.Mode == "VAB"; } }
        internal struct Pair
        {
            internal bool zoom, orbit;
            internal Vector2 turn;
            Vector2 left, right;
            float gap, waiting;

            internal Pair(Vector2 a, Vector2 b)
            {
                left = a;
                right = b;
                gap = (a - b).magnitude;
                zoom = orbit = false;
                turn = Vector2.zero;
                waiting = 0;
            }

            // Measure from the last accepted sample. Unequal finger speeds
            // must not build up a permanent pinch over a long camera sweep.
            internal float Sample(Vector2 a, Vector2 b, float scale, float dt)
            {
                turn = Vector2.zero;
                Vector2 da = a - left, db = b - right;
                Vector2 center = (da + db) * .5f;
                float distance = (a - b).magnitude;
                float travel = center.magnitude / scale;
                float spread = Mathf.Abs(distance - gap) / scale;
                float dot = Vector2.Dot(da, db) / (scale * scale);
                bool together = dot > .5f && spread < travel * (zoom ? 1.3f : 1.65f);

                // Android can report the two moves a frame apart. A lone
                // radial move has a short grace period before it becomes zoom.
                if (Mathf.Max(travel, spread) < 1.5f) { waiting = 0; return 0; }
                waiting += Mathf.Min(dt, .025f);
                bool settled = waiting >= .055f;
                bool pan = together && travel >= (orbit ? 1.5f : zoom ? 4f : 3f);
                bool tangent = !zoom && spread < travel * .55f && travel >= (orbit ? 1.5f : 5f)
                               && (orbit || settled);
                if (pan || tangent)
                {
                    orbit = true;
                    zoom = false;
                    turn = center;
                }
                else if (!zoom)
                {
                    if (together || spread < (orbit ? 8f : 5f) || spread < travel * 1.35f ||
                        (dot >= -.5f && spread < (orbit ? 18f : 26f) && !settled)) return 0;
                    zoom = true;
                    orbit = false;
                }
                else if (together || spread < 1.5f ||
                         (dot >= -.5f && spread < 23f && waiting < .026f)) return 0;

                float steps = zoom ? (distance - gap) / (34 * scale) : 0;
                gap = distance;
                left = a;
                right = b;
                waiting = 0;
                return steps;
            }
        }
        static bool sawFirst, sawSecond;
        static int held, prev, dropping;
        static int clickFrames;
        static Press press;
        internal struct Press
        {
            internal bool ready;
            // UIPartActionController requires mouse-up within 200 ms of down.
            // A stationary hold arms a click. Commit only on release or drag.
            internal int Resolve(float seconds, bool moved, bool end)
            {
                if (!moved && seconds >= .46f) ready = true;
                if (!end && !moved) return -1;
                int button = ready ? 1 : 0;
                ready = false;
                return button;
            }
        }
        static readonly bool[] physical = new bool[3];
#if OPENKSP_LIVE
        internal static bool Idle
        {
            get { return first == None && second == None && dragging == -1 && !release &&
                         !deferred && (held | prev | dropping | clickFrames) == 0; }
        }
#endif

        internal static void Reset()
        {
            for (int i = 0; i < 3; i++)
                if ((held & (1 << i)) != 0) Bindings.Key((KeyCode)((int)KeyCode.Mouse0 + i), false);
            first = second = None;
            press.ready = false;
            dragging = -1;
            held = prev = dropping = 0;
            clickFrames = 0;
            motion = Vector2.zero;
            wheel = 0;
            pair = default(Pair);
            allowSingle=orbiting=pairRotation=orbitOrigin=orbitMotion=false;
            editor.Clear();
            deferred = release = false;
            active = false;
        }

        internal static void Begin(bool on)
        {
            if (on != enabled)
            {
                Reset();
                if (on)
                {
                    simulate = Input.simulateMouseWithTouches;
                    Input.simulateMouseWithTouches = false;
                    cursor = new Vector2(Screen.width / 2, Screen.height / 2);
                }
                else Input.simulateMouseWithTouches = simulate;
                enabled = on;
            }
            if (!enabled) return;
            sawFirst = sawSecond = false;
            prev = held;
            held &= ~dropping;
            dropping = 0;
            if (clickFrames > 0 && --clickFrames == 0) Set(0, false);
            motion = Vector2.zero;
            wheel = 0;
            if (deferred)
            {
                Move(pendingDrag);
                deferred = false;
            }
            if (release)
            {
                Set(dragging, false);
                release = false;
                dragging = -1;
            }
        }

        internal static void Set(int button, bool down)
        {
            if (button < 0 || button > 2) return;
            Bindings.Key((KeyCode)((int)KeyCode.Mouse0 + button), down);
            int bit = 1 << button;
            if (down) { held |= bit; dropping &= ~bit; }
            else if ((prev & bit) == 0) dropping |= held & bit;
            else held &= ~bit;
        }

        internal static void Scroll(float delta) { wheel += delta; }

        static void Move(Vector2 p)
        {
            p.x = Mathf.Clamp(p.x, 0, Screen.width - 1);
            p.y = Mathf.Clamp(p.y, 0, Screen.height - 1);
            motion += p - cursor;
            cursor = p;
            active = true;
        }

        internal static bool Start(int id, Vector2 p, bool inEditor)
        {
            if (first == None && dragging == -1 && held == 0)
            {
                first = id;
                began = Time.unscaledTime;
                start = a = p;
                previousCursor = cursor;
                if (inEditor) editor.Begin(p);
                bool blocked=Contexts.Locked || Contexts.TextEntry;
                bool ui=inEditor ? editor.OverInterface : SingleOrbit && !blocked && EditorGesture.OverUI(p);
                allowSingle=CanOrbit(SingleOrbit,blocked,ui,inEditor,Contexts.Placing,
                    inEditor && EditorLogic.SelectedPart!=null);
                orbitOrigin=allowSingle && InOrbitArea(p);
                orbitMotion=false;
                pairRotation=!SingleOrbit || (inEditor && !ui && !allowSingle);
                orbiting=false;
                cursor = p;
                active = true;
                return true;
            }
            if (second != None || first == None || dragging != -1) return false;
            second = id;
            allowSingle=orbiting=false;
            press.ready = false;
            b = p;
            bool carrying = inEditor && Contexts.Placing && EditorLogic.SelectedPart != null;
            editor.Clear();
            cursor = carrying ? previousCursor : (a + b) * .5f;
            motion = Vector2.zero;
            pair = new Pair(a, b);
            return true;
        }

        internal static void Sample(int id, Vector2 p, bool end, bool cancel, float scale)
        {
            if (first != id && second != id) return;
            if (cancel) { Reset(); return; }
            if (first == id) sawFirst = true;
            else sawSecond = true;
            if (second != None)
            {
                if (first == id) a = p; else b = p;
                if (end)
                {
                    first = second = None;
                    pair = default(Pair);
                }
                return;
            }
            Vector2 previous=a;
            a = p;
            // Hold the camera button without creating either mouse edge.
            // The second contact always takes over before pinch classification.
            if(orbiting || (allowSingle && dragging<0 &&
                            (p-start).sqrMagnitude>49*scale*scale))
            {
                if(!orbiting)editor.Clear();
                press.ready=false;
                // Do not let a left-origin sweep acquire the camera. A right-
                // origin sweep may pass over a protected area without a jump.
                orbitMotion=!end && orbitOrigin && InOrbitArea(previous) && InOrbitArea(p);
                motion=orbitMotion?p-previous:Vector2.zero;
                orbiting=!end;
                if(end){first=None;allowSingle=false;}
                return;
            }
            if (dragging != -1)
            {
                if (deferred) pendingDrag = p;
                else Move(p);
            }
            else
            {
                bool moved = (p - start).sqrMagnitude > 49 * scale * scale;
                if (editor.Sliding || (moved && editor.Origin != EditorGesture.Target.Standard))
                {
                    // A drag over the part list must not spawn or recycle a part.
                    // In Place mode the stock editor follows hover and commits
                    // on mouse-up. Never send a button edge for a preview.
                    press.ready = false;
                    editor.Slide(p);
                    if (editor.Origin == EditorGesture.Target.Building) Move(p);
                    if (end) { first = None; editor.Clear(); }
                    return;
                }
                int button = press.Resolve(Time.unscaledTime - began, moved, end);
                if (button < 0) return;
                bool dismissed = button == 0 && !moved && editor.DismissBlankTap();
                editor.Clear();
                if (dismissed) { first = None; return; }
                Set(button, true);
                if (!moved)
                {
                    // MouseButton.Update samples the previous cursor on down
                    // and refreshes dragDelta only in a subsequent held frame.
                    // Give the editor that stationary sample before mouse-up.
                    if (button == 0 && Contexts.IsEditor) clickFrames = 2;
                    else Set(button, false);
                    first = None;
                    return;
                }
                // Deliver down at the original position before crossing the drag threshold.
                dragging = button;
                deferred = true;
                pendingDrag = p;
            }
            if (!end) return;
            first = None;
            if (deferred) release = true;
            else { Set(dragging, false); dragging = -1; }
        }

        internal static void End(float scale)
        {
            if ((first != None && !sawFirst) || (second != None && !sawSecond))
            {
                Reset();
                return;
            }
            if (second == None) return;
            float steps = pair.Sample(a, b, scale, Time.unscaledDeltaTime);
            // The editor camera consumes axes plus held RMB. Keep the hover
            // position stable and don't send RMB clicks to the inspector.
            if (pair.orbit && pairRotation) motion = pair.turn;
            else if (pair.zoom) Scroll(steps);
        }

        // Filters called after (never instead of) the physical input read.
        public static Vector3 Position(Vector3 raw)
        {
            if (!enabled) return raw;
            if (first == None && (prev | held) == 0 && Input.touchCount == 0 &&
                ((Vector2)raw - oldRaw).sqrMagnitude > .25f) active = false;
            oldRaw = raw;
            return active ? (Vector3)cursor : raw;
        }

        public static Vector2 Wheel(Vector2 raw)
        {
            if (enabled) raw.y += wheel;
            return raw;
        }

        public static float Axis(string name, float raw)
        {
            if (!enabled) return raw;
            if (name == "Mouse ScrollWheel") return raw + wheel * .1f;
            if (name != "Mouse X" && name != "Mouse Y") return raw;
            // Android's legacy mouse axes track the centroid of *all* touches,
            // even with simulateMouseWithTouches off. Adding that sample would
            // let a pad finger move the camera and jump when the count changes.
            // Keep the measured single-finger gain without counting it twice.
            bool camera = (orbiting && orbitMotion) || (pair.orbit && pairRotation);
            float delta = name == "Mouse X" ? motion.x : motion.y;
            if (Input.touchCount > 0) return delta * (camera ? .2f : .1f);
            return raw + delta * .1f;
        }

        public static bool Button(int button, bool raw, int phase)
        {
            if (!enabled || button < 0 || button >= 3) return raw;
            int bit = 1 << button;
            bool down = (held & bit) != 0, before = (prev & bit) != 0;
            if (phase == 0)
            {
                physical[button] = raw;
                return down || raw || (button == 1 && ((orbiting && orbitMotion) || (pair.orbit && pairRotation)));
            }
            if (down == before) return raw && !down;
            bool hardware = Input.GetMouseButton(button) && physical[button];
            if (phase == 1) return down && (raw || !hardware);
            return before && !hardware;
        }

        public static int UiCount(int raw) { return enabled ? 0 : raw; }
        public static bool UiTouch(bool raw) { return !enabled && raw; }
        public static bool UiMouse(bool raw) { return enabled || raw; }
    }
}
