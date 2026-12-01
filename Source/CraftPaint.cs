using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// AIRCRAFT PAINT (user 2026-12-01: "add the same customization to the aircraft that we have for the knights"; colours approved from
    /// views/aircraft_paint_PREVIEW.png). Hull panels (the blue of the painting) take the armour colour, the eagles the trim colour; metal, windows and
    /// the outline stay as painted. The colours belong to the craft itself (Building_ThunderhawkCraft, saved) and show wherever it is drawn: parked, all
    /// flights, strafing runs, shuttle travel. A painted craft gets its own pictures, baked in the background from the paintings.
    /// </summary>
    public static class CraftPaint
    {
        public const int West = 0, South = 1, North = 2, Parked = 3;
        public static readonly string[] Views = { "west", "south", "north", "parked" };

        // the paintings' own colours (median hue / saturation, 97th percentile brightness over the four pictures)
        static readonly Color32 StormOne = new Color32(85, 127, 189, 255), StormTwo = new Color32(221, 196, 141, 255), HawkOne = new Color32(80, 123, 188, 255), HawkTwo = new Color32(225, 200, 144, 255);
        public static PaintChoice Defaults(bool storm) { return new PaintChoice { one = storm ? StormOne : HawkOne, two = storm ? StormTwo : HawkTwo }; }
        public static bool Standard(bool storm, PaintChoice p) { PaintChoice d = Defaults(storm); return KnightPaint.Key(p.one, p.two) == KnightPaint.Key(d.one, d.two); }

        public static string NameOf(bool storm, PaintChoice p)
        {
            string st = p.stickers.Count > 0 ? " + " + p.stickers.Count + " sticker" + (p.stickers.Count == 1 ? "" : "s") : "";
            if (Standard(storm, p)) return "Standard colours" + st;
            long k = KnightPaint.Key(p.one, p.two);
            foreach (KnightPaint.Scheme s in KnightPaint.Houses) if (KnightPaint.Key(s.one, s.two) == k) return s.label + st;
            return "Custom colours" + st;
        }

        // ------------------------------------------------------------ stickers: the Knights' system; the craft is a 'class' of its own with maps in Data/StickerMaps
        // (Tools/craft_sticker_maps.py). Pictures: flying west (mirrored when it flies east), south and north; parked = the west view with its doors open.
        static KnightClassDef stormCls, hawkCls;
        public static KnightClassDef Cls(bool storm)
        {
            if (stormCls == null)
            {
                stormCls = new KnightClassDef { defName = "LIK_Class_Stormbird", label = "Stormbird" };
                hawkCls = new KnightClassDef { defName = "LIK_Class_Thunderhawk", label = "Thunderhawk" };
            }
            return storm ? stormCls : hawkCls;
        }
        public static bool IsCraft(KnightClassDef c) { return c != null && (c == stormCls || c == hawkCls); }
        static string Variant(int view) { return view == Parked ? "open" : "base"; }
        static string Facing(int view) { return view == South ? "south" : view == North ? "north" : "west"; }
        public static List<Stickers.LayerTex> BuildStickers(bool storm, int view, List<KnightSticker> list) { return Stickers.Build(Cls(storm), Variant(view), Facing(view), list); }

        class Layer { public Color32[] px; public int x0, y0, w, h; }
        static List<Layer> Layers(bool storm, int view, List<KnightSticker> list)
        {
            var r = new List<Layer>();
            if (list == null || list.Count == 0) return r;
            bool keep = Stickers.KeepPixels;
            Stickers.KeepPixels = true;
            try
            {
                List<Stickers.LayerTex> l = BuildStickers(storm, view, list);
                foreach (Stickers.LayerTex t in l) if (t.px != null) r.Add(new Layer { px = t.px, x0 = t.x0, y0 = t.y0, w = t.w, h = t.h });
                Stickers.Release(l);
            }
            catch (Exception e) { Log.WarningOnce("[LIK] craft stickers: " + e.Message, 0x51c1); }
            finally { Stickers.KeepPixels = keep; }
            return r;
        }

        /// <summary>Lays the stickers on the picture (any thread). Both are stored bottom row first; x0, y0 count from the top left.</summary>
        static void Lay(Color32[] px, int w, int h, List<Layer> list)
        {
            foreach (Layer l in list)
                for (int r = 0; r < l.h; r++)
                {
                    int row = h - 1 - (l.y0 + l.h - 1 - r);
                    if (row < 0 || row >= h) continue;
                    for (int x = 0; x < l.w; x++)
                    {
                        Color32 s = l.px[r * l.w + x];
                        if (s.a == 0) continue;
                        int i = row * w + l.x0 + x;
                        if (l.x0 + x >= w) continue;
                        Color32 b = px[i];
                        int a = s.a, q = 255 - a;
                        px[i] = new Color32((byte)((s.r * a + b.r * q) / 255), (byte)((s.g * a + b.g * q) / 255), (byte)((s.b * a + b.b * q) / 255), b.a);
                    }
                }
        }

        // ------------------------------------------------------------ pictures
        static string FileOf(bool storm, int view)
        {
            return AlignTool.Root == null ? null : Path.Combine(AlignTool.Root, "Textures", "Things", "Knights", storm ? "Stormbird" : "Thunderhawk", "hull_" + Views[view] + ".png");
        }

        /// <summary>The painting's pixels (main thread).</summary>
        static Color32[] Read(bool storm, int view, out int w, out int h)
        {
            w = h = 0;
            try
            {
                string f = FileOf(storm, view);
                if (f == null || !File.Exists(f)) return null;
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                try
                {
                    if (!t.LoadImage(File.ReadAllBytes(f))) return null;
                    w = t.width; h = t.height;
                    return t.GetPixels32();
                }
                finally { UnityEngine.Object.Destroy(t); }
            }
            catch (Exception e) { Log.WarningOnce("[LIK] craft paint: could not read " + Views[view] + ": " + e.Message, 0x51a7 + view); return null; }
        }

        /// <summary>Recolours in place (any thread). Same rules as Tools/paint_masks.py masks_of.</summary>
        static void Recolour(Color32[] px, bool storm, Color32 one, Color32 two)
        {
            float refA = storm ? 189f : 188f, refT = storm ? 221f : 225f;
            Parallel.For(0, (px.Length + 65535) / 65536, b =>
            {
                int end = Mathf.Min(px.Length, (b + 1) * 65536);
                for (int i = b * 65536; i < end; i++)
                {
                    Color32 c = px[i];
                    if (c.a < 6) continue;
                    int max = Math.Max(c.r, Math.Max(c.g, c.b)), min = Math.Min(c.r, Math.Min(c.g, c.b)), d = max - min;
                    if (d == 0) continue;
                    float s = d / (float)max, hue;
                    if (max == c.r) hue = (c.g - c.b) / (float)d / 6f; else if (max == c.g) hue = (2f + (c.b - c.r) / (float)d) / 6f; else hue = (4f + (c.r - c.g) / (float)d) / 6f;
                    if (hue < 0f) hue += 1f;
                    float k; Color32 t;
                    if (hue > 0.5f && hue < 0.75f && s > 0.2f) { k = Math.Min(1f, max / refA); t = one; }
                    else if (hue > 0.07f && hue < 0.19f && s > 0.15f && max > 114) { k = Math.Min(1f, max / refT); t = two; }
                    else continue;
                    px[i] = new Color32((byte)(t.r * k + 0.5f), (byte)(t.g * k + 0.5f), (byte)(t.b * k + 0.5f), c.a);
                }
            });
        }

        // ------------------------------------------------------------ the pictures of painted craft
        class Job { public Task task; public Color32[] px; public int w, h; }
        class Entry { public int version = int.MinValue; public readonly Material[] mats = new Material[4]; public readonly int[] matVersion = new int[4]; public readonly Job[] jobs = new Job[4]; public int used; }
        static readonly Dictionary<int, Entry> entries = new Dictionary<int, Entry>();

        static Material Plain(bool storm, int view)
        {
            if (storm) return view == West ? StormbirdGfx.Hull : view == South ? StormbirdGfx.HullS : view == North ? StormbirdGfx.HullN : StormbirdGfx.Parked;
            return view == West ? ThunderhawkGfx.Hull : view == South ? ThunderhawkSupport.HullS : view == North ? ThunderhawkSupport.HullN : ThunderhawkGfx.Parked;
        }

        static void Drop(Material m)
        {
            if (m == null) return;
            ThunderhawkGfx.Forget(m);
            Texture t = m.mainTexture;
            UnityEngine.Object.Destroy(m);
            if (t != null) UnityEngine.Object.Destroy(t);
        }

        /// <summary>The picture this craft is drawn with (main thread). Until a new coat is ready it shows the old one.</summary>
        public static Material Mat(Building_ThunderhawkCraft craft, bool storm, int view)
        {
            Material plain = Plain(storm, view);
            if (craft == null || craft.paint == null) return plain;
            Entry e;
            if (!entries.TryGetValue(craft.thingIDNumber, out e))
            {
                if (entries.Count >= 8)                                       // the longest unused one goes
                {
                    KeyValuePair<int, Entry> old = entries.OrderBy(x => x.Value.used).First();
                    foreach (Material m in old.Value.mats) Drop(m);
                    entries.Remove(old.Key);
                }
                entries[craft.thingIDNumber] = e = new Entry();
                for (int i = 0; i < 4; i++) e.matVersion[i] = int.MinValue;
            }
            e.used = Time.frameCount;
            Job j = e.jobs[view];
            if (j != null && j.task.IsCompleted)
            {
                e.jobs[view] = null;
                if (j.task.IsFaulted) Log.WarningOnce("[LIK] craft paint: " + j.task.Exception?.InnerException?.Message, 0x51b0 + view);
                else
                {
                    var t = new Texture2D(j.w, j.h, TextureFormat.RGBA32, true) { name = "LIK_craft_" + craft.thingIDNumber + "_" + Views[view], filterMode = FilterMode.Trilinear, wrapMode = TextureWrapMode.Clamp };
                    t.SetPixels32(j.px);
                    t.Apply(true, true);
                    Drop(e.mats[view]);
                    e.mats[view] = new Material(plain) { mainTexture = t };
                }
            }
            if (e.jobs[view] == null && e.matVersion[view] != craft.paintVersion)
            {
                e.matVersion[view] = craft.paintVersion;
                int w, h;
                Color32[] px = Read(storm, view, out w, out h);
                if (px != null)
                {
                    Color32 one = craft.paint.one, two = craft.paint.two;
                    var n = new Job { px = px, w = w, h = h };
                    bool std = Standard(storm, craft.paint);
                    List<Layer> ls = w == 2048 ? Layers(storm, view, craft.paint.stickers) : new List<Layer>();
                    n.task = Task.Run(() => { if (!std) Recolour(px, storm, one, two); Lay(px, w, h, ls); });
                    e.jobs[view] = n;
                }
            }
            return e.mats[view] ?? plain;
        }

        // ------------------------------------------------------------ the window's small pictures
        static readonly Dictionary<int, (Color32[] px, int w, int h)> small = new Dictionary<int, (Color32[], int, int)>();

        /// <summary>Half the size, recoloured at once.</summary>
        public static Texture2D Preview(bool storm, int view, PaintChoice p, Texture2D into)
        {
            int key = view + (storm ? 10 : 0);
            if (!small.TryGetValue(key, out var s))
            {
                int w, h;
                Color32[] px = Read(storm, view, out w, out h);
                if (px == null) return into;
                const int F = 2;
                int sw = w / F, sh = h / F;
                var o = new Color32[sw * sh];
                for (int y = 0; y < sh; y++)
                    for (int x = 0; x < sw; x++)
                    {
                        int r = 0, g = 0, b = 0, a = 0;
                        for (int q = 0; q < F * F; q++) { Color32 c = px[(y * F + q / F) * w + x * F + q % F]; r += c.r * c.a; g += c.g * c.a; b += c.b * c.a; a += c.a; }
                        o[y * sw + x] = a == 0 ? new Color32(0, 0, 0, 0) : new Color32((byte)(r / a), (byte)(g / a), (byte)(b / a), (byte)(a / (F * F)));
                    }
                small[key] = s = (o, sw, sh);
            }
            var c2 = (Color32[])s.px.Clone();
            if (!Standard(storm, p)) Recolour(c2, storm, p.one, p.two);
            if (into == null || into.width != s.w || into.height != s.h)
            {
                if (into != null) UnityEngine.Object.Destroy(into);
                into = new Texture2D(s.w, s.h, TextureFormat.RGBA32, false) { name = "LIK_craft_preview" };
            }
            into.SetPixels32(c2);
            into.Apply(false);
            return into;
        }

        public static void ForgetSmall()
        {
            small.Clear();
            foreach (var t in shots.Values) if (t.tex != null) UnityEngine.Object.Destroy(t.tex);
            shots.Clear();
        }

        static readonly Dictionary<int, (Texture2D tex, long key)> shots = new Dictionary<int, (Texture2D, long)>();

        /// <summary>The craft in one view with these colours and stickers (paint window and sticker editor). Returns the picture's rect.</summary>
        public static Rect DrawView(Rect r, bool storm, int view, PaintChoice p, List<Stickers.LayerTex> stickers)
        {
            int id = view + (storm ? 10 : 0);
            long key = KnightPaint.Key(p.one, p.two);
            shots.TryGetValue(id, out var s);
            if (s.tex == null || s.key != key) { s = (Preview(storm, view, p, s.tex), key); shots[id] = s; }
            if (s.tex == null) return default;
            float side = Mathf.Min(r.width, r.height);
            Rect fit = new Rect(0f, 0f, side, side) { center = r.center };
            GUI.DrawTexture(fit, s.tex);
            if (stickers != null)
                foreach (Stickers.LayerTex t in stickers)
                {
                    float k = fit.width / t.mapW;
                    GUI.DrawTexture(new Rect(fit.x + t.x0 * k, fit.y + t.y0 * k, t.w * k, t.h * k), t.tex);
                }
            return fit;
        }

        public static Rect DrawFacing(Rect r, KnightClassDef cls, PaintChoice p, string facing, List<Stickers.LayerTex> stickers)
        {
            return DrawView(r, cls == stormCls, facing == "south" ? South : facing == "north" ? North : West, p, stickers);
        }

        public static IEnumerable<Building_ThunderhawkCraft> Others(Building_ThunderhawkCraft except)
        {
            foreach (Map m in Find.Maps)
                foreach (Building_ThunderhawkCraft c in m.listerBuildings.AllBuildingsColonistOfClass<Building_ThunderhawkCraft>())
                    if (c != except) yield return c;
        }

        public static Gizmo Button(Building_ThunderhawkCraft c)
        {
            return new Command_Action
            {
                defaultLabel = "Paint " + (c.Storm ? "Stormbird" : "Thunderhawk"),
                defaultDesc = "Choose the hull and trim colours of this craft: a colour wheel, the Knight houses, or the colours of one of your Knights or craft.",
                icon = GizmoIcons.Get("LIK_Paint", null, ThunderhawkGfx.Icon),
                action = () => Find.WindowStack.Add(new Window_PaintCraft(c))
            };
        }
    }

    /// <summary>The craft's paint window: the hangar paint window's layout, with the craft turning on the pict-glass.</summary>
    public class Window_PaintCraft : Window
    {
        readonly Building_ThunderhawkCraft craft;
        readonly bool storm;
        readonly PaintChoice p;
        int viewIdx, slot, builtView = -1, version, builtVersion = -1;
        bool dragging;
        List<Stickers.LayerTex> built = new List<Stickers.LayerTex>();
        Vector2 scroll;

        public override Vector2 InitialSize => CogUI.FrameReady ? new Vector2(1150f, 820f) : new Vector2(1040f, 700f);
        protected override float Margin => CogUI.FrameReady ? 0f : base.Margin;
        public override void PreOpen() { base.PreOpen(); CogWindow.Setup(this); }

        public Window_PaintCraft(Building_ThunderhawkCraft craft)
        {
            this.craft = craft;
            storm = craft.Storm;
            p = craft.Paint.Copy();
            doCloseX = true; absorbInputAroundWindow = true; forcePause = true;
        }

        public override void PostClose() { Stickers.Release(built); CraftPaint.ForgetSmall(); }

        void Apply() { craft.SetPaint(CraftPaint.Standard(storm, p) && p.stickers.Count == 0 ? null : p.Copy()); Close(); }

        public override void DoWindowContents(Rect inRect)
        {
            if (!CogUI.FrameReady)
            {
                Body(new Rect(0f, 0f, inRect.width, inRect.height - 50f), 0f);
                if (Widgets.ButtonText(new Rect(inRect.width - 330f, inRect.height - 42f, 210f, 38f), "Paint now")) Apply();
                if (Widgets.ButtonText(new Rect(inRect.width - 110f, inRect.height - 42f, 110f, 38f), "Cancel")) Close();
                return;
            }
            Rect S = CogUI.MachineBack(inRect);
            GUI.BeginGroup(S);
            Rect R = new Rect(0f, 0f, S.width, S.height);
            Body(R, CogUI.Header(R, "HOLO.DISP. ++ HERALDRY // " + craft.LabelShort.ToUpperInvariant(), "SCRIPTORIUM.V3"));
            GUI.EndGroup();
            CogUI.MachineFront(inRect);
            Rect f = CogUI.FrameOf(inRect);
            if (CogUI.Key(new Rect(f.xMax - 480f, inRect.height - 78f, 280f, 56f), "PAINT NOW", true)) Apply();
            if (CogUI.Key(new Rect(f.xMax - 190f, inRect.height - 78f, 170f, 56f), "CANCEL", false)) Close();
        }

        void Body(Rect R, float y0)
        {
            // ---- the craft on pict-glass
            Rect pane = new Rect(10f, y0, 420f, 450f);
            CogUI.Panel(pane, "PICT-GLASS // " + (viewIdx == CraftPaint.Parked ? "ON THE PAD" : "FLYING " + CraftPaint.Views[viewIdx].ToUpperInvariant()));
            Rect glass = new Rect(pane.x + 4f, pane.y + 23f, pane.width - 8f, pane.height - 27f);
            CogUI.Fill(glass, CogUI.GLASS);
            if (builtVersion != version || builtView != viewIdx) { Stickers.Release(built); built = CraftPaint.BuildStickers(storm, viewIdx, p.stickers); builtVersion = version; builtView = viewIdx; }
            CraftPaint.DrawView(glass.ContractedBy(4f), storm, viewIdx, p, built);
            if (CogUI.Button(new Rect(glass.x + 6f, glass.y + 6f, 40f, 28f), "<")) viewIdx = (viewIdx + 3) % 4;
            if (CogUI.Button(new Rect(glass.xMax - 46f, glass.y + 6f, 40f, 28f), ">")) viewIdx = (viewIdx + 1) % 4;
            CogUI.Label(new Rect(10f, pane.yMax + 8f, 420f, 22f), CraftPaint.NameOf(storm, p).ToUpperInvariant(), CogUI.G4, 18, true);
            if (Stickers.HasMaps(CraftPaint.Cls(storm)))
            {
                if (CogUI.Button(new Rect(10f, pane.yMax + 36f, 420f, 32f), "Transfers / stickers  (" + p.stickers.Count + ")"))
                    Find.WindowStack.Add(new Window_StickerEditor(CraftPaint.Cls(storm), p, () => version++));
                CogUI.Label(new Rect(10f, pane.yMax + 72f, 420f, 46f), "> pick one and click the craft. Flying east it shows its west side mirrored.", CogUI.G2, 11, false, TextAnchor.UpperLeft, true);
            }

            // ---- pigment
            float cx = 444f, cw = 290f;
            for (int k = 0; k < 2; k++)
            {
                Rect tab = new Rect(cx + k * (cw / 2f), y0, cw / 2f - 4f, 30f);
                bool sel = k == slot;
                CogUI.Fill(tab, sel ? CogUI.PANEL_SEL : CogUI.PANEL);
                CogUI.Border(tab, sel ? CogUI.G4 : CogUI.G2, sel ? 2f : 1f);
                Widgets.DrawBoxSolid(new Rect(tab.x + 6f, tab.y + 6f, 18f, 18f), k == 0 ? p.one : p.two);
                CogUI.Border(new Rect(tab.x + 6f, tab.y + 6f, 18f, 18f), CogUI.INK, 1f);
                CogUI.Label(new Rect(tab.x + 32f, tab.y, tab.width - 34f, 30f), k == 0 ? "HULL" : "TRIM", sel ? CogUI.G4 : CogUI.G2, 15, true, TextAnchor.MiddleLeft);
                if (Widgets.ButtonInvisible(tab)) slot = k;
            }
            Rect pig = new Rect(cx, y0 + 38f, cw, 300f);
            CogUI.Panel(pig, "PIGMENT");
            Rect pg = new Rect(pig.x + 4f, pig.y + 23f, pig.width - 8f, pig.height - 27f);
            CogUI.Fill(pg, CogUI.GLASS);
            if (!Input.GetMouseButton(0)) dragging = false;
            Color c = slot == 0 ? p.one : p.two;
            if (ColourWheel.Draw(new Rect(pg.x + 8f, pg.y + 8f, pg.width - 16f, pg.height - 12f), ref c, ref dragging, "LIKcraft", true)) { if (slot == 0) p.one = c; else p.two = c; }
            CogUI.Label(new Rect(cx, pig.yMax + 8f, cw, 60f), "> hull = the panels, trim = the eagles. Metal, windows and the outline keep their own colours.", CogUI.G2, 11, false, TextAnchor.UpperLeft, true);

            // ---- schemes
            float rx = cx + cw + 14f, rw = R.width - 10f - rx;
            PaintChoice d = CraftPaint.Defaults(storm);
            if (Row(new Rect(rx, y0, rw, 32f), "Standard colours", d.one, d.two)) { p.one = d.one; p.two = d.two; }
            float bw = (rw - 6f) / 2f;
            if (CogUI.Button(new Rect(rx, y0 + 38f, bw, 30f), "Copy colours")) KnightPaint.Clipboard = new PaintChoice { one = p.one, two = p.two };
            bool can = KnightPaint.Clipboard != null;
            if (CogUI.Button(new Rect(rx + bw + 6f, y0 + 38f, bw, 30f), can ? "Paste colours" : "Paste (nothing copied)") && can) { p.one = KnightPaint.Clipboard.one; p.two = KnightPaint.Clipboard.two; }
            if (can) KnightPaint.DrawSwatch(new Rect(rx + bw + 6f + bw - 34f, y0 + 44f, 28f, 18f), KnightPaint.Clipboard.one, KnightPaint.Clipboard.two);
            Rect list = new Rect(rx, y0 + 76f, rw, R.height - 10f - y0 - 76f);
            CogUI.Panel(list, "YOUR KNIGHTS AND CRAFT // KNIGHT HOUSES");
            Rect outer = new Rect(list.x + 4f, list.y + 23f, list.width - 8f, list.height - 27f);
            List<VehiclePawn> mine = KnightPaint.OtherKnights(null);
            List<Building_ThunderhawkCraft> ships = CraftPaint.Others(craft).ToList();
            Rect view = new Rect(0f, 0f, outer.width - 16f, 2f * 34f + (mine.Count + ships.Count + KnightPaint.Houses.Count) * 36f);
            Widgets.BeginScrollView(outer, ref scroll, view);
            float yy = 0f;
            if (mine.Count + ships.Count > 0)
            {
                CogUI.Label(new Rect(4f, yy, view.width, 26f), "> YOURS - click to copy their colours", CogUI.G2, 12, true, TextAnchor.MiddleLeft);
                yy += 26f;
                foreach (Building_ThunderhawkCraft o in ships)
                {
                    PaintChoice oc = o.Paint;
                    if (Row(new Rect(0f, yy, view.width, 32f), o.LabelShort, oc.one, oc.two)) { p.one = oc.one; p.two = oc.two; }
                    yy += 36f;
                }
                foreach (VehiclePawn o in mine)
                {
                    PaintChoice oc = KnightPaint.Current(o);
                    if (Row(new Rect(0f, yy, view.width, 32f), o.LabelShort + " (" + o.def.label + ")", oc.one, oc.two)) { p.one = oc.one; p.two = oc.two; }
                    yy += 36f;
                }
                yy += 8f;
            }
            CogUI.Label(new Rect(4f, yy, view.width, 26f), "> KNIGHT HOUSES", CogUI.G2, 12, true, TextAnchor.MiddleLeft);
            yy += 26f;
            foreach (KnightPaint.Scheme s in KnightPaint.Houses)
            {
                if (Row(new Rect(0f, yy, view.width, 32f), s.label, s.one, s.two)) { p.one = s.one; p.two = s.two; }
                yy += 36f;
            }
            Widgets.EndScrollView();
        }

        bool Row(Rect r, string label, Color a, Color b)
        {
            bool sel = KnightPaint.Key(a, b) == KnightPaint.Key(p.one, p.two), over = Mouse.IsOver(r);
            CogUI.Fill(r, sel ? CogUI.PANEL_SEL : over ? CogUI.C2(10, 36, 14) : CogUI.PANEL);
            CogUI.Border(r, sel ? CogUI.G4 : over ? CogUI.G2 : CogUI.G1, sel ? 2f : 1f);
            KnightPaint.DrawSwatch(new Rect(r.x + 6f, r.y + 6f, 44f, r.height - 12f), a, b);
            Texture2D em = Window_PaintKnight.HouseEmblem(label);
            if (em != null) GUI.DrawTexture(new Rect(r.x + 56f, r.y + 3f, r.height - 6f, r.height - 6f), em, ScaleMode.ScaleToFit);
            CogUI.Label(new Rect(r.x + 60f + r.height, r.y, r.width - 64f - r.height, r.height), label.ToUpperInvariant(), sel ? CogUI.G4 : CogUI.G3, 14, true, TextAnchor.MiddleLeft);
            return Widgets.ButtonInvisible(r);
        }
    }
}
