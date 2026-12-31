// SPDX-License-Identifier: GPL-3.0-or-later
// Shared atlas resources and drawing primitives for the touch overlay.
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static partial class Hooks
    {
        static readonly Dictionary<string, Rect> atlas = new Dictionary<string, Rect>();
        static Texture2D texture;

        static byte[] Read(string name)
        {
            using (var file = typeof(Hooks).Assembly.GetManifestResourceStream(name))
            using (var stream = new MemoryStream())
            {
                file.CopyTo(stream);
                return stream.ToArray();
            }
        }

        static void AddTile(string key, int x, int y)
        {
            float w = Width, h = Height;
            atlas.Add(key, new Rect(x / w, 1 - (y + Cell) / h, Cell / w, Cell / h));
        }

        static void Open()
        {
            texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            texture.hideFlags = HideFlags.HideAndDontSave;
            if (!texture.LoadImage(Read("touch.png"), true) ||
                texture.width != Width || texture.height != Height)
                throw new InvalidDataException("Unexpected atlas dimensions");
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            Register();

#if OPENKSP_CONTROLS
            LoadStick();
#endif
            Debug.Log("OpenKSP.Live atlas " + atlas.Count + " tiles " + Width + "x" + Height);
        }

        static void Paint(Rect rect, string id, Color color)
        {
            GUI.color = color;
            GUI.DrawTextureWithTexCoords(rect, texture, atlas[id], true);
        }

        static void DrawKey(Rect tile, string id, PadSkin skin, bool on, bool down)
        {
            bool square = id == "full" || id == "cutoff";
            Color ink = on ? skin.active : skin.normal;
            float a = skin.opacity / 255f;
            float p = skin.plate / 255f * a;
            ink.a = a;
            if (p > 0)
            {
                Paint(tile, square ? "layer_square" : down ? "layer_pressed" : "layer_face",
                      new Color(1,1,1,p));
                Color edge = ink;
                edge.a = p;
                if (on || down || skin.normal.r != 255 || skin.normal.g != 255 || skin.normal.b != 255)
                {
                    if (!on && !down) edge.a *= .64f;
                    Paint(tile, square ? "layer_squareRim" : "layer_rim", edge);
                }
                if (on && !square)
                {
                    Paint(tile, "layer_halo", edge);
                    Paint(tile, "layer_led", edge);
                }
            }
            if (string.IsNullOrEmpty(id)) return;
            float d = tile.width * (down ? .735f : .8f);
            Rect glyph = new Rect(tile.center.x - .5f*d, tile.center.y - .48f*d, d, d);
            var shadow = new Rect(glyph.x, glyph.y+d*.021f, d, d);
            Paint(shadow, id, new Color(.01f,.04f,.08f,.57f*a));
            Paint(glyph, id, ink);
        }

        static partial void DrawOverlay()
        {
            if (Event.current.type != EventType.Repaint) return;
            if (texture == null) Open();
            var original = GUI.color;
            try
            {
#if OPENKSP_CONTROLS
                DrawPad();
#endif
            }
            finally { GUI.color = original; }
        }

        static partial void CloseOverlay()
        {
            if (texture != null) UnityEngine.Object.Destroy(texture);
            texture = null;
            atlas.Clear();
#if OPENKSP_CONTROLS
            ClosePad();
#endif
        }
    }
}
