// SPDX-License-Identifier: GPL-3.0-or-later
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static partial class Hooks
    {
        const string RollId="rollSlider";
        const float RollWidth=360, RollHeight=104, LegacyAspectY=9f/16f;
        const int MinRollHeight=48, MaxRollHeight=300;
        static readonly Choice rollChoice=new Choice(RollId,"AXIS_ROLL",KeyCode.None);
        static bool driving;

        static void ClearStickAxes()
        {
            Bindings.Axis(driving?"AXIS_WHEEL_THROTTLE":"AXIS_PITCH",0,false);
            Bindings.Axis(driving?"AXIS_WHEEL_STEER":"AXIS_YAW",0,false);
        }
        static void Drive(Vector2 axes)
        {
            bool wheels=Contexts.WheelDrive;
            if(wheels!=driving) ClearStickAxes();
            driving=wheels;
            // Positive wheelSteer turns left. GUI y increases downward.
            Bindings.Axis(wheels?"AXIS_WHEEL_STEER":"AXIS_YAW",wheels?-axes.x:axes.x,true);
            Bindings.Axis(wheels?"AXIS_WHEEL_THROTTLE":"AXIS_PITCH",wheels?-axes.y:axes.y,true);
        }

        static Rect RollRect(Key b,float scale=1)
        {
            return Box(b.center,b.size*scale,b.rollHeight*scale);
        }

        // Raw Unity coordinates are bottom-left based. Project into the same
        // safe area as the controls, while screen midpoint uses the whole display.
        internal static bool InRollZone(Vector2 screen)
        {
            if(!enabled || editing || unit<=0) return false;
            Vector2 local=new Vector2(screen.x-safe.x,safe.yMax-screen.y)/unit;
            foreach(var b in buttons)
                if(b.id==RollId && b.visible && Shown(b) && RollRect(b,1.20f).Contains(local))
                    return true;
            return false;
        }

        // The painted end ticks and input limits must use the same travel.
        // Height changes only the artwork and touch target, never the gain.
        static float RollTravel(float width)
        {
            return width*.5f-Mathf.Clamp(width*.10f,12,22);
        }
        static void Roll(Key b,Vector2 point)
        {
            b.roll=Mathf.Clamp((point.x-b.center.x)/RollTravel(b.size),-1f,1f);
            Bindings.Axis("AXIS_ROLL",b.roll,true);
        }

        static void CenterRoll(Key released)
        {
            released.roll=0;
            foreach(var b in buttons)
                if(b!=released && b.id==RollId && b.finger>=0)
                {
                    Bindings.Axis("AXIS_ROLL",b.roll,true);
                    return;
                }
            Bindings.Axis("AXIS_ROLL",0,false);
        }

        static Vector2 FreeRollPosition(float width,float height)
        {
            // Prefer the right-hand side and leave the RCS pad available.
            Vector2 best=new Vector2(w*.68f,h*.58f);
            float bestDistance=float.PositiveInfinity;
            for(float y=Top+BarHeight+height*.55f;y<=h-height*.55f;y+=38)
                for(float x=w*.5f+width*.55f;x<=w-width*.55f;x+=38)
                {
                    Vector2 p=new Vector2(x,y);
                    float distance=(p-new Vector2(w*.68f,h*.58f)).sqrMagnitude;
                    if(distance>=bestDistance) continue;
                    bool free=true;
                    foreach(var b in buttons)
                    {
                        if(b.parent!=null)continue;
                        float half=b.size*.52f;
                        float high=b==throttle?b.size*2.12f:b.id==RollId?b.rollHeight*.52f:half;
                        if(Mathf.Abs(b.center.x-x)<width*.56f+half && Mathf.Abs(b.center.y-y)<height*.56f+high)
                        {free=false;break;}
                    }
                    if(free){best=p;bestDistance=distance;}
                }
            return best;
        }

        static void DrawRoll(Vector2 center,float width,float height,float value,PadSkin skin,bool held)
        {
            float scale=Mathf.Min(width,height/LegacyAspectY);
            float alpha=skin.opacity/255f;
            float plate=skin.plate/255f*alpha;
            Color ink=Alpha(held?skin.active:skin.normal,alpha);
            float mark=Mathf.Max(1,scale*.009f);
            Round(Box(center,width,height),new Color(.035f,.08f,.13f,plate*.56f),scale*.045f);
            Color frame=Alpha(ink,.53f*skin.plate/255f);
            float top=center.y-height*.5f;
            for(int edge=-1;edge<=1;edge+=2)
            {
                Fill(Box(center+Vector2.up*(edge*(height-mark)*.5f),width*.92f,mark),frame);
                Fill(Box(center+Vector2.right*(edge*(width-mark)*.5f),mark,height*.86f),frame);
            }
            float y=top+height*.62f;
            var track=new Vector2(center.x,y);
            float travel=RollTravel(width);
            Text(Box(center-Vector2.up*(height*.29f),width*.74f,height*.32f),"ROLL",scale*.098f,ink);
            Fill(Box(track,travel*2,mark*2),Alpha(ink,.78f));
            int ticks=4*Mathf.Clamp(Mathf.RoundToInt(travel/52),2,10);
            for(int n=-ticks;n<=ticks;n++)
            {
                float size=height*(n==0?.47f:n%4==0?.33f:n%2==0?.21f:.115f);
                Fill(Box(track+Vector2.right*(travel*n/ticks),mark*(n%4==0?1.6f:1f),size),Alpha(ink,n%4==0?.92f:.67f));
            }
            if(held) Fill(Box(track+Vector2.right*(travel*value*.5f),Mathf.Abs(travel*value),mark*3),ink);
            var thumbAt=track+Vector2.right*(travel*value);
            float gripWidth=Mathf.Clamp(scale*.080f,10,24);
            Round(Box(thumbAt,gripWidth+mark*2.5f,height*.50f),new Color(0,0,0,alpha*.58f),gripWidth*.21f);
            Round(Box(thumbAt,gripWidth,height*.46f),ink,gripWidth*.15f);
            Fill(Box(thumbAt,mark*1.3f,height*.28f),new Color(0,0,0,alpha*.64f));
        }
    }
}
