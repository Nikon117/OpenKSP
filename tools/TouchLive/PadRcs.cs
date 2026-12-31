// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static partial class Hooks
    {
        static readonly string[] rcsNames={"上移","下移","左移","右移","前进","后退"};
        static readonly Vector2[] cardinal={Vector2.down,Vector2.up,Vector2.left,Vector2.right};
        static readonly Texture2D[] rcsIcons=new Texture2D[6];
        static int Direction(string action)
        {
            switch(action)
            {
                case "TRANSLATE_UP":return 0;
                case "TRANSLATE_DOWN":return 1;
                case "TRANSLATE_LEFT":return 2;
                case "TRANSLATE_RIGHT":return 3;
                case "TRANSLATE_FWD":return 4;
                case "TRANSLATE_BACK":return 5;
                default:return -1;
            }
        }

        // Group complete sets of four standalone directions in placement order.
        // Single additional bindings and menu children remain independently placed.
        sealed class Cross
        {
            internal readonly Key[] keys=new Key[4];
            internal Vector2 center;
            internal float radius;
            internal void Restore()
            {
                center=(keys[0].center+keys[1].center+keys[2].center+keys[3].center)*.25f;
                float span=(keys[1].center.y-keys[0].center.y+keys[3].center.x-keys[2].center.x)*.25f;
                Place(center,span);
            }
            internal void Place(Vector2 p,float spacing)
            {
                float side=0;
                foreach(var b in keys)side=Mathf.Max(side,b.size);
                float half=side*.52f;
                float ceiling=Top+BarHeight;
                float limit=Mathf.Min(w,h-ceiling)*.5f-half;
                radius=Mathf.Clamp(spacing,Mathf.Max(60,side*.80f),limit);
                float extent=radius+half;
                center=new Vector2(Mathf.Clamp(p.x,extent,w-extent),Mathf.Clamp(p.y,ceiling+extent,h-extent));
                for(int i=0;i<keys.Length;i++)keys[i].center=center+cardinal[i]*radius;
            }
            internal void Space(Key key,Vector2 requested)
            {
                Vector2 axis=cardinal[Direction(key.binding)];
                float max=Mathf.Min(Mathf.Min(center.x,w-center.x),Mathf.Min(center.y-Top-BarHeight,h-center.y));
                float half=0;
                foreach(var k in keys)half=Mathf.Max(half,k.size*.52f);
                Place(center,Mathf.Min(max-half,Vector2.Dot(requested-center,axis)));
            }
        }

        static readonly List<Cross> crosses=new List<Cross>();
        static Cross movingCross;
        static Key underCenter;
        static bool SliderSelectedAt(Cross group)
        {
            return selected!=null && selected.id==RollId && Hit(selected,group.center);
        }
        static void LinkCrosses()
        {
            movingCross=null;
            crosses.Clear();
            var sets=new List<Cross>();
            foreach(var b in buttons)
            {
                b.cross=null;
                int dir=Direction(b.binding);
                if(b.parent!=null||dir<0||dir>=4)continue;
                Cross set=null;
                foreach(var group in sets)if(group.keys[dir]==null){set=group;break;}
                if(set==null){set=new Cross();sets.Add(set);}
                set.keys[dir]=b;
            }
            foreach(var group in sets)
            {
                if(Array.IndexOf(group.keys,null)>=0)continue;
                group.Restore();
                foreach(var b in group.keys)b.cross=group;
                crosses.Add(group);
            }
        }
        static bool GrabCross(Vector2 point)
        {
            for(int i=crosses.Count-1;i>=0;i--)
            {
                Cross group=crosses[i];
                if((point-group.center).magnitude>29 || SliderSelectedAt(group))continue;
                Expand(null);
                movingCross=group;
                // A tap selects the underlying slider. A drag moves the cross.
                underCenter=NearestKey(point,null,false);
                if(underCenter!=null && underCenter.id!=RollId)underCenter=null;
                grab=point-group.center;
                selected=null;
                return true;
            }
            return false;
        }
        static void DrawCenters()
        {
            foreach(var group in crosses)
            {
                if(SliderSelectedAt(group))continue;
                bool active=movingCross==group || (selected!=null && selected.cross==group);
                if(active)
                {
                    float span=group.radius*2-38;
                    Fill(Box(group.center,span,1.6f),Alpha(white,.76f));
                    Fill(Box(group.center,1.6f,span),Alpha(white,.76f));
                }
                var ink=active?cyan:white;
                Round(Box(group.center,46,46),active?navy:Alpha(navy,.63f),10);
                Paint(ScreenRect(Box(group.center,39,39)),"move",ink);
            }
        }

        // Rasterize the arrow contours independently of Android font coverage.
        static float Arrow(int d,float x,float y)
        {
            float u=Mathf.Abs(d==2||d==3?y:x);
            float v=d==2?-x:d==3?x:d==1||d==5?-y:y;
            if(d>=4)
            {
                bool cap=Mathf.Abs(v+.835f)<.083f && u<.72f;
                bool stem=u<.093f && v>-.83f && v<.78f;
                bool tip=Mathf.Abs(v+u-.755f)<.128f && u<.65f;
                return cap||stem||tip?1:0;
            }
            bool outside=(v>=-.055f && u<=.96f-v) || (v>=-.89f && v<0 && u<.408f);
            bool inside=(v>=.12f && u<=.69f-v) || (v>=-.71f && v<=.15f && u<.224f);
            return outside&&!inside?1:0;
        }
        static void DrawArrow(int direction,Vector2 center,float side,Color ink)
        {
            var icon=rcsIcons[direction];
            if(icon==null)icon=rcsIcons[direction]=Mask(96,(x,y)=>Arrow(direction,x,y));
            GUI.color=new Color(0,.02f,.04f,.72f*ink.a);
            GUI.DrawTexture(ScreenRect(Box(center+Vector2.up*(side*.038f),side*1.08f,side*1.08f)),icon);
            GUI.color=ink;
            GUI.DrawTexture(ScreenRect(Box(center,side,side)),icon);
        }
        static void DrawTranslation(int d,Vector2 center,float side,PadSkin skin,bool on,bool down)
        {
            float alpha=skin.opacity/255f;
            var ink=Alpha(on||down?skin.active:skin.normal,alpha);
            if(down)side*=.93f;
            var at=center-Vector2.up*(.145f*side);
            var label=center+Vector2.up*(.291f*side);
            DrawArrow(d,at,side*.557f,ink);
            float font=side*.264f;
            Text(Box(label+Vector2.up*1.8f,side,side*.38f),rcsNames[d],font,new Color(0,0,0,.85f*alpha));
            Text(Box(label,side,side*.38f),rcsNames[d],font,ink);
        }
        static void DisposeArrows()
        {
            for(int i=0;i<rcsIcons.Length;i++)
            {
                if(rcsIcons[i]!=null)UnityEngine.Object.Destroy(rcsIcons[i]);
                rcsIcons[i]=null;
            }
            crosses.Clear();
            movingCross=null;
        }
    }
}
