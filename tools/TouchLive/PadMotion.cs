// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static partial class Hooks
    {
        // In logical pad units. Each guide holds only the motion normal to it.
        const float Capture=8, Escape=17;
        static Key column, row;
        static bool movingKey;
        static Vector2 dropPoint, previousRaw;
        static void ClearGuides()
        {
            column=row=null;
            movingKey=false;
        }
        static Key Closest(Key self,Vector2 p,bool vertical,Key previous,float low,float high)
        {
            int axis=vertical?0:1;
            if(previous!=null && Mathf.Abs(previous.center[axis]-p[axis])<=Escape) return previous;
            Key best=null;
            float smallest=Capture,along=float.PositiveInfinity;
            foreach(var b in buttons)
            {
                if(b==self || b.parent!=null) continue;
                float position=b.center[axis];
                if(position<low || position>high) continue;
                // Test against the raw finger path, never the snapped center.
                // A guide behind the finger must not pull the key backwards.
                float offset=position-p[axis], delta=p[axis]-previousRaw[axis];
                if(offset!=0 && offset*delta<=0) continue;
                float distance=Mathf.Abs(offset), other=Mathf.Abs(b.center[1-axis]-p[1-axis]);
                if(distance>smallest || (distance==smallest && other>=along)) continue;
                best=b;smallest=distance;along=other;
            }
            return best;
        }
        static Vector2 SnapToKeys(Key self,Vector2 point,float side,bool slider,float previewHeight=0)
        {
            float height=self!=null?self.rollHeight:previewHeight;
            float half=side*.52f, high=slider?side*2.12f:height>0?height*.52f:half;
            column=Closest(self,point,true,column,half,w-half);
            row=Closest(self,point,false,row,Top+BarHeight+high,h-high);
            previousRaw=point;
            if(column!=null) point.x=column.center.x;
            if(row!=null) point.y=row.center.y;
            return point;
        }
        static void DrawGuides(Vector2 at)
        {
            float thickness=Mathf.Max(1.65f,1.5f/unit);
            if(column!=null)
            {
                float y=column.center.y;
                Guide(new Rect(at.x-thickness*.5f,Mathf.Min(y,at.y)-48,thickness,Mathf.Abs(at.y-y)+96));
            }
            if(row!=null)
            {
                float x=row.center.x;
                Guide(new Rect(Mathf.Min(at.x,x)-48,at.y-thickness*.5f,Mathf.Abs(at.x-x)+96,thickness));
            }
        }
        static void Guide(Rect r)
        {
            Fill(new Rect(r.x-1,r.y-1,r.width+2,r.height+2),new Color(0,0,0,.32f));
            Fill(r,Alpha(white,.96f));
        }

        // Throw speed is in slots/second, estimated only from recent movement.
        // Integrate a constant deceleration analytically, independent of repaint rate.
        internal struct WheelMomentum
        {
            float speed, sampleTime, distance, startTime, startPhase, duration;
            internal bool Running {get {return duration>0;}}
            internal void Begin(float now)
            {
                speed=distance=duration=0;
                sampleTime=now;
            }
            internal void Record(float delta,float now)
            {
                if(Mathf.Abs(delta)<.0001f) return;
                distance+=delta;
                float dt=now-sampleTime;
                if(dt<.001f) return;
                float sample=Mathf.Clamp(distance/dt,-32,32);
                if(speed*sample<=0 || dt>.10f) speed=sample;
                else speed=Mathf.Lerp(speed,sample,1-Mathf.Exp(-dt/.038f));
                sampleTime=now;
                distance=0;
            }
            internal bool Release(float now,float value)
            {
                float age=Mathf.Max(0,now-sampleTime);
                speed*=Mathf.Clamp01((.105f-age)/.078f);
                if(Mathf.Abs(speed)<3.5f) return false;
                startTime=now;
                startPhase=value;
                duration=Mathf.Clamp(Mathf.Abs(speed)/67f,.09f,.36f);
                return true;
            }
            internal float Position(float now)
            {
                float elapsed=Mathf.Clamp(now-startTime,0,duration);
                float value=startPhase+speed*elapsed*(1-.5f*elapsed/duration);
                if(elapsed>=duration) duration=0;
                return value;
            }
        }

        const string OrbitId="touchOrbit";
        static readonly Choice orbitChoice=new Choice(OrbitId,null,KeyCode.None);
        static readonly HashSet<string> singleScenes=new HashSet<string>();
        static void SwitchOrbit()
        {
            Pointer.SingleOrbit=!Pointer.SingleOrbit;
            if(Pointer.SingleOrbit)singleScenes.Add(scene);else singleScenes.Remove(scene);
        }
        static void RestoreOrbit()
        {
            Pointer.SingleOrbit=singleScenes.Contains(scene) && buttons.Exists(b=>b.id==OrbitId);
        }
        // Old layouts acquire a free spot in memory. The user's saved positions
        // and file remain untouched until the user explicitly saves the edit.
        static void AddOrbit()
        {
            var target=gear.center;
            float best=float.NegativeInfinity;
            for(int line=0;line<7;line++)
                for(int i=1;i<=12;i++)
                {
                    Vector2 p=new Vector2(w-142-i*102,142+line*94);
                    if(p.x<52 || p.y>h-50) continue;
                    float room=1000;
                    foreach(var b in buttons)
                    {
                        Vector2 offset=p-b.center;
                        if(b==throttle) offset.y=Mathf.Max(0,Mathf.Abs(offset.y)-b.size*1.6f);
                        if(b.id==RollId)
                        {
                            var extent=new Vector2(b.size,b.rollHeight)*.5f;
                            var distance=new Vector2(Mathf.Max(0,Mathf.Abs(offset.x)-extent.x),
                                                     Mathf.Max(0,Mathf.Abs(offset.y)-extent.y));
                            room=Mathf.Min(room,distance.magnitude);
                        }
                        else room=Mathf.Min(room,offset.magnitude-.5f*b.size);
                    }
                    if(room>best) {best=room;target=p;}
                    if(room>=53) {Add(OrbitId,p.x,p.y,84);return;}
                }
            Add(OrbitId,target.x,target.y,84);
        }

        static Texture2D orbitOne,orbitTwo;
        static float ArrowMask(float x,float y,bool single)
        {
            // Two tangent arrowheads around a serif I / II, in texture space.
            double radius=Math.Sqrt(x*x+y*y);
            double a=Math.Atan2(y,x)+.32;
            if(a<0)a+=Math.PI*2;
            if(a>=Math.PI)a-=Math.PI;
            bool ring=Math.Abs(radius-.762)<.073 && a>.30 && a<2.84;
            if(x<0){x=-x;y=-y;}
            bool head=y>-.39f && y<.056f && x>.724f-(y+.39f)*.54f && x<.724f+(y+.39f)*.53f;
            float dx=Mathf.Abs(x-(single?0:.185f));
            bool stem=dx<.065f && Mathf.Abs(y)<.35f;
            bool serif=dx<(single?.215f:.148f) && Mathf.Abs(Mathf.Abs(y)-.318f)<.056f;
            return ring||head||stem||serif?1:0;
        }
        static void OrbitGlyph(Vector2 center,float side,Color color)
        {
            if(orbitOne==null)orbitOne=Mask(128,(x,y)=>ArrowMask(x,y,true));
            if(orbitTwo==null)orbitTwo=Mask(128,(x,y)=>ArrowMask(x,y,false));
            var tex=Pointer.SingleOrbit?orbitOne:orbitTwo;
            GUI.color=new Color(0,0,0,.53f*color.a);
            GUI.DrawTexture(ScreenRect(Box(center+Vector2.up*1.6f,side,side)),tex);
            GUI.color=color;
            GUI.DrawTexture(ScreenRect(Box(center,side,side)),tex);
        }
    }
}
