// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static partial class Hooks
    {
        sealed class Choice
        {
            internal readonly string id, binding;
            internal readonly KeyCode code;
            internal Choice(string icon,string action,KeyCode key)
            { id=icon; binding=action; code=key; }
        }

        enum Tool { None, Add, Assign, Size, Normal, Active, Opacity }
        static Tool tool;
        static Key selected, dragging;
        static Vector2 grab;
        static int channel=-1, direct=-1, category;
        static readonly List<Choice> options=new List<Choice>();
        static readonly CultureInfo us=CultureInfo.InvariantCulture;
        static readonly Color red=new Color32(255,145,125,255);
        static readonly Color green=new Color32(132,237,174,255);
        static readonly Color blue=new Color32(112,192,255,255);
        static readonly string[] fields={"R","G","B","R","G","B","不透明","底圈","大小","高度"};
        static readonly string[] tabs={"本场景","动作","单键"};
        static readonly string[] idleBar={"+ 添加按键","新建菜单","重置","取消","保存"};
        static readonly string[] editBar={"+ 按键","功能","大小","常态","激活","透明度","移除","复制","保存"};
        static readonly int[] idleWidths={170,166,108,104,128}, editWidths={95,143,173,76,76,173,70,70,78};
        const float Top=10, BarHeight=79;
        static int[] Widths {get {return selected==null?idleWidths:editWidths;}}
        static int BarCount { get {return Widths.Length;} }
        static float BarLeft
        {
            get {int total=0;foreach(int width in Widths) total+=width;return (w-total)*.5f;}
        }
        static Rect MainCell(int i)
        {
            float x=BarLeft;
            for(int j=0;j<i;j++) x+=Widths[j];
            return new Rect(x,Top,Widths[i],BarHeight);
        }
        static Rect Shelf { get { return new Rect(w*.5f-441,Top+BarHeight+8,882,76); } }
        static string LayoutFile { get {return Path.Combine(Application.persistentDataPath,"OpenKSP","Touch",scene+".layout");} }

        static string Label(Key b)
        {
            if(IsMenu(b))return "改名";
            if(b.id==RollId)return "滚转滑块";
            if(b.id==OrbitId)return "旋转手势";
            if(b==gear) return "设置";
            if(b==joystick) return "摇杆";
            if(b==throttle) return "油门";
            if(b.code!=KeyCode.None) return b.id.Substring(4);
            return Contexts.Caption(b.binding);
        }

        static bool Adjustable(Key b) { return b!=gear && b!=joystick && b!=throttle; }
        static float MinSize(Key b) { return b.id==RollId?122:b==joystick?134:b==throttle?45:56; }
        static float MaxSize(Key b) { return b.id==RollId?960:b==joystick?300:b==throttle?96:142; }
        static void MoveTo(Key b,Vector2 p)
        {
            float half=b.size*.52f, high=b==throttle?b.size*2.12f:b.id==RollId?b.rollHeight*.52f:half;
            if(b.cross!=null){b.cross.Space(b,p);return;}
            var before=b.center;
            b.center=new Vector2(Mathf.Clamp(p.x,half,w-half),Mathf.Clamp(p.y,Top+BarHeight+high,h-high));
            if(b==joystick) hub=b.center;
            if(IsMenu(b)) Translate(b,b.center-before);
        }

        static void ClearEditTouch()
        {
            editFinger=-1;
            ClearDrag();
        }

        static void OpenEditor()
        {
            Expand(null);
            editing=true;
            category=0;
            Array.Clear(cursors,0,cursors.Length);
            error=false;
            tool=Tool.None;
            selected=null;
            ClearEditTouch();
        }

        static void CloseEditor(bool revert)
        {
            StopName();
            Expand(null);
            editing=false;
            tool=Tool.None;
            selected=null;
            ClearEditTouch();
            if(revert) BuildPad();
            else RestoreOrbit();
            if(joystick!=null) hub=joystick.center;
        }

        static void SaveLayout()
        {
            var path=LayoutFile;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var rows=new List<string>{"OpenKSP layout 3"};
                foreach(var b in buttons)
                {
                    var pos=b.parent==null?new Vector2(b.center.x/w,b.center.y/h):b.center-b.parent.frame.position;
                    var offset=b.frame.position-b.center;
                    rows.Add(string.Join(" ",b.uid,b.id,pos.x.ToString("R",us),pos.y.ToString("R",us),b.size.ToString("R",us),
                        b.skin.Pack(),b.parent==null?"-":b.parent.uid,
                        IsMenu(b)?Convert.ToBase64String(Encoding.UTF8.GetBytes(b.title)):"-",
                        offset.x.ToString("R",us),offset.y.ToString("R",us),
                        b.frame.width.ToString("R",us),(b.id==RollId?b.rollHeight:b.frame.height).ToString("R",us)));
                }
                File.WriteAllLines(path+".tmp",rows);
                if(File.Exists(path))
                {
                    if(File.Exists(path+".bak")) File.Delete(path+".bak");
                    File.Move(path,path+".bak");
                }
                File.Move(path+".tmp",path);
                Debug.Log("OpenKSP.Pad saved "+scene+" "+buttons.Count);
                CloseEditor(false);
            }
            catch(Exception e) { error=true; Debug.LogWarning("OpenKSP.Pad save "+e); }
        }

        static float Number(string text)
        {
            float value=float.Parse(text,NumberStyles.Float,us);
            if(float.IsInfinity(value)||float.IsNaN(value)) throw new FormatException();
            return value;
        }

        static bool LoadLayout()
        {
            foreach(string path in new[]{LayoutFile,LayoutFile+".bak"})
            {
                if(!File.Exists(path)) continue;
                try
                {
                    var lines=File.ReadAllLines(path);
                    bool current=lines.Length>0 && lines[0]=="OpenKSP layout 3";
                    bool menus=current || (lines.Length>0 && lines[0]=="OpenKSP layout 2");
                    if(lines.Length<2 || (!menus && lines[0]!="OpenKSP layout 1")) throw new InvalidDataException("layout version");
                    var ids=new HashSet<string>();
                    var loaded=new List<Key>();
                    Key nextGear=null, nextStick=null, nextSlider=null;
                    for(int i=1;i<lines.Length;i++)
                    {
                        var a=lines[i].Split(' ');
                        Guid guid;
                        if(a.Length!=(menus?12:6) || !Guid.TryParseExact(a[0],"N",out guid) || !ids.Add(a[0]))
                            throw new InvalidDataException("layout id");
                        var b=new Key { uid=a[0],id=a[1],center=new Vector2(Number(a[2])*w,Number(a[3])*h),
                            size=Number(a[4]),visible=true };
                        if(!PadSkin.Unpack(a[5],out b.skin)) throw new InvalidDataException("layout color");
                        if(menus && a[6]!="-")
                        {
                            b.parent=loaded.Find(k=>k.uid==a[6] && IsMenu(k));
                            if(b.parent==null || b.id=="stick" || b.id=="throttle" || b.id==RollId || b.id=="menu")
                                throw new InvalidDataException("layout parent");
                            b.center=b.parent.frame.position+new Vector2(Number(a[2]),Number(a[3]));
                        }
                        if(menus && b.id=="menu")
                        {
                            b.title=CleanTitle(Encoding.UTF8.GetString(Convert.FromBase64String(a[7])));
                            b.frame=new Rect(b.center+new Vector2(Number(a[8]),Number(a[9])),
                                             new Vector2(Number(a[10]),Number(a[11])));
                        }
                        else if(b.id=="settings" && i==1) nextGear=b;
                        else if(b.id==RollId && ship)
                        {
                            b.binding=rollChoice.binding;
                            // Layout 3's last column is a rectangle height, previously
                            // zero for all non-menu controls. Keep old 16:9 instances.
                            float saved=menus?Number(a[11]):0;
                            b.rollHeight=Mathf.Clamp(saved>0?saved:Mathf.Clamp(b.size,122,350)*LegacyAspectY,
                                                     MinRollHeight,MaxRollHeight);
                        }
                        else if(b.id=="stick" && ship && nextStick==null) nextStick=b;
                        else if(b.id=="throttle" && ship && nextSlider==null)
                        { nextSlider=b; b.binding="AXIS_THROTTLE"; }
                        else
                        {
                            Choice entry=b.id==OrbitId?orbitChoice:Array.Find(catalog,c=>c.id==b.id);
                            if(entry==null) throw new InvalidDataException("layout glyph "+b.id);
                            b.binding=entry.binding;
                            b.code=entry.code;
                        }
                        loaded.Add(b);
                    }
                    if(nextGear==null) throw new InvalidDataException("missing settings");
                    buttons.Clear();
                    buttons.AddRange(loaded);
                    gear=nextGear; joystick=nextStick; throttle=nextSlider;
                    if(gear.skin.opacity<90) gear.skin.opacity=90;
                    foreach(var b in buttons)
                    {
                        b.size=Mathf.Clamp(b.size,MinSize(b),MaxSize(b));
                        if(b.parent==null) MoveTo(b,b.center);
                    }
                    if(!current && !buttons.Exists(b=>b.id==OrbitId)) AddOrbit();
                    Debug.Log("OpenKSP.Pad loaded "+scene+" "+buttons.Count);
                    return true;
                }
                catch(Exception ex) { Debug.LogWarning("OpenKSP.Pad read layout "+ex); }
            }
            return false;
        }

        static void Choices(int tab)
        {
            category=tab;
            options.Clear();
            if(tab==0)
            {
                if(ship && tool==Tool.Add && Container(selected)==null)
                {
                    if(joystick==null) options.Add(new Choice("stick",null,KeyCode.None));
                    if(throttle==null) options.Add(new Choice("throttle","AXIS_THROTTLE",KeyCode.None));
                }
                var ids=new HashSet<string>();
                if(ship) foreach(string name in new[]{"LAUNCH_STAGES","THROTTLE_FULL","THROTTLE_CUTOFF","SAS_TOGGLE","RCS_TOGGLE","LANDING_GEAR","BRAKES","HEADLIGHT_TOGGLE","ROLL_LEFT","ROLL_RIGHT"})
                    AddChoice(name,ids);
                if(Contexts.IsEditor) foreach(string name in new[]{"Editor_modePlace","Editor_modeOffset","Editor_modeRotate","Editor_modeRoot","Editor_toggleSymMethod","Editor_toggleSymMode","Editor_toggleAngleSnap"})
                    AddChoice(name,ids);
                foreach(string group in Contexts.Groups())
                    foreach(string id in Contexts.Actions(group)) AddChoice(id,ids);
            }
            else foreach(var c in catalog)
                if((tab==2)==(c.code!=KeyCode.None)) options.Add(c);
            if(tab!=2 && ship && tool==Tool.Add && Container(selected)==null) options.Add(rollChoice);
            if(tab!=2) options.Add(orbitChoice);
            ResetRing();
        }

        static void AddChoice(string name, HashSet<string> used)
        {
            if(!used.Add(name))return;
            Choice c=Array.Find(catalog,item=>item.binding==name);
            if(c!=null) options.Add(c);
        }

        static void Choose(Choice choice)
        {
            if(tool==Tool.Add)
            {
                var parent=Container(selected);
                if(parent!=null) {AddChild(parent,choice);return;}
                float side=choice.id==RollId?RollWidth:choice.id=="stick"?213:choice.id=="throttle"?64:choice.id=="full"||choice.id=="cutoff"?76:84;
                Vector2 pos=new Vector2(w*.5f,h*.46f);
                // Find space for the new item only. Existing buttons never move.
                for(int n=0;n<55;n++)
                {
                    int k=n%11;
                    var trial=pos+new Vector2(((k+1)/2)*(k%2==0?100:-100),((n/11+1)/2)*(n/11%2==0?100:-100));
                    bool occupied=false;
                    foreach(var b in buttons)
                        if((b.center-trial).magnitude<(side+b.size)*.52f || Hit(b,trial)) {occupied=true;break;}
                    if(!occupied) {pos=trial;break;}
                }
                if(choice.id==RollId)pos=FreeRollPosition(side,RollHeight);
                selected=Add(choice.id,pos.x,pos.y,side,choice.binding);
                if(choice.id=="stick") joystick=selected;
                if(choice.id=="throttle") throttle=selected;
                MoveTo(selected,pos);
            }
            if(selected.id==RollId && choice.id!=RollId) {selected.size=84;selected.rollHeight=0;}
            selected.id=choice.id;
            selected.binding=choice.binding;
            selected.code=choice.code;
            LinkCrosses();
            tool=Tool.None;
        }

        static void RemoveSelection()
        {
            if(selected==gear || selected==null) return;
            if(selected==joystick) joystick=null;
            if(selected==throttle) throttle=null;
            Key parent=selected.parent;
            if(IsMenu(selected))
            {
                Expand(null);
                buttons.RemoveAll(k=>k.parent==selected);
            }
            buttons.Remove(selected);
            selected=parent;
            LinkCrosses();
            if(parent!=null) Arrange(parent,parent.frame);
            tool=Tool.None;
        }

        static void SelectTool(Tool next)
        {
            tool=tool==next?Tool.None:next;
            if(WheelOpen) ShowWheel();
        }

        static void Command(int i)
        {
            if(i==BarCount-1) { SaveLayout();return; }
            if(selected==null && i==BarCount-2) { CloseEditor(true);return; }
            if(i==0) { SelectTool(Tool.Add);return; }
            if(selected==null)
            {
                if(i==1) NewMenu();
                if(i==2) {Expand(null);BuildPad(true);tool=Tool.None;}
                return;
            }
            switch(i)
            {
                case 1: if(IsMenu(selected)) {tool=Tool.None;Rename();} else if(Adjustable(selected)) SelectTool(Tool.Assign);break;
                case 2: SelectTool(Tool.Size);break;
                case 3: SelectTool(Tool.Normal);break;
                case 4: SelectTool(Tool.Active);break;
                case 5: SelectTool(Tool.Opacity);break;
                case 6: RemoveSelection();break;
                case 7: Duplicate();break;
            }
        }

        static void Duplicate()
        {
            if(!Adjustable(selected))return;
            var source=selected;
            if(IsMenu(source))
            {
                NewMenu();
                var menu=selected;
                menu.title=source.title;
                menu.skin=source.skin;
                menu.size=source.size;
                menu.frame=source.frame;
                Translate(menu,menu.center-source.center);
                foreach(var child in buttons.FindAll(b=>b.parent==source))
                {
                    var copy=Add(child.id,0,0,child.size,child.binding);
                    copy.code=child.code;
                    copy.skin=child.skin;
                    copy.parent=menu;
                    copy.center=child.center+menu.frame.position-source.frame.position;
                }
                return;
            }
            tool=Tool.Add;
            Choose(new Choice(source.id,source.binding,source.code));
            if(selected==source)return;
            selected.skin=source.skin;
            if(source.id==RollId)
            {
                selected.size=source.size;
                selected.rollHeight=source.rollHeight;
                MoveTo(selected,FreeRollPosition(source.size,source.rollHeight));
            }
            else Adjust(8,Mathf.RoundToInt(source.size));
        }

        static int FirstField { get {return tool==Tool.Size?8:tool==Tool.Opacity?6:tool==Tool.Active?3:0;} }
        static int FieldCount { get {return tool==Tool.Size?(selected.id==RollId?2:1):tool==Tool.Opacity?2:3;} }
        static Rect Field(int index)
        {
            float width=Shelf.width/FieldCount;
            return new Rect(Shelf.x+(index-FirstField)*width,Shelf.y,width,Shelf.height);
        }

        static int GetField(int i)
        {
            return i==9?Mathf.RoundToInt(selected.rollHeight):i==8?Mathf.RoundToInt(selected.size):selected.skin.Get(i);
        }
        static int Minimum(int i) {return i==9?MinRollHeight:i==8?(int)MinSize(selected):i==6 && selected==gear?90:0;}
        static int Maximum(int i) {return i==9?MaxRollHeight:i==8?(int)MaxSize(selected):255;}

        static void Adjust(int i,int value)
        {
            int n=Mathf.Clamp(value,Minimum(i),Maximum(i));
            if(i==9) {selected.rollHeight=n;MoveTo(selected,selected.center);}
            else if(i==8)
            {
                float before=selected.size;
                selected.size=n;
                if(selected.cross!=null)selected.cross.Place(selected.cross.center,selected.cross.radius);
                else if(selected.parent==null) MoveTo(selected,selected.center);
                else if(!Arrange(selected.parent,selected.parent.frame)) {selected.size=before;overflow=true;}
            }
            else selected.skin.Set(i,n);
        }

        static Rect Handle(Key b)
        {
            var r=b.id==RollId?RollRect(b).max:
                b.center+new Vector2(b.size*.45f,b.size*(b==throttle?2f:b.Quick?.34f:.45f));
            r.x=Mathf.Min(r.x,w-18);
            r.y=Mathf.Min(r.y,h-18);
            return Box(r,48,48);
        }

        static void EditDown(Vector2 p)
        {
            ClearDrag();
            for(int i=0;i<BarCount;i++) if(MainCell(i).Contains(p))
            {
                if(selected!=null && (i==5 || (i==2 && selected.id!=RollId)) && p.y>Top+BarHeight*.51f)
                {
                    tool=Tool.None;
                    direct=i==2?8:6;
                    EditMove(p);
                }
                else Command(i);
                return;
            }
            if(WheelOpen && WheelDown(p)) return;
            if(tool!=Tool.None && !WheelOpen && Shelf.Contains(p))
            {
                for(int i=FirstField;i<FirstField+FieldCount;i++)
                {
                    var r=Field(i);
                    if(!r.Contains(p))continue;
                    if(p.x<r.x+50) Adjust(i,GetField(i)-1);
                    else if(p.x>=r.xMax-50) Adjust(i,GetField(i)+1);
                    else {channel=i;EditMove(p);}
                    return;
                }
                return;
            }
            tool=Tool.None;
            if(GripDown(p)) return;
            if(expanded==null && GrabCross(p))return;
            if(selected!=null && selected.parent==null && Handle(selected).Contains(p))
            {
                gesture=WheelGesture.Resize;initialSide=selected.size;initialHeight=selected.rollHeight;firstPoint=p;
                return;
            }
            selected=null;
            if(expanded!=null)
            {
                selected=NearestKey(p,expanded,false);
                if(selected==null && expanded.frame.Contains(p)) selected=expanded;
            }
            if(selected==null)selected=NearestKey(p,null,false);
            Expand(Container(selected));
            if(selected!=null && Hit(selected,p)) {dragging=selected;grab=p-selected.center;previousRaw=selected.center;}
            else if(selected==null)
            {
                gesture=WheelGesture.Blank;
                waitingSince=Time.unscaledTime;
                firstPoint=p;
            }
        }

        static void ClearDrag() {movingCross=null;underCenter=null;ClearGuides();dragging=null;channel=direct=-1;grip=0;gesture=WheelGesture.Idle;}

        static void EditMove(Vector2 p)
        {
            if(gesture!=WheelGesture.Idle) {WheelMove(p);return;}
            if(direct>=0)
            {
                var cell=MainCell(direct==8?2:5);
                float fraction=Mathf.Clamp01((p.x-cell.x-17)/(cell.width-34));
                int value=direct==8 ? Mathf.RoundToInt(Mathf.Lerp(MinSize(selected),MaxSize(selected),fraction))
                                      : Mathf.RoundToInt((1-fraction)*255f);
                Adjust(direct,value);
                return;
            }
            if(grip!=0) {GripMove(p);return;}
            if(movingCross!=null)
            {
                if(underCenter!=null && (p-grab-movingCross.center).sqrMagnitude<36)return;
                underCenter=null;
                movingCross.Place(p-grab,movingCross.radius);
                return;
            }
            if(dragging!=null)
            {
                if(dragging.cross!=null)dragging.cross.Space(dragging,p-grab);
                else if(dragging.parent!=null) Reorder(dragging,p);
                else
                {
                    Vector2 point=p-grab;
                    if(!movingKey && (point-dragging.center).sqrMagnitude<16) return;
                    movingKey=true;
                    MoveTo(dragging,SnapToKeys(dragging,point,dragging.size,dragging==throttle));
                }
            }
            if(channel<0)return;
            Rect r=Field(channel);
            float t=Mathf.Clamp01((p.x-r.x-62)/(r.width-124));
            Adjust(channel,Minimum(channel)+Mathf.FloorToInt((Maximum(channel)-Minimum(channel)+1)*t+.0005f));
        }

        static void DrawShelf()
        {
            if(WheelOpen) {DrawWheel();return;}
            Round(Shelf,navy);
            for(int i=FirstField;i<FirstField+FieldCount;i++)
            {
                var cell=Field(i);
                int n=GetField(i);
                float fraction=(float)(n-Minimum(i))/(Maximum(i)-Minimum(i));
                Color color=i>=6?cyan:i%3==0?red:i%3==1?green:blue;
                float x=cell.x+62,y=cell.y+50,width=cell.width-124;
                Text(new Rect(cell.x,cell.y,50,76),"-",29,white);
                Text(new Rect(cell.xMax-50,cell.y,50,76),"+",29,white);
                string label=i==8 && selected.id==RollId?"宽度":fields[i];
                Text(new Rect(x,cell.y+3,width,31),label+"  "+n,21,color);
                Fill(new Rect(x,y,width,5),new Color(.36f,.49f,.63f,.5f));
                Fill(new Rect(x,y,width*fraction,5),color);
                Fill(new Rect(x+width*fraction-7,y-8,14,21),color);
            }
        }

        static void DrawEditor()
        {
            for(int pass=0;pass<(expanded==null?2:3);pass++)
            {
                if(pass==2) DrawFrame();
                foreach(var b in buttons)
                {
                if(pass==2 ? b.parent!=expanded : b.parent!=null || (b.id==RollId)!=(pass==0)) continue;
                if(b==selected)
                {
                    float sx=b==throttle?b.size*1.18f:b.size+12;
                    float sy=b.id==RollId?b.rollHeight+12:b==throttle?b.size*4.19f:b.Quick?b.size*.83f:b.size+12;
                    var rect=Box(b.center,sx,sy);
                    Paint(ScreenRect(rect),b.Quick||b==throttle||b.id==RollId||Direction(b.binding)>=0?"layer_squareRim":"layer_rim",cyan);
                }
                DrawOne(b,b.center,b.skin,b==selected&&(tool==Tool.Active || (IsMenu(b)&&tool!=Tool.Normal)),false,b.size);
                }
                if(pass==1)DrawCenters();
            }
            if(movingKey && dragging!=null) DrawGuides(dragging.center);
            if(selected!=null && selected.parent==null)
            {
                var point=Handle(selected).center;
                Dot(point,43,cyan);
                Paint(ScreenRect(Box(point,31,31)),"resize",navy);
            }
            var names=selected==null?idleBar:editBar;
            Round(new Rect(BarLeft-7,Top-4,w-2*BarLeft+14,BarHeight+10),navy,20);
            for(int i=0;i<names.Length;i++)
            {
                var rect=MainCell(i);
                var center=rect.center;
                var inset=Box(center,rect.width-8,rect.height-15);
                string label=names[i];
                bool active=tool!=Tool.None && (int)tool==i+1;
                Color ink=active?cyan:white;
                if(active) Round(inset,Alpha(cyan,.13f));
                if(i==names.Length-1)
                {
                    Round(inset,cyan,15);
                    ink=navy;
                    if(error)label="重试";
                    else if(selected!=null) { Paint(ScreenRect(Box(center,43,43)),"check",ink);continue; }
                }
                if(selected==null)
                {
                    if(i==1) {Paint(ScreenRect(Box(center-Vector2.right*55,34,34)),"group",ink);rect.x+=14;}
                    if(i==2) ink=red;
                }
                else if(i==0 && Container(selected)!=null) label="+ 子键";
                else if(i==1)
                {
                    if(!active)Round(inset,Alpha(white,.075f));
                    if(!Adjustable(selected)) ink=Color.gray;
                    label=IsMenu(selected)?selected.title:Label(selected);
                    Text(Box(center-Vector2.up*15,rect.width,27),IsMenu(selected)?"菜单改名":"按键功能",17,cyan);
                    rect=Box(center+Vector2.up*11,rect.width-12,32);
                    if(label.Length>8) label=label.Substring(0,7)+"…";
                }
                else if(i==2 && selected.id==RollId)
                {
                    if(!active)Round(inset,Alpha(white,.075f));
                    Text(Box(center-Vector2.up*15,rect.width,27),"宽度 × 高度",17,cyan);
                    Text(Box(center+Vector2.up*11,rect.width,32),GetField(8)+" × "+GetField(9),22,ink);
                    continue;
                }
                else if(i==2 || i==5)
                {
                    float t=i==2?(selected.size-MinSize(selected))/(MaxSize(selected)-MinSize(selected)):1-selected.skin.opacity/255f;
                    string value=i==2?GetField(8).ToString():Mathf.RoundToInt(100*t)+"%";
                    Text(Box(center+new Vector2(-43,-15),82,28),label,19,Alpha(white,.8f));
                    Text(Box(center+new Vector2(43,-15),77,28),value,21,white);
                    float x=rect.x+17,y=center.y+15,width=rect.width-34;
                    Fill(new Rect(x,y-2,width,4),Alpha(white,.22f));
                    Fill(new Rect(x,y-2,width*t,4),cyan);
                    Dot(new Vector2(x+width*t,y),17,cyan);
                    continue;
                }
                else if(i==3 || i==4)
                {
                    Dot(center-Vector2.up*12,34,Alpha(white,.25f));
                    Dot(center-Vector2.up*12,29,i==3?selected.skin.normal:selected.skin.active);
                    rect=Box(center+Vector2.up*19,rect.width,26);
                    Text(rect,label,17,ink);
                    continue;
                }
                else if(i==6 || i==7)
                {
                    ink=i==6?(selected==gear?Color.gray:red):Adjustable(selected)?white:Color.gray;
                    Paint(ScreenRect(Box(center,40,40)),i==6?"trash":"copy",ink);
                    continue;
                }
                Text(rect,label,Mathf.Min(23,(rect.width-4)/Mathf.Max(1,label.Length)),ink);
            }
            if(tool!=Tool.None) DrawShelf();
        }
    }
}
