// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static partial class Hooks
    {
        const float Radius=218, Orbit=155;
        enum WheelGesture { Idle, Hub, Pending, Spin, Pull, Blank, Resize }
        static WheelGesture gesture;
        static Vector2 pivot, firstPoint;
        static int grabbed, highlighted;
        static float phase, lastAngle, initialSide, initialHeight, waitingSince;
        static readonly int[] cursors=new int[3];
        static bool showTabs, reanchor, settling, stopTap;
        static WheelMomentum momentum;
        static float settleTime, settleOffset;
        static bool WheelOpen {get {return tool==Tool.Add || tool==Tool.Assign;}}
        static Vector2 WheelCenter
        {
            get {return pivot;}
            set {pivot=new Vector2(Mathf.Clamp(value.x,Radius+14,w-Radius-14),
                                  Mathf.Clamp(value.y,Radius+105,h-Radius-14));}
        }
        static Rect OptionCell(int slot)
        {
            return Box(pivot+WheelPath.Offset(WheelPath.Degrees(slot,phase,options.Count),Orbit),76,76);
        }
        static Rect CategoryCell(int i)
        {
            return Box(pivot+Vector2.up*((i-1)*54),143,53);
        }
        static void ShowWheel()
        {
            float target=expanded==null ? (selected==null?w*.5f:selected.center.x) : expanded.frame.center.x;
            WheelCenter=new Vector2(target<=w*.56f?w*.73f:w*.27f,h*.50f);
            Choices(category);
        }
        static void ResetRing()
        {
            showTabs=settling=stopTap=false;
            momentum=default(WheelMomentum);
            phase=options.Count==0?0:WheelPath.Wrap(cursors[category],options.Count);
            highlighted=(int)phase;
        }
        static void RestWheel()
        {
            if(options.Count>0)
            {
                float rounded=WheelPath.First(phase);
                cursors[category]=WheelPath.Wrap((int)rounded,options.Count);
                // Ease into the nearest sector without changing the chosen index.
                settleOffset=phase-rounded;
                phase=cursors[category]+settleOffset;
                settleTime=Time.unscaledTime;
                settling=Mathf.Abs(settleOffset)>.0001f;
            }
            gesture=WheelGesture.Idle;
        }
        static void AlignWheel()
        {
            if(momentum.Running)
            {
                phase=momentum.Position(Time.unscaledTime);
                highlighted=cursors[category]=WheelPath.Index(0,phase,options.Count);
                if(!momentum.Running) RestWheel();
                return;
            }
            if(!settling) return;
            float left=Mathf.Clamp01(1-(Time.unscaledTime-settleTime)/.13f);
            phase=cursors[category]+settleOffset*left*left*left;
            if(left<=0) settling=false;
        }
        static bool WheelDown(Vector2 p)
        {
            Vector2 v=p-pivot;
            if(showTabs)
            {
                showTabs=false;
                for(int i=0;i<tabs.Length;i++)
                    if(CategoryCell(i).Contains(p)) { Choices(i);return true; }
                if(v.magnitude<103) return true;
            }
            if(v.magnitude>Radius+4) return false;
            stopTap=momentum.Running;
            momentum.Begin(Time.unscaledTime);
            if(stopTap) RestWheel();
            firstPoint=previousRaw=p;
            if(v.magnitude<99) {gesture=WheelGesture.Hub;grab=p-pivot;reanchor=false;return true;}
            settling=false;
            lastAngle=WheelPath.Angle(v);
            grabbed=WheelPath.Hit(lastAngle,phase,options.Count);
            gesture=WheelGesture.Pending;
            return true;
        }
        static void WheelMove(Vector2 p)
        {
            float travel=(p-firstPoint).magnitude;
            if(gesture==WheelGesture.Resize)
            {
                if(selected.id==RollId)
                {
                    // Resize about the center. A horizontal or vertical drag
                    // should leave the other dimension (including fractions) intact.
                    Vector2 delta=p-firstPoint;
                    selected.size=Mathf.Clamp(Mathf.Abs(delta.x)<3?initialSide:Mathf.RoundToInt(initialSide+delta.x*2),
                                               MinSize(selected),MaxSize(selected));
                    selected.rollHeight=Mathf.Clamp(Mathf.Abs(delta.y)<3?initialHeight:Mathf.RoundToInt(initialHeight+delta.y*2),
                                                     MinRollHeight,MaxRollHeight);
                    MoveTo(selected,selected.center);
                }
                else Adjust(8,Mathf.RoundToInt(initialSide+p.x-firstPoint.x+p.y-firstPoint.y));
                return;
            }
            if(gesture==WheelGesture.Blank)
            {
                if(travel>16) {gesture=WheelGesture.Idle;return;}
                if(Time.unscaledTime-waitingSince>=.4f)
                {
                    tool=Tool.Add;ShowWheel();WheelCenter=p;gesture=WheelGesture.Idle;
                }
                return;
            }
            if(gesture==WheelGesture.Hub)
            {
                if(travel>10) {reanchor=true;WheelCenter=p-grab;}
                return;
            }
            Vector2 v=p-pivot;
            if(gesture==WheelGesture.Pending && travel>9)
            {
                float radial=v.magnitude-(firstPoint-pivot).magnitude;
                gesture=grabbed>=0 && radial>travel*.76f ? WheelGesture.Pull : WheelGesture.Spin;
            }
            if(gesture==WheelGesture.Pull)
            {
                var choice=options[grabbed];
                bool slider=choice.id=="throttle";
                float side=choice.id==RollId?RollWidth:choice.id=="stick"?213:slider?64:choice.id=="full"||choice.id=="cutoff"?76:84;
                dropPoint=tool==Tool.Add && Container(selected)==null && v.magnitude>Radius+4 ?
                          SnapToKeys(null,p,side,slider,choice.id==RollId?RollHeight:0) : p;
                if(v.magnitude<=Radius+4) {ClearGuides();previousRaw=p;}
                return;
            }
            if(gesture!=WheelGesture.Spin || v.magnitude<35 || options.Count==0)return;
            float angle=WheelPath.Angle(v);
            float change=-WheelPath.Delta(angle,lastAngle)/WheelPath.Step(options.Count);
            phase+=change;
            momentum.Record(change,Time.unscaledTime);
            lastAngle=angle;
            highlighted=WheelPath.Index(0,phase,options.Count);
        }
        static void WheelUp(Vector2 p,bool cancel)
        {
            var state=gesture;
            if(state==WheelGesture.Idle)return;
            if(state==WheelGesture.Hub && !cancel && !reanchor && !stopTap) showTabs=true;
            if(state==WheelGesture.Spin && !cancel && options.Count>1 && momentum.Release(Time.unscaledTime,phase))
            {
                gesture=WheelGesture.Idle;
                return;
            }
            if(state==WheelGesture.Spin || state==WheelGesture.Pending || state==WheelGesture.Pull) RestWheel();
            gesture=WheelGesture.Idle;
            if((stopTap && state==WheelGesture.Pending) || cancel || grabbed<0 || grabbed>=options.Count || !WheelOpen) return;
            bool drop=state==WheelGesture.Pull;
            if(state!=WheelGesture.Pending && !(drop && (pivot-p).magnitude>Radius+4 && p.y>Top+BarHeight)) return;
            highlighted=grabbed;
            bool adding=tool==Tool.Add;
            var choice=options[grabbed];
            var parent=Container(selected);
            Choose(choice);
            if(adding && !overflow)
            {
                if(drop && parent==null) MoveTo(selected,dropPoint);
                if(selected==throttle||selected==joystick) return;
                tool=Tool.Add;
            }
        }

        // The wheel's background turns with the icons. Text stays upright.
        static Texture2D dial, disc, corner;
        static int dialCount;
        static Texture2D Mask(int n,Func<float,float,float> coverage)
        {
            var pixels=new Color32[n*n];
            for(int y=0;y<n;y++)for(int x=0;x<n;x++)
                pixels[y*n+x]=new Color32(255,255,255,(byte)(255f*Mathf.Clamp01(coverage((2*x+1f)/n-1,(2*y+1f)/n-1))));
            var tex=new Texture2D(n,n,TextureFormat.RGBA32,false);
            tex.hideFlags=HideFlags.HideAndDontSave;
            tex.wrapMode=TextureWrapMode.Clamp;
            tex.SetPixels32(pixels);
            tex.Apply(false,true);
            return tex;
        }

        static void DestroyWheel()
        {
            if(dial!=null) UnityEngine.Object.Destroy(dial);
            if(disc!=null) UnityEngine.Object.Destroy(disc);
            if(corner!=null) UnityEngine.Object.Destroy(corner);
            if(orbitOne!=null)UnityEngine.Object.Destroy(orbitOne);
            if(orbitTwo!=null)UnityEngine.Object.Destroy(orbitTwo);
            dial=disc=corner=orbitOne=orbitTwo=null;
        }
        static void Dot(Vector2 at,float size,Color ink)
        {
            if(disc==null) disc=Mask(96,(x,y)=>(1-x*x-y*y)*25);
            GUI.color=ink;
            GUI.DrawTexture(ScreenRect(Box(at,size,size)),disc);
        }
        static void Round(Rect rect,Color ink,float curve=13)
        {
            if(corner==null) corner=Mask(48,(x,y)=>(1-(x+1)*(x+1)*.25f-(y+1)*(y+1)*.25f)*32);
            float r=Mathf.Min(curve,Mathf.Min(rect.width,rect.height)*.5f);
            if(r<=1){Fill(rect,ink);return;}
            Fill(new Rect(rect.x+r,rect.y,rect.width-2*r,rect.height),ink);
            for(int side=0;side<2;side++)
            {
                float x=side==0?rect.x:rect.xMax-r;
                Fill(new Rect(x,rect.y+r,r,rect.height-2*r),ink);
                for(int j=0;j<2;j++)
                {
                    var box=new Rect(x,j==0?rect.y:rect.yMax-r,r,r);
                    GUI.color=ink;
                    GUI.DrawTextureWithTexCoords(ScreenRect(box),corner,new Rect(1-side,j,2*side-1,1-2*j),true);
                }
            }
        }
        static void EnsureDial(int count)
        {
            if(dial!=null && dialCount==count)return;
            if(dial!=null)UnityEngine.Object.Destroy(dial);
            dialCount=count;
            dial=Mask(496,(x,y)=>{
                double r2=x*x+y*y;
                if(r2>1 || r2<.205) return 0;
                if(r2>.975 || r2<.217)return .52f;
                double a=Math.Atan2(x,y)*count/(Math.PI*2);
                return Math.Abs(a-Math.Round(a))>.486 ? .06f : .95f;
            });
        }
        static void DrawWheel()
        {
            AlignWheel();
            int count=WheelPath.Count(options.Count);
            EnsureDial(count);
            Dot(pivot+Vector2.up*4,Radius*2+6,new Color(0,.04f,.08f,.38f));
            Matrix4x4 keep=GUI.matrix;
            try
            {
                GUIUtility.RotateAroundPivot(WheelPath.Degrees(0,phase,options.Count),ScreenRect(Box(pivot,1,1)).center);
                GUI.color=navy;
                GUI.DrawTexture(ScreenRect(Box(pivot,Radius*2,Radius*2)),dial);
            }
            finally {GUI.matrix=keep;}
            for(int i=0;i<count;i++)
            {
                int n=WheelPath.Index(i,phase,options.Count);
                Choice item=options[n];
                Vector2 center=OptionCell(i).center;
                float alpha=WheelPath.Visibility(i,phase,options.Count);
                if(alpha<=.005f) continue;
                bool hot=highlighted==n || (gesture==WheelGesture.Pending && grabbed==n);
                var ink=Alpha(hot?cyan:white,alpha);
                if(hot)Dot(center,96,Alpha(cyan,.105f*alpha));
                if(item.id=="stick")
                {
                    GUI.color=ink;
                    GUI.DrawTexture(ScreenRect(Box(center,72,72)),stick);
                }
                else if(item.code!=KeyCode.None) Paint(ScreenRect(Box(center,76,76)),item.id,ink);
                else
                {
                    int dir=Direction(item.binding);
                    string title=item.id==RollId?"滚转滑块":dir>=0?rcsNames[dir]:item.id==OrbitId?"旋转手势":item.id=="throttle"?"油门":Contexts.Caption(item.binding);
                    if(item.id==RollId)DrawRoll(center-Vector2.up*13,81,46,0,PadSkin.Default,false);
                    else if(dir>=0)DrawArrow(dir,center-Vector2.up*13,43,ink);
                    else if(item.id==OrbitId) OrbitGlyph(center-Vector2.up*13,53,ink);
                    else Paint(ScreenRect(Box(center-Vector2.up*13,55,55)),item.id,ink);
                    Text(Box(center+Vector2.up*28,105,28),title,Mathf.Min(20,94f/Mathf.Max(1,title.Length)),ink);
                }
            }
            if(options.Count>8)
            {
                // Small divider between the incoming and outgoing items.
                try
                {
                    GUIUtility.RotateAroundPivot(202.5f,ScreenRect(Box(pivot,1,1)).center);
                    Round(Box(pivot-Vector2.up*159,7,104),dark,3);
                    Round(Box(pivot-Vector2.up*159,2,93),Alpha(white,.45f),1);
                }
                finally { GUI.matrix=keep; }
            }
            Dot(pivot,195,dark);
            if(showTabs)
            {
                for(int i=0;i<3;i++)Text(CategoryCell(i),tabs[i],22,category==i?cyan:white);
            }
            else
            {
                Paint(ScreenRect(Box(pivot-Vector2.up*55,40,40)),"rotate",cyan);
                Text(Box(pivot-Vector2.up*14-Vector2.right*8,139,46),tabs[category],24,white);
                Paint(ScreenRect(Box(pivot-Vector2.up*13+Vector2.right*46,24,24)),"down",Alpha(white,.8f));
                int n=options.Count==0?0:WheelPath.Index(0,phase,options.Count)+1;
                Text(Box(pivot+Vector2.up*24,162,36),n+" / "+options.Count,21,cyan);
                Text(Box(pivot+Vector2.up*57,158,32),"转动选键",17,white);
            }
            if(gesture==WheelGesture.Pull && grabbed>=0)
            {
                var item=options[grabbed];
                DrawGuides(dropPoint);
                if(item.id==RollId)DrawRoll(dropPoint,RollWidth,RollHeight,0,PadSkin.Default,true);
                else if(Direction(item.binding)>=0)DrawTranslation(Direction(item.binding),dropPoint,84,PadSkin.Default,true,false);
                else if(item.id==OrbitId) OrbitGlyph(dropPoint,76,cyan);
                else if(item.id=="stick") { GUI.color=cyan;GUI.DrawTexture(ScreenRect(Box(dropPoint,90,90)),stick); }
                else DrawKey(ScreenRect(Box(dropPoint,93,93)),item.id,PadSkin.Default,true,false);
            }
        }
    }
}
