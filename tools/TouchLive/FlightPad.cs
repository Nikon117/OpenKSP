// SPDX-License-Identifier: GPL-3.0-or-later
// Optional Unity touch controls. All commands go through the game's existing bindings.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static partial class Hooks
    {
        sealed class Key
        {
            internal string id, binding, title;
            internal Key parent;
            internal Cross cross;
            internal float roll, rollHeight;
            internal Rect frame;
            internal string uid=Guid.NewGuid().ToString("N");
            internal KeyCode code;
            internal Vector2 center;
            internal float size;
            internal int finger = -1;
            internal bool seen, visible, held;
            internal PadSkin skin;
            internal bool Quick { get { return id=="full" || id=="cutoff"; } }
        }

        static readonly List<Key> buttons = new List<Key>();
        static Key gear, throttle, joystick;
        static Texture2D stick;
        static Rect safe;
        static float unit, w, h, xThrottle, yTop, yBottom, power;
        static Vector2 hub, thumb;
        static string scene, config;
        static bool enabled, ship, editing, error;
        static int editFinger=-1;
        static GUIStyle caption;
        static readonly Color white=Color.white, cyan=new Color32(102,255,228,255);
        static readonly Color navy=new Color32(7,20,34,240);
        static readonly Color dark=new Color32(16,35,52,252);

        static void LoadStick()
        {
            stick = new Texture2D(2,2,TextureFormat.RGBA32,false);
            stick.hideFlags = HideFlags.HideAndDontSave;
            if (!stick.LoadImage(Read("stick.png"),true)) throw new InvalidDataException("stick.png");
            stick.wrapMode=TextureWrapMode.Clamp;
            stick.filterMode=FilterMode.Bilinear;
        }

        // Do not replace the palette while the player has unsaved changes.
        static partial void CheckBusy(ref bool busy) { busy = editing; }

        static void ClosePad()
        {
            StopName();
            DestroyWheel();
            DisposeArrows();
            CancelPad();
            if(stick!=null) UnityEngine.Object.Destroy(stick);
            stick=null;
            caption=null;
            scene=null;
            crosses.Clear();
            buttons.Clear();
        }

        static void Release(Key b, bool cancel)
        {
            if (b==joystick)
            {
                ClearStickAxes();
                hub=b.center;
                thumb=Vector2.zero;
            }
            else if (b==throttle)
            {
                if(cancel) Bindings.CancelThrottle();
                else Bindings.Axis("AXIS_THROTTLE",0,false);
            }
            else if (b.id==RollId) CenterRoll(b);
            else if (b.held) Send(b,false);
            b.held=false;
            b.finger=-1;
        }

        internal static void CancelPad()
        {
            foreach (var b in buttons) if (b.finger>=0) Release(b,true);
            if(naming!=null && editing && scene==Contexts.Mode) { ClearEditTouch(); return; }
            if(naming!=null) StopName();
            Expand(null);
            ClearDrag();
            if(editing) scene=null;
            editing=enabled=false;
            editFinger=-1;
            selected=null;
            dragging=null;
        }

        static Key Add(string id, float x,float y,float size,string binding=null)
        {
            var key = new Key { id=id, center=new Vector2(x,y), size=size, binding=binding,
                                rollHeight=id==RollId?RollHeight:0,
                                skin=DefaultSkin(id), visible=true };
            buttons.Add(key);
            return key;
        }

        static void BuildPad(bool reset=false)
        {
            buttons.Clear();
            selected=null;
            gear=Add("settings",w-142,142,83);
            throttle=joystick=null;
            if(ship)
            {
                xThrottle=w*.138f;
                float x=xThrottle+156, y=h*.665f;
                yTop=h*.383f; yBottom=h*.673f;
                Add("full",xThrottle,h*.316f,76,"THROTTLE_FULL");
                throttle=Add("throttle",xThrottle,(yTop+yBottom)/2,64,"AXIS_THROTTLE");
                Add("cutoff",xThrottle,h*.743f,76,"THROTTLE_CUTOFF");
                joystick=Add("stick",x,y,213);
                hub=joystick.center;
                Add("rollLeft",x-52,h*.847f,88,"ROLL_LEFT");
                Add("rollRight",x+52,h*.847f,88,"ROLL_RIGHT");
                Add("sas",w-346,142,88,"SAS_TOGGLE");
                Add("rcs",w-244,142,88,"RCS_TOGGLE");
                Add("gear",w-145,254,86,"LANDING_GEAR");
                Add("lights",w-145,356,86,"HEADLIGHT_TOGGLE");
                Add("brakes",w-145,458,86,"BRAKES");
                Add("stage",w-264,h*.837f,112,"LAUNCH_STAGES");
                float rx=w-368;
                Add("up",rx,285,76,"TRANSLATE_UP");
                Add("left",rx-83,369,76,"TRANSLATE_LEFT");
                Add("right",rx+83,369,76,"TRANSLATE_RIGHT");
                Add("down",rx,453,76,"TRANSLATE_DOWN");
                Add("forward",rx-53,552,76,"TRANSLATE_FWD");
                Add("backward",rx+53,552,76,"TRANSLATE_BACK");
            }
            else if (scene=="Map") Add("orbit",w-142,244,84,"MAP_VIEW_TOGGLE");

            if(!reset && LoadLayout()) { RestoreOrbit();LinkCrosses();return; }
            AddOrbit();
            RestoreOrbit();
            LinkCrosses();
            if(reset) return;
            config=Path.Combine(Application.persistentDataPath,"OpenKSP","Touch",scene+".colors");
            try
            {
                string read=File.Exists(config)?config:config+".bak";
                if(File.Exists(read)) foreach(string line in File.ReadAllLines(read))
                {
                    var v=line.Split('=');
                    PadSkin skin;
                    if(v.Length!=2||!PadSkin.Unpack(v[1],out skin))
                    {
                        Debug.LogWarning("OpenKSP.Pad skipped malformed color entry");
                        continue;
                    }
                    foreach(var b in buttons) if(b.id==v[0]) b.skin=skin;
                }
            }
            catch(Exception e) { Debug.LogWarning("OpenKSP.Pad read "+e); }
            Debug.Log("OpenKSP.Pad "+scene+" "+buttons.Count+" size="+w+"x"+h);
        }

        static bool Active(Key b)
        {
            if(IsMenu(b)) return expanded==b;
            switch(b.id)
            {
                case RollId:return b.finger>=0;
                case OrbitId:return Pointer.SingleOrbit;
                case "gear":return Contexts.Switched(KSPActionGroup.Gear);
                case "lights":return Contexts.Switched(KSPActionGroup.Light);
                case "brakes":return Contexts.Switched(KSPActionGroup.Brakes);
                case "rcs":return Contexts.Rcs;
                case "sas":return Contexts.Sas;
                case "full":return power>=.9999f;
                case "cutoff":return power<=.0001f;
                case "settings":
                case "stick":return b.finger>=0;
                default:return b.held || (b.binding!=null && Contexts.Active(b.binding));
            }
        }

        internal static void BeginPad(Rect area,bool blocked)
        {
            if(naming!=null)
            {
                if(scene!=Contexts.Mode) {StopName();CancelPad();}
                else if(NameInput(blocked)) return;
            }
            bool flight=Contexts.FlightView && Contexts.Mode!="Map";
            enabled=!blocked && (flight || Contexts.IsEditor || Contexts.Mode=="Map" || Contexts.Mode=="EVA" ||
                Contexts.Mode=="KSC" || Contexts.Mode=="Tracking");
            if(!enabled) return;
            if(scene!=Contexts.Mode||safe!=area||ship!=flight)
            {
                safe=area;
                scene=Contexts.Mode;
                ship=flight;
                unit=Mathf.Min(safe.width/1350f,safe.height/800f);
                w=safe.width/unit; h=safe.height/unit;
                BuildPad();
            }
            if(throttle!=null)
            {
                float travel=116*throttle.size/64;
                yTop=throttle.center.y-travel;
                yBottom=throttle.center.y+travel;
            }
            if(ship && throttle!=null && throttle.finger<0 && FlightGlobals.ActiveVessel!=null)
                power=Mathf.Clamp01(FlightGlobals.ActiveVessel.ctrlState.mainThrottle);
            foreach(var b in buttons)
            {
                b.seen=false;
                b.visible=editing || b.binding==null||!b.binding.StartsWith("TRANSLATE_",StringComparison.Ordinal)||Contexts.Rcs;
                if(!b.visible && b.finger>=0) Release(b,true);
            }
        }

        static bool Hit(Key key,Vector2 p)
        {
            if(key.id==RollId)return RollRect(key).Contains(p);
            Vector2 d=p-key.center;
            if(key==throttle) return Mathf.Abs(d.x)<=key.size*.56f && Mathf.Abs(d.y)<=key.size*2.06f;
            if(key.Quick) return Mathf.Abs(d.x)<=key.size*.513f && Mathf.Abs(d.y)<=key.size*.368f;
            return PadGeometry.Hit(d,key.size,false);
        }

        static Key NearestKey(Vector2 p,Key parent,bool visibleOnly)
        {
            Key result=null;
            float best=float.PositiveInfinity;
            for(int i=buttons.Count-1;i>=0;i--)
            {
                var b=buttons[i];
                if(b.parent!=parent || (visibleOnly && !b.visible) || !Hit(b,p))continue;
                float distance=(b.center-p).sqrMagnitude;
                if(distance<best){result=b;best=distance;}
            }
            return result;
        }

        static void Slide(Vector2 p)
        {
            power=PadGeometry.Throttle(p.y,yTop,yBottom);
            Bindings.Axis("AXIS_THROTTLE",power,true);
        }

        static void Steer(Vector2 p)
        {
            Vector2 delta=p-hub;
            float magnitude=delta.magnitude;
            float strength=Mathf.Clamp01((magnitude-6)/(66*joystick.size/213));
            Vector2 axes=magnitude>6?delta*(strength/magnitude):Vector2.zero;
            thumb=axes*(62*joystick.size/213);
            Drive(axes);
        }

        static void Send(Key b,bool down)
        {
            foreach (var k in buttons)
                if (k!=b && k.held && (b.code!=KeyCode.None ? k.code==b.code : k.binding==b.binding)) return;
            if (b.code!=KeyCode.None) Bindings.Key(b.code,down);
            else Bindings.Hold(b.binding,down);
        }

        static bool ConfirmOnRelease(Key b)
        {
            return b.Quick || b.binding=="LAUNCH_STAGES" || b.binding=="AbortActionGroup" ||
                b.binding=="QUICKLOAD" || b.code==KeyCode.Space || b.code==KeyCode.F9;
        }

        static void Press(Key b)
        {
            if(b.Quick)
            {
                if(throttle!=null && throttle.finger>=0) Release(throttle,true);
                Bindings.CancelThrottle();
            }
            Send(b,true);
            b.held=true;
        }

        internal static bool TakeTouch(Touch touch)
        {
            if(!enabled) return false;
            int f=touch.fingerId;
            Vector2 p=new Vector2(touch.position.x-safe.x,safe.yMax-touch.position.y)/unit;
            bool begin=touch.phase==TouchPhase.Began, cancel=touch.phase==TouchPhase.Canceled;
            bool end=cancel||touch.phase==TouchPhase.Ended;
            if(editing)
            {
                if(naming!=null) return true;
                if(begin && editFinger<0) { editFinger=f; EditDown(p); }
                else if(f==editFinger && !cancel) EditMove(p);
                if(end && f==editFinger)
                {
                    if(!cancel && underCenter!=null)selected=underCenter;
                    WheelUp(p,cancel);
                    ClearEditTouch();
                }
                return true;
            }
            Key b=null;
            if(begin)
            {
                if(expanded!=null)b=NearestKey(p,expanded,true);
                if(b==null)b=NearestKey(p,null,true);
            }
            else foreach(var key in buttons) if(key.finger==f){b=key;break;}
            if(b==null)
            {
                if(begin && expanded!=null) { Expand(null);return true; }
                return false;
            }
            if(begin)
            {
                if(b.finger>=0) return true;
                b.finger=f;
                if(b==joystick) hub=p;
                else if(b!=gear && b!=throttle && b.id!=OrbitId && b.id!=RollId && !IsMenu(b) && !ConfirmOnRelease(b)) Press(b);
            }
            b.seen=true;
            if(!cancel)
            {
                if(b==joystick) Steer(p);
                else if(b==throttle) Slide(p);
                else if(b.id==RollId) Roll(b,p);
                else if(end && Hit(b,p))
                {
                    if(b==gear && Input.touchCount==1 && Pointer.Idle) OpenEditor();
                    else if(b.id==OrbitId) SwitchOrbit();
                    else if(IsMenu(b)) Expand(expanded==b?null:b);
                    else if(ConfirmOnRelease(b)) Press(b);
                }
            }
            if(end) Release(b,cancel);
            return true;
        }

        internal static void EndPad()
        {
            if(!enabled) return;
            if(Input.touchCount==0) ClearEditTouch();
            foreach (var b in buttons)
                if(b.finger>=0 && !b.seen) Release(b,true);
        }

        static Rect ScreenRect(Rect rect)
        {
            return new Rect(safe.x+rect.x*unit,Screen.height-safe.yMax+rect.y*unit,rect.width*unit,rect.height*unit);
        }

        static Rect Box(Vector2 center,float width,float height)
        {
            return new Rect(center.x-width*.5f,center.y-height*.5f,width,height);
        }

        static void Fill(Rect rect,Color c)
        {
            GUI.color=c;
            GUI.DrawTexture(ScreenRect(rect),Texture2D.whiteTexture);
        }

        static void InitStyle()
        {
            if(caption==null)
            {
                caption=new GUIStyle(GUI.skin.label);
                caption.alignment=TextAnchor.MiddleCenter;
                caption.padding=new RectOffset(0,0,0,0);
                caption.normal.textColor=Color.white;
                caption.wordWrap=false;
                caption.richText=false;
            }
        }

        static void Text(Rect rect,string message,float size,Color c)
        {
            if(caption==null) InitStyle();
            GUI.color=c;
            caption.fontSize=Mathf.RoundToInt(size*unit);
            GUI.Label(ScreenRect(rect),message,caption);
        }

        static Color Alpha(Color c, float opacity)
        {
            c.a *= opacity;
            return c;
        }

        static void DrawSlider(Vector2 center, PadSkin skin, float value, float scale)
        {
            float a=skin.opacity/255f;
            float p=skin.plate/255f*a;
            Color handle=skin.active;
            float x=center.x,y=center.y;
            Paint(ScreenRect(Box(center,68*scale,271*scale)),"layer_square",new Color(1,1,1,p));
            for(int i=0;i<=10;i++)
                Fill(new Rect(x-25*scale,y+(-116+i*23.2f)*scale,(i%5==0?13:7)*scale,1.4f*scale),Alpha(skin.normal,.55f*a));
            Paint(ScreenRect(Box(new Vector2(x,y+(116-value*232)*scale),55*scale,55*scale)),
                  "layer_throttleGrip",Alpha(handle,a));
        }

        static void DrawOne(Key b,Vector2 center, PadSkin skin, bool on,bool down,float side)
        {
            float a=skin.opacity/255f;
            float p=skin.plate/255f*a;
            Color ink=on?skin.active:skin.normal;
            if(b==joystick)
            {
                GUI.color=Alpha(skin.normal,p);
                GUI.DrawTexture(ScreenRect(Box(center,side,side)),stick);
                Paint(ScreenRect(Box(center+(editing?Vector2.zero:thumb),side*.42f,side*.42f)),
                      "layer_stickKnob",Alpha(ink,a));
            }
            else if(b.id==RollId) DrawRoll(center,side,b.rollHeight,b.roll,skin,on||down);
            else if(Direction(b.binding)>=0) DrawTranslation(Direction(b.binding),center,side,skin,on,down);
            else if(b.id==OrbitId)
            {
                DrawKey(ScreenRect(Box(center,side,side)),"",skin,on,down);
                OrbitGlyph(center,side*(down?.72f:.8f),Alpha(ink,a));
            }
            else if(IsMenu(b)) DrawMenuName(b,center,side,skin,on,down);
            else if(b==throttle) DrawSlider(center,skin,power,side/64);
            else if(b.Quick)
            {
                var rect=Box(center,side*78/76,side*55/76);
                Paint(ScreenRect(rect),"layer_square",new Color(1,1,1,p));
                if(down) Paint(ScreenRect(rect),"layer_squareRim",Alpha(ink,p));
                Text(rect,b.id=="full"?"全推":"切断",side*24/76,Alpha(ink,a));
            }
            else DrawKey(ScreenRect(Box(center,side,side)),b.id,skin,on,down);
        }

        static void DrawPad()
        {
            if(!enabled || scene!=Contexts.Mode) return;
            if(editing) { DrawEditor(); return; }
            // Never paint a long track over the buttons sitting on top of it.
            for(int pass=0;pass<2;pass++)
                foreach(var b in buttons)
                    if(b.visible && b.parent==null && (b.id==RollId)==(pass==0))
                        DrawOne(b,b==joystick?hub:b.center,b.skin,Active(b),b.finger>=0,b.size);
            if(expanded!=null)
                foreach(var b in buttons)
                    if(b.visible && b.parent==expanded) DrawOne(b,b.center,b.skin,Active(b),b.finger>=0,b.size);
        }

        static PadSkin DefaultSkin(string id)
        {
            var s=PadSkin.Default;
            if(id=="throttle") s.active=new Color32(255,190,68,255);
            return s;
        }
    }
}
