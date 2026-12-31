// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    // The selection belongs to the unbounded sequence, not a numbered page.
    // Increasing phase advances the list counterclockwise. Only indices wrap.
    internal static class WheelPath
    {
        internal static int Wrap(int n,int count) {return (n%count+count)%count;}
        internal static int Count(int n) {return Math.Min(8,n);}
        internal static float Step(int n) {return 360f/Math.Max(1,Count(n));}
        internal static int First(float phase) {return (int)Math.Floor(phase+.5f);}
        // Slots run clockwise from the pointer at 12 o'clock. For a longer
        // list, put the one join below the dial, between slots 4 and 5.
        internal static int Relative(int slot,int n) { return n>8 && slot>=5 ? slot-8 : slot; }
        internal static int Index(int slot,float phase,int n)
        {
            return n==0?-1:Wrap(First(phase)+Relative(slot,n),n);
        }
        internal static float Degrees(int slot,float phase,int n) {return (slot+First(phase)-phase)*Step(n);}
        internal static float Visibility(int slot,float phase,int n)
        {
            if(n<=8)return 1;
            float k=Relative(slot,n)+3+First(phase)-phase;
            return Mathf.Clamp01(Math.Min(k+.5f,7.5f-k)*3.4f);
        }
        internal static float Angle(Vector2 delta)
        {
            return (float)(Math.Atan2(delta.x,-delta.y)*180.0/Math.PI);
        }
        internal static float Delta(float current,float previous)
        {
            return (current-previous+540f)%360f-180f;
        }
        internal static int Hit(float angle,float phase,int n)
        {
            if(n==0)return -1;
            int slot=Wrap(First(angle/Step(n)+phase)-First(phase),Count(n));
            return Visibility(slot,phase,n)<.3f?-1:Index(slot,phase,n);
        }
        internal static Vector2 Offset(float angle,float radius)
        {
            double theta=angle*Math.PI/180;
            return new Vector2((float)Math.Sin(theta)*radius,-(float)Math.Cos(theta)*radius);
        }
    }
}
