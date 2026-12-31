// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    // An action may appear on any number of independently placed buttons.
    // The origin and size of the menu below are in logical layout units.
    internal sealed class MenuLayout
    {
        [Serializable]
        internal struct Button
        {
            public string id, glyph, binding;
            public Rect local;
            internal PadSkin skin;
        }

        readonly Button[] saved;
        readonly float side, gap;
        internal readonly Vector2 size;
        internal int Count { get { return saved.Length; } }

        MenuLayout(Vector2 size, float side, float gap, Button[] saved)
        {
            this.size = size;
            this.side = side;
            this.gap = gap;
            this.saved = saved;
        }

        internal Button this[int i] { get { return saved[i]; } }

        // Do not compact visible items or recompute row counts during play.
        internal Rect Project(int i, Vector2 origin, float scale)
        {
            var r = saved[i].local;
            return new Rect(origin + r.position * scale, r.size * scale);
        }

        internal sealed class Draft
        {
            readonly List<Button> items;
            Vector2 size;
            float side, gap;

            internal Draft(Vector2 size, float side, float gap)
            {
                items = new List<Button>();
                if (!Resize(size, side, gap)) throw new ArgumentException("Menu too small");
            }

            // Simply opening settings must preserve the exact saved slots.
            internal Draft(MenuLayout previous)
            {
                items = new List<Button>(previous.saved);
                size = previous.size;
                side = previous.side;
                gap = previous.gap;
            }

            internal bool Add(string glyph, string binding)
            {
                if (String.IsNullOrEmpty(glyph)) throw new ArgumentException("Missing glyph");
                items.Add(new Button { id = Guid.NewGuid().ToString("N"), glyph = glyph, binding = binding,
                                       skin = PadSkin.Default });
                if (Resize(size, side, gap)) return true;
                items.RemoveAt(items.Count - 1);
                return false;
            }

            internal void SetSkin(int index, PadSkin skin)
            {
                var item = items[index];
                item.skin = skin;
                items[index] = item;
            }

            internal void Remove(int index)
            {
                items.RemoveAt(index);
                Resize(size, side, gap);
            }

            internal void Move(int from, int to)
            {
                if (to < 0 || to >= items.Count) throw new ArgumentOutOfRangeException("to");
                var item = items[from];
                items.RemoveAt(from);
                items.Insert(to, item);
                Resize(size, side, gap);
            }

            internal bool Resize(Vector2 area, float buttonSize, float spacing)
            {
                if (!(buttonSize > 0 && spacing >= 0 && area.x >= buttonSize && area.y >= buttonSize))
                    return false;
                float pitch = buttonSize + spacing;
                int columns = (int)((area.x + spacing) / pitch);
                int rows = (int)((area.y + spacing) / pitch);
                if (columns < 1 || rows < 1 || (long)columns * rows < items.Count) return false;
                for (int i = 0; i < items.Count; ++i)
                {
                    var item = items[i];
                    item.local = new Rect((i % columns) * pitch, (i / columns) * pitch, buttonSize, buttonSize);
                    items[i] = item;
                }
                size = area;
                side = buttonSize;
                gap = spacing;
                return true;
            }

            internal MenuLayout Save() { return new MenuLayout(size, side, gap, items.ToArray()); }
        }
    }
}
