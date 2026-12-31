// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static partial class Hooks
    {
        static Key expanded, naming;
        static TouchScreenKeyboard keyboard;
        static int grip;
        static Rect oldFrame;
        static Vector2 initial;
        static bool overflow;
        const float Margin=18, Gap=12;
        static bool IsMenu(Key b) {return b!=null && b.id=="menu";}
        static bool Shown(Key b) {return b.parent==null || b.parent==expanded;}
        static Key Container(Key b) {return b==null?null:IsMenu(b)?b:b.parent;}

        static void Expand(Key menu)
        {
            if(expanded!=menu)
            {
                if(expanded!=null)
                    foreach(var b in buttons) if(b.parent==expanded && b.finger>=0) Release(b,true);
                expanded=menu;
                overflow=false;
            }
        }

        static void NewMenu()
        {
            int i=1;
            while(buttons.Exists(k=>IsMenu(k) && k.title=="菜单"+i)) i++;
            var b=Add("menu",w*.5f,h*.46f,96);
            b.title="菜单"+i;
            // Place just the new anchor. Repeated commands cannot move old buttons.
            for(int n=0;n<30;n++)
            {
                Vector2 p=new Vector2(w*.5f+(n%6)*100,h*.46f+(n/6)*88);
                if(!buttons.Exists(k=>k!=b && k.parent==null && (Hit(k,p)||(p-k.center).magnitude<98))) { b.center=p; break; }
            }
            b.frame=KeepFrame(new Rect(b.center.x-392,b.center.y-110,312,220));
            selected=b;
            Expand(b);
            tool=Tool.None;
        }

        static Rect KeepFrame(Rect r)
        {
            r.width=Mathf.Clamp(r.width,90,w-60);
            r.height=Mathf.Clamp(r.height,90,h-200);
            r.x=Mathf.Clamp(r.x,28,w-28-r.width);
            r.y=Mathf.Clamp(r.y,172,h-28-r.height);
            return r;
        }

        // Frame and positions are already final outside the editor. Only translate.
        static void Translate(Key menu, Vector2 delta)
        {
            var r=menu.frame;
            r.position+=delta;
            r=KeepFrame(r);
            delta=r.position-menu.frame.position;
            menu.frame=r;
            foreach(var b in buttons) if(b.parent==menu) b.center+=delta;
        }

        static bool Arrange(Key menu,Rect frame)
        {
            if(!editing || !IsMenu(menu) || expanded!=menu) return false;
            var children=buttons.FindAll(b=>b.parent==menu);
            frame=KeepFrame(frame);
            float side=56;
            foreach(var b in children) side=Mathf.Max(side,b.size);
            Vector2 area=frame.size-Vector2.one*Margin*2;
            if(area.x<side || area.y<side) return false;
            var layout=new MenuLayout.Draft(area,side,Gap);
            foreach(var b in children)
                if(!layout.Add(b.id,b.binding)) return false;
            var result=layout.Save();
            for(int i=0;i<children.Count;i++)
                children[i].center=result.Project(i,frame.position+Vector2.one*Margin,1).center;
            menu.frame=frame;
            overflow=false;
            return true;
        }

        static void AddChild(Key menu,Choice c)
        {
            var child=Add(c.id,0,0,84,c.binding);
            child.code=c.code;
            child.parent=menu;
            if(Arrange(menu,menu.frame)) {selected=child;tool=Tool.None;return;}
            buttons.Remove(child);
            overflow=true;
            tool=Tool.None;
        }

        static void Reorder(Key b,Vector2 point)
        {
            var target=buttons.Find(k=>k.parent==b.parent && k!=b && Hit(k,point));
            if(target==null) return;
            var pos=buttons.IndexOf(target);
            buttons.Remove(b);
            buttons.Insert(pos,b);
            Arrange(b.parent,b.parent.frame);
        }

        static bool GripDown(Vector2 p)
        {
            if(expanded==null)return false;
            oldFrame=expanded.frame;
            grip=Box(oldFrame.min,64,64).Contains(p)?1:Box(oldFrame.max,64,64).Contains(p)?2:0;
            if(grip==0) return false;
            selected=expanded;
            initial=p;
            return true;
        }

        static void GripMove(Vector2 p)
        {
            var delta=p-initial;
            if(grip==1) Translate(expanded,oldFrame.position+delta-expanded.frame.position);
            else
            {
                var r=oldFrame;
                r.size=new Vector2(Mathf.Clamp(r.width+delta.x,92,w-r.x-28),
                    Mathf.Clamp(r.height+delta.y,92,h-r.y-28));
                overflow=!Arrange(expanded,r);
            }
        }

        static string CleanTitle(string text)
        {
            text=(text??"").Replace('\n',' ').Replace('\r',' ').Replace('\t',' ').Trim();
            if(text.Length==0) return "菜单";
            var chars=StringInfo.ParseCombiningCharacters(text);
            return chars.Length>24?text.Substring(0,chars[24]):text;
        }

        static void Rename()
        {
            naming=selected;
            keyboard=TouchScreenKeyboard.Open(naming.title,TouchScreenKeyboardType.Default,
                false,false,false,false,"菜单名称",48);
            if(keyboard==null) naming=null;
        }

        static bool NameInput(bool blocked)
        {
            // On Android the final IME result can arrive one frame before the
            // input lock is lifted. Surface.Cancel fires on both lock edges.
            // Keep ownership of this edit until the second edge has passed.
            if(keyboard!=null)
            {
                var state=keyboard.status;
                if(state==TouchScreenKeyboard.Status.Visible) return true;
                if(state==TouchScreenKeyboard.Status.Done) naming.title=CleanTitle(keyboard.text);
                keyboard=null;
            }
            if(blocked) return true;
            naming=null;
            ClearEditTouch();
            return false;
        }

        static void StopName()
        {
            if(keyboard!=null) keyboard.active=false;
            keyboard=null;
            naming=null;
        }

        static void DrawMenuName(Key b,Vector2 center,float side,PadSkin skin,bool on,bool held)
        {
            DrawKey(ScreenRect(Box(center,side,side)),"",skin,on,held);
            Color ink=on?skin.active:skin.normal;
            float alpha=skin.opacity/255f;
            float width=side*(held ? .68f : .75f);
            if(caption==null) InitStyle();
            string name=b.title;
            // Measure against the actual Unity font, including mixed CJK/Latin runs.
            caption.fontSize=64;
            float pixels=caption.CalcSize(new GUIContent(name)).x;
            var indices=StringInfo.ParseCombiningCharacters(name);
            if(indices.Length>2 && pixels>64*3.45f)
            {
                int mid=indices[indices.Length/2];
                name=name.Substring(0,mid)+"\n"+name.Substring(mid);
            }
            Vector2 size=caption.CalcSize(new GUIContent(name));
            float font=Mathf.Min(side*.33f,64*width/Mathf.Max(1,size.x),64*side*.61f/Mathf.Max(1,size.y));
            Text(Box(center+Vector2.up*1.5f,side,side),name,font,new Color(0,0,0,.63f*alpha));
            Text(Box(center,side,side),name,font,Alpha(ink,alpha));
        }

        static void DrawFrame()
        {
            var r=expanded.frame;
            var tone=overflow?red:cyan;
            Fill(r,Alpha(navy,.38f));
            Fill(new Rect(r.x,r.y,r.width,2),tone);
            Fill(new Rect(r.x,r.yMax-2,r.width,2),tone);
            Fill(new Rect(r.x,r.y,2,r.height),tone);
            Fill(new Rect(r.xMax-2,r.y,2,r.height),tone);
            if(overflow) Text(new Rect(r.x,r.y-44,r.width,41),"请放大菜单框",21,red);
            DrawKey(ScreenRect(Box(r.min,55,55)),"move",PadSkin.Default,true,false);
            DrawKey(ScreenRect(Box(r.max,55,55)),"resize",PadSkin.Default,true,false);
        }
    }
}
