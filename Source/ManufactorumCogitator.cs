using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace LIK
{
    /// <summary>
    /// The manufactorum's own cogitator (user 2026-11-30: "is the manufactorum ui like the other station ui?", mock approved "that looks perfect":
    /// mod assets/_ui_mockups/manufactorum_cogitator_mock.png). Only another view of the ordinary bills: the Bills tab stays and saves do not change.
    /// </summary>
    public class Dialog_Manufactorum : Window
    {
        enum Cat { All, Parts, Arms, Carapace, Modules }
        static readonly string[] CatNames = { "ALL", "PARTS", "ARM WEAPONS", "CARAPACE", "MODULES" };
        const float CardW = 188f, CardH = 124f, Gap = 8f;
        static readonly Color Amber = new Color(235f / 255f, 190f / 255f, 80f / 255f);

        // remembered between openings
        static KnightClassDef cls;
        static Cat cat = Cat.All;
        static RecipeDef pick;

        readonly Building_Manufactorum m;
        readonly List<KnightClassDef> classes;
        int amount = 1;
        BillRepeatModeDef mode = BillRepeatModeDefOf.RepeatCount;
        Vector2 cardScroll, queueScroll;
        int dragging;                                        // which scroll bar is held (0 = none)

        public override Vector2 InitialSize { get { return new Vector2(CogUI.TW, CogUI.TH); } }
        protected override float Margin { get { return 0f; } }
        public override void PreOpen() { base.PreOpen(); CogWindow.Setup(this); }

        public Dialog_Manufactorum(Building_Manufactorum m)
        {
            this.m = m;
            doCloseX = true; forcePause = true; absorbInputAroundWindow = true; closeOnAccept = false;
            string[] want = { "Armiger", "Destrier", "Questoris", "Cerastus", "Dominus", "Acastus" };
            classes = DefDatabase<KnightClassDef>.AllDefsListForReading
                .OrderBy(c => { int i = System.Array.FindIndex(want, w => c.defName.EndsWith(w)); return i < 0 ? 99 : i; }).ToList();
            if (cls == null || !classes.Contains(cls)) cls = classes.FirstOrDefault(c => c.Unlocked) ?? classes.FirstOrDefault();
            if (pick == null || !Shown(cls, Cat.All).Contains(pick)) PickFirst();
        }

        void PickFirst() { pick = Shown(cls, cat).FirstOrDefault() ?? Shown(cls, Cat.All).FirstOrDefault(); }

        // ------------------------------------------------------------ which recipe belongs where
        static ThingDef Product(RecipeDef r) { return r.ProducedThingDef ?? (r.products.NullOrEmpty() ? null : r.products[0].thingDef); }

        /// <summary>null = not an item of this class.</summary>
        static Cat? Category(RecipeDef r, KnightClassDef c)
        {
            ThingDef p = Product(r);
            if (p == null || c == null) return null;
            if (c.parts.Contains(p)) return Cat.Parts;
            if (p == c.lifeSupport || p == c.voidShield || DefDatabase<KnightModuleDef>.AllDefsListForReading.Any(m => m.item == p)) return Cat.Modules;
            bool carapace = false;
            foreach (KnightMount mt in c.mounts)
            {
                if (!mt.options.Any(o => o.weapon == p)) continue;
                if (mt.key.StartsWith("arm")) return Cat.Arms;
                carapace = true;
            }
            if (carapace) return Cat.Carapace;
            return c.heads.Any(h => h.item == p) ? Cat.Modules : (Cat?)null;
        }

        Dictionary<KnightClassDef, List<KeyValuePair<RecipeDef, Cat>>> sorted;

        List<KeyValuePair<RecipeDef, Cat>> Of(KnightClassDef c)
        {
            if (sorted == null) sorted = new Dictionary<KnightClassDef, List<KeyValuePair<RecipeDef, Cat>>>();
            List<KeyValuePair<RecipeDef, Cat>> l;
            if (c == null) return new List<KeyValuePair<RecipeDef, Cat>>();
            if (sorted.TryGetValue(c, out l)) return l;
            l = new List<KeyValuePair<RecipeDef, Cat>>();
            foreach (RecipeDef r in m.def.AllRecipes)
            {
                if (Product(r) == null) continue;
                Cat? k = Category(r, c);
                if (k != null) l.Add(new KeyValuePair<RecipeDef, Cat>(r, k.Value));
                else if (!classes.Any(x => Category(r, x) != null)) l.Add(new KeyValuePair<RecipeDef, Cat>(r, Cat.All));      // other mods' recipes: under every class
            }
            l = l.OrderBy(x => x.Value == Cat.All ? 9 : (int)x.Value).ToList();
            sorted[c] = l;
            return l;
        }

        List<RecipeDef> Shown(KnightClassDef c, Cat k) { return Of(c).Where(x => k == Cat.All || x.Value == k).Select(x => x.Key).ToList(); }

        // ------------------------------------------------------------ state of an item
        static bool STCLocked(RecipeDef r, out int have, out int need)
        {
            var e = r.GetModExtension<DefModExtension_RequiresSTC>();
            have = need = 0;
            if (e == null) return false;
            need = e.fragments;
            have = GameComponent_STC.Instance?.Applied(e.weaponKey) ?? 0;
            return have < need;
        }

        bool Available(RecipeDef r) { return r.AvailableNow && r.AvailableOnNow(m); }

        struct Mat { public ThingDef def; public string label; public int need, have; }

        IEnumerable<Mat> Materials(RecipeDef r)
        {
            if (r.ingredients == null) yield break;
            foreach (IngredientCount ing in r.ingredients)
            {
                if (ing.IsFixedIngredient)
                {
                    ThingDef d = ing.FixedIngredient;
                    yield return new Mat { def = d, label = d.label, need = ing.CountRequiredOfFor(d, r), have = m.Map.resourceCounter.GetCount(d) };
                    continue;
                }
                List<ThingDef> any = ing.filter.AllowedThingDefs.ToList();
                yield return new Mat { def = any.FirstOrDefault(), label = ing.filter.Summary, need = Mathf.CeilToInt(ing.GetBaseCount()), have = any.Sum(d => m.Map.resourceCounter.GetCount(d)) };
            }
        }

        bool Short(RecipeDef r) { return Materials(r).Any(x => x.have < x.need); }

        static string ShortName(KnightClassDef c) { return c.label.ToUpperInvariant().Replace(" KNIGHT", ""); }

        /// <summary>Upper case; without the class in front when c is given.</summary>
        static string Name(RecipeDef r, KnightClassDef c)
        {
            string s = (Product(r)?.label ?? r.label).ToUpperInvariant();
            string pre = c == null ? null : ShortName(c) + " ";
            return pre != null && s.StartsWith(pre) ? s.Substring(pre.Length) : s;
        }

        static string Hours(float work)
        {
            int h = Mathf.Max(1, Mathf.RoundToInt(work / 2500f));
            return h == 1 ? "1 HOUR" : h + " HOURS";
        }

        // ------------------------------------------------------------ drawing helpers
        static readonly Dictionary<string, int> fitted = new Dictionary<string, int>();

        /// <summary>One heading line, made smaller until it fits.</summary>
        static void Fit(Rect r, string s, Color c, int size, int min = 10)
        {
            string key = size + "|" + (int)r.width + "|" + s;
            int n;
            if (!fitted.TryGetValue(key, out n))
            {
                n = size;
                while (n > min && CogUI.Width(s, n, true) > r.width) n--;
                fitted[key] = n;
            }
            CogUI.Label(r, s, c, n, true, TextAnchor.MiddleLeft);
        }

        /// <summary>The item picture without its empty border (ForgeIconData), as large as it fits.</summary>
        static void Icon(Rect box, ThingDef d, float dim = 1f)
        {
            Texture2D t = d?.uiIcon;
            if (t == null) return;
            Rect uv;
            if (!ForgeIconData.Uv.TryGetValue(d.defName, out uv)) uv = new Rect(0f, 0f, 1f, 1f);
            float w = uv.width * t.width, h = uv.height * t.height;
            if (w < 1f || h < 1f) return;
            float k = Mathf.Min(box.width / w, box.height / h);
            Rect r = new Rect(box.center.x - w * k / 2f, box.center.y - h * k / 2f, w * k, h * k);
            GUI.color = new Color(d.uiIconColor.r * dim, d.uiIconColor.g * dim, d.uiIconColor.b * dim, 1f);
            GUI.DrawTextureWithTexCoords(r, t, uv);
            GUI.color = Color.white;
        }

        static void Glass(Rect r) { CogUI.Fill(r, CogUI.GLASS); CogUI.Border(r, CogUI.G1, 1f); }

        /// <summary>Green scroll bar (drag or click); the mouse wheel works on the list itself.</summary>
        void ScrollBar(Rect r, ref Vector2 pos, float view, int id)
        {
            CogUI.Fill(r, CogUI.G1);
            float max = Mathf.Max(0f, view - r.height);
            if (Event.current.type != EventType.Layout) pos.y = Mathf.Clamp(pos.y, 0f, max);
            float h = Mathf.Max(24f, r.height * Mathf.Min(1f, r.height / Mathf.Max(1f, view)));
            Event e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && max > 0f && r.ExpandedBy(3f, 0f).Contains(e.mousePosition)) { dragging = id; e.Use(); }
            if (dragging == id && !Input.GetMouseButton(0)) dragging = 0;
            if (dragging == id && max > 0f) pos.y = max * Mathf.Clamp01((e.mousePosition.y - r.y - h / 2f) / Mathf.Max(1f, r.height - h));
            CogUI.Fill(new Rect(r.x, r.y + (max > 0f ? pos.y / max * (r.height - h) : 0f), r.width, max > 0f ? h : r.height), CogUI.G2);
        }

        // ------------------------------------------------------------ window
        public override void DoWindowContents(Rect inRect)
        {
            if (!m.Spawned) { Close(false); return; }
            Rect S = CogUI.MachineBack(inRect);
            GUI.BeginGroup(S);
            CogUI.Header(new Rect(0f, 0f, S.width, S.height), "FABRICATUM ++ MECHANICUM MANUFACTORUM // FORGE ORDERS", "OMNISSIAH.V1");
            Tabs();
            Cards();
            Pattern();
            Forge();
            Queue();
            GUI.EndGroup();
            CogUI.MachineFront(inRect);
            Rect f = CogUI.FrameOf(inRect);
            if (CogUI.Key(new Rect(f.xMax - 480f, inRect.height - 78f, 280f, 56f), "ADD TO QUEUE", true)) AddToQueue();
            if (CogUI.Key(new Rect(f.xMax - 190f, inRect.height - 78f, 170f, 56f), "CLOSE", false)) Close();
        }

        void Tabs()
        {
            float x = 30f;
            foreach (KnightClassDef c in classes)
            {
                Rect r = new Rect(x, 38f, 113f, 32f);
                if (CogUI.Button(r, ShortName(c), c == cls) && c != cls)
                {
                    cls = c;
                    cardScroll = Vector2.zero;
                    PickFirst();
                }
                if (!c.Unlocked && Mouse.IsOver(r)) TooltipHandler.TipRegion(r, "Needs research: " + c.research.LabelCap);
                x += 117f;
            }
            x = 30f;
            for (int i = 0; i < CatNames.Length; i++)
            {
                Cat k = (Cat)i;
                if (CogUI.Button(new Rect(x, 76f, 113f, 24f), CatNames[i] + "  " + Shown(cls, k).Count, k == cat) && k != cat) { cat = k; cardScroll = Vector2.zero; }
                x += 117f;
            }
        }

        void Cards()
        {
            List<RecipeDef> list = Shown(cls, cat);
            Rect o = new Rect(30f, 108f, 3 * CardW + 2 * Gap, 4 * CardH + 3 * Gap);
            float view = Mathf.Max(o.height, Mathf.CeilToInt(list.Count / 3f) * (CardH + Gap) - Gap);
            if (list.Count == 0) CogUI.Label(o, "NOTHING IN THIS GROUP FOR THE " + ShortName(cls), CogUI.G2, 14, false, TextAnchor.MiddleCenter);
            Widgets.BeginScrollView(o, ref cardScroll, new Rect(0f, 0f, o.width, view), false);
            for (int i = 0; i < list.Count; i++)
            {
                Rect c = new Rect((i % 3) * (CardW + Gap), (i / 3) * (CardH + Gap), CardW, CardH);
                if (c.yMax < cardScroll.y || c.y > cardScroll.y + o.height) continue;
                Card(c, list[i]);
            }
            Widgets.EndScrollView();
            ScrollBar(new Rect(616f, 108f, 8f, o.height), ref cardScroll, view, 1);
        }

        void Card(Rect c, RecipeDef r)
        {
            int have, need;
            bool stc = STCLocked(r, out have, out need), can = Available(r), on = r == pick, over = Mouse.IsOver(c);
            CogUI.Fill(c, on ? CogUI.PANEL_SEL : CogUI.PANEL);
            CogUI.Border(c, on || over ? CogUI.G4 : CogUI.G2, on ? 2f : 1f);
            Rect g = new Rect(c.x + 6f, c.y + 6f, c.width - 12f, 74f);
            Glass(g);
            Icon(g.ContractedBy(9f, 5f), Product(r), can ? 1f : 0.38f);
            Fit(new Rect(c.x + 8f, c.y + 82f, c.width - 16f, 20f), Name(r, cls), can ? CogUI.G4 : CogUI.G2, 14);
            Rect s = new Rect(c.x + 8f, c.y + 102f, c.width - 16f, 18f);
            if (stc) CogUI.Label(s, "STC LOCKED  " + have + "/" + need + " FRAGMENTS", CogUI.RED, 12, false, TextAnchor.MiddleLeft, false, true);
            else if (!can) CogUI.Label(s, "NEEDS RESEARCH", CogUI.RED, 12, false, TextAnchor.MiddleLeft, false, true);
            else
            {
                bool poor = Short(r);
                CogUI.Label(s, poor ? "MISSING MATERIALS" : "CAN BE FORGED", poor ? Amber : CogUI.G2, 12, false, TextAnchor.MiddleLeft, false, true);
                if (m.billStack.Bills.Any(b => b.recipe == r)) CogUI.Label(s, "QUEUED", CogUI.G4, 12, false, TextAnchor.MiddleRight, false, true);
            }
            if (over) TooltipHandler.TipRegion(c, Product(r).LabelCap + "\n\n" + Product(r).description);
            if (Widgets.ButtonInvisible(c)) { pick = r; SoundDefOf.Tick_Tiny.PlayOneShotOnCamera(); }
        }

        void Pattern()
        {
            Rect P = new Rect(632f, 38f, 274f, 596f);
            CogUI.Panel(P, "PATTERN");
            if (pick == null) return;
            float x = P.x + 12f, w = P.width - 24f;
            ThingDef prod = Product(pick);
            Rect g = new Rect(P.x + 10f, 66f, P.width - 20f, 124f);
            Glass(g);
            Icon(g.ContractedBy(12f, 8f), prod, Available(pick) ? 1f : 0.5f);
            Widgets.InfoCardButton(g.xMax - 28f, g.y + 4f, prod);
            Fit(new Rect(x, 194f, w, 28f), Name(pick, null), CogUI.G4, 19, 11);
            Cat? k = Category(pick, cls);
            string kind = k == null ? "OTHER" : k == Cat.Arms ? "ARM WEAPON" : k == Cat.Parts ? "PART" : k == Cat.Carapace ? "CARAPACE" : "MODULE";
            CogUI.Label(new Rect(x, 222f, w, 18f), kind + (k == null ? "" : " // " + ShortName(cls)), CogUI.G2, 12, false, TextAnchor.MiddleLeft, false, true);
            // materials
            CogUI.Label(new Rect(x, 248f, w, 20f), "MATERIALS", CogUI.G3, 15, true);
            CogUI.Fill(new Rect(x, 269f, w, 1f), CogUI.G2);
            List<Mat> mats = Materials(pick).ToList();
            float step = Mathf.Min(37f, 188f / Mathf.Max(1, mats.Count)), ic = Mathf.Min(30f, step - 4f), my = 276f;
            foreach (Mat t in mats)
            {
                Rect b = new Rect(x, my, ic, ic);
                Glass(b);
                if (t.def != null) Widgets.ThingIcon(b.ContractedBy(2f), t.def);
                CogUI.Label(new Rect(x + 40f, my, w - 40f, 16f), t.need + " " + t.label.ToUpperInvariant(), CogUI.G4, 13, false, TextAnchor.MiddleLeft, false, true);
                bool ok = t.have >= t.need;
                if (step > 30f) CogUI.Label(new Rect(x + 40f, my + 16f, w - 40f, 16f), t.have + " IN STORAGE" + (ok ? "" : "  -  " + (t.need - t.have) + " SHORT"), ok ? CogUI.G2 : CogUI.RED, 12, false, TextAnchor.MiddleLeft);
                else CogUI.Label(new Rect(x + 40f, my, w - 40f, 16f), t.have.ToString(), ok ? CogUI.G2 : CogUI.RED, 12, false, TextAnchor.MiddleRight);
                my += step;
            }
            // forging
            CogUI.Label(new Rect(x, 466f, w, 20f), "FORGING", CogUI.G3, 15, true);
            CogUI.Fill(new Rect(x, 487f, w, 1f), CogUI.G2);
            SkillRequirement sk = pick.skillRequirements.NullOrEmpty() ? null : pick.skillRequirements[0];
            int have, need;
            bool stc = STCLocked(pick, out have, out need), research = !stc && !Available(pick);
            RecipeDef recipe = pick;
            bool skilled = m.Map.mapPawns.FreeColonists.Any(p => recipe.PawnSatisfiesSkillRequirements(p));
            Row(0, "SKILL", sk == null ? "NONE" : sk.skill.label.ToUpperInvariant() + " " + sk.minLevel, skilled ? CogUI.G4 : CogUI.RED);
            Row(1, "WORK", "ABOUT " + Hours(pick.workAmount), CogUI.G4);
            Row(2, "IN STOCK", m.Map.listerThings.ThingsOfDef(prod).Sum(t => t.stackCount).ToString(), CogUI.G4);
            Row(3, "PATTERN", stc ? "STC " + have + "/" + need : research ? "NEEDS RESEARCH" : "KNOWN", stc || research ? CogUI.RED : CogUI.G4);
            // amount
            if (CogUI.Button(new Rect(x, 574f, 78f, 24f), "COUNT", mode == BillRepeatModeDefOf.RepeatCount)) mode = BillRepeatModeDefOf.RepeatCount;
            Rect until = new Rect(x + 82f, 574f, 86f, 24f);
            if (CogUI.Button(until, "UNTIL STOCK", mode == BillRepeatModeDefOf.TargetCount)) mode = BillRepeatModeDefOf.TargetCount;
            TooltipHandler.TipRegion(until, "Forge until you have this many.");
            if (CogUI.Button(new Rect(x + 172f, 574f, 78f, 24f), "FOREVER", mode == BillRepeatModeDefOf.Forever)) mode = BillRepeatModeDefOf.Forever;
            if (mode == BillRepeatModeDefOf.Forever) CogUI.Label(new Rect(x, 602f, w, 26f), "NO LIMIT", CogUI.G2, 13, false, TextAnchor.MiddleLeft);
            else
            {
                CogUI.Label(new Rect(x, 602f, 90f, 26f), mode == BillRepeatModeDefOf.TargetCount ? "UNTIL" : "AMOUNT", CogUI.G2, 13, false, TextAnchor.MiddleLeft);
                if (CogUI.Button(new Rect(x + 100f, 602f, 30f, 26f), "-")) amount = Mathf.Max(1, amount - GenUI.CurrentAdjustmentMultiplier());
                Rect n = new Rect(x + 134f, 602f, 50f, 26f);
                CogUI.Fill(n, CogUI.INK);
                CogUI.Border(n, CogUI.G2, 1f);
                CogUI.Label(n, amount.ToString(), CogUI.G4, 18, true, TextAnchor.MiddleCenter);
                if (CogUI.Button(new Rect(x + 188f, 602f, 30f, 26f), "+")) amount = Mathf.Min(999, amount + GenUI.CurrentAdjustmentMultiplier());
            }

            void Row(int i, string a, string b, Color c)
            {
                CogUI.Label(new Rect(x, 493f + i * 19f, 100f, 18f), a, CogUI.G2, 13, false, TextAnchor.MiddleLeft);
                CogUI.Label(new Rect(x + 100f, 493f + i * 19f, w - 100f, 18f), b, c, 13, false, TextAnchor.MiddleLeft, false, true);
            }
        }

        void Forge()
        {
            Rect P = new Rect(916f, 38f, 260f, 232f);
            CogUI.Panel(P, "IN THE FORGE");
            float x = P.x + 12f, w = P.width - 24f;
            Rect g = new Rect(P.x + 10f, 66f, P.width - 20f, 96f);
            Glass(g);
            if (!m.Forging)
            {
                CompPowerTrader power = m.TryGetComp<CompPowerTrader>();
                bool off = power != null && !power.PowerOn;
                CogUI.Label(g, off ? "NO POWER" : "THE FORGE IS EMPTY", off ? CogUI.RED : CogUI.G2, 14, true, TextAnchor.MiddleCenter);
                CogUI.Label(new Rect(x, 168f, w, 60f), "MATERIALS ARE CARRIED IN, THEN STAY INSIDE UNTIL THE ITEM IS FINISHED.", CogUI.G2, 12, false, TextAnchor.UpperLeft, true);
                return;
            }
            RecipeDef r = m.ForgingRecipe;
            Icon(g.ContractedBy(10f, 7f), Product(r));
            Fit(new Rect(x, 164f, w, 24f), Name(r, null), CogUI.G4, 16);
            Rect bar = new Rect(x, 192f, w, 18f);
            CogUI.Fill(bar, CogUI.INK);
            CogUI.Fill(new Rect(bar.x + 2f, bar.y + 2f, (bar.width - 4f) * m.ForgeProgress, bar.height - 4f), CogUI.G2);
            CogUI.Border(bar, CogUI.G2, 1f);
            CogUI.Label(bar, m.ForgeProgress.ToStringPercent("F0") + "  -  " + Hours(m.ForgeLeft) + " LEFT", Color.white, 13, false, TextAnchor.MiddleCenter, false, true);
            Pawn worker = m.Map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.CurJobDef == ForgeDefs.Job && p.CurJob.targetA.Thing == m);
            CogUI.Label(new Rect(x, 213f, w, 18f), worker != null ? "WORKER: " + worker.LabelShort.ToUpperInvariant() : m.Paused ? "SUSPENDED" : "WAITING FOR A WORKER",
                worker != null ? CogUI.G2 : Amber, 12, false, TextAnchor.MiddleLeft);
            Rect c = new Rect(x, 236f, w, 26f);
            TooltipHandler.TipRegion(c, "All materials that were put in come back out; the progress is lost. The order stays in the queue.");
            if (CogUI.Button(c, "CANCEL FORGING")) { m.CancelForging(); SoundDefOf.Tick_Low.PlayOneShotOnCamera(); }
        }

        void Queue()
        {
            Rect P = new Rect(916f, 280f, 260f, 354f);
            CogUI.Panel(P, "QUEUE");
            List<Bill> bills = m.billStack.Bills;
            Rect o = new Rect(P.x + 10f, 306f, P.width - 20f, 298f);
            CogUI.Label(new Rect(P.x + 12f, 608f, 200f, 20f), bills.Count + " OF " + BillStack.MaxCount + " ORDERS", CogUI.G2, 12, false, TextAnchor.MiddleLeft);
            if (bills.Count == 0) { CogUI.Label(o, "NO ORDERS", CogUI.G2, 14, false, TextAnchor.MiddleCenter); return; }
            float view = bills.Count * 59f;
            bool bar = view > o.height;
            float rw = bar ? o.width - 12f : o.width;
            System.Action act = null;
            Widgets.BeginScrollView(o, ref queueScroll, new Rect(0f, 0f, o.width, Mathf.Max(view, o.height)), false);
            for (int i = 0; i < bills.Count; i++)
            {
                Rect r = new Rect(0f, i * 59f, rw, 54f);
                if (r.yMax < queueScroll.y || r.y > queueScroll.y + o.height) continue;
                System.Action a = QueueRow(r, bills[i], i, bills.Count);
                if (a != null) act = a;
            }
            Widgets.EndScrollView();
            if (bar) ScrollBar(new Rect(o.xMax - 8f, o.y, 8f, o.height), ref queueScroll, view, 2);
            else queueScroll.y = 0f;
            act?.Invoke();                                   // after the loop: it may change the list
        }

        System.Action QueueRow(Rect r, Bill b, int i, int n)
        {
            System.Action act = null;
            Bill_Production p = b as Bill_Production;
            bool now = m.ForgingBill == b;
            Rect name = new Rect(r.x, r.y, r.width, 26f);
            bool over = Mouse.IsOver(name);
            CogUI.Fill(r, CogUI.PANEL);
            CogUI.Border(r, now || over ? CogUI.G4 : CogUI.G2, 1f);
            Color c = b.suspended ? Amber : now ? CogUI.G4 : CogUI.G3;
            CogUI.Label(new Rect(r.x + 8f, r.y + 5f, 24f, 20f), (i + 1).ToString(), CogUI.G2, 16, true);
            bool renamed = p != null && p.RenamableLabel != p.BaseLabel;
            Fit(new Rect(r.x + 28f, r.y + 4f, r.width - 34f, 20f), renamed ? p.RenamableLabel.ToUpperInvariant() : Name(b.recipe, null), c, 14);
            string info;
            if (b.suspended) info = "SUSPENDED";
            else if (p == null) info = "";
            else if (p.repeatMode == BillRepeatModeDefOf.Forever) info = "FOREVER";
            else if (p.repeatMode == BillRepeatModeDefOf.TargetCount) info = "STOCK " + p.recipe.WorkerCounter.CountProducts(p) + "/" + p.targetCount;
            else info = p.repeatCount <= 0 ? "DONE" : p.repeatCount + " LEFT";
            if (now && !b.suspended) info = "FORGING, " + info;
            float bx = r.xMax - 92f, by = r.y + 28f;
            CogUI.Label(new Rect(r.x + 8f, by, bx - r.x - 10f, 20f), info, b.suspended ? Amber : CogUI.G2, 11, false, TextAnchor.MiddleLeft);
            TooltipHandler.TipRegion(name, b.LabelCap + "\n\nClick for details (worker, skill, storage, amount).");
            if (p != null && Widgets.ButtonInvisible(name)) act = () => Find.WindowStack.Add(new Dialog_BillConfig(p, m.Position));
            if (Small(new Rect(bx, by, 20f, 20f), "▲", "Move up", i > 0)) act = () => m.billStack.Reorder(b, -1);
            if (Small(new Rect(bx + 22f, by, 20f, 20f), "▼", "Move down", i < n - 1)) act = () => m.billStack.Reorder(b, 1);
            if (Small(new Rect(bx + 44f, by, 20f, 20f), b.suspended ? ">" : "II", b.suspended ? "Resume" : "Suspend", true)) act = () => b.suspended = !b.suspended;
            if (Small(new Rect(bx + 66f, by, 20f, 20f), "X", "Remove this order." + (now ? " What is already in the forge is still finished; use Cancel forging to get it back out." : ""), true, true))
                act = () => m.billStack.Delete(b);
            return act;
        }

        static bool Small(Rect r, string s, string tip, bool on, bool red = false)
        {
            bool over = on && Mouse.IsOver(r);
            CogUI.Fill(r, CogUI.INK);
            CogUI.Border(r, over ? CogUI.G4 : on ? CogUI.G2 : CogUI.G1, 1f);
            CogUI.Label(r, s, !on ? CogUI.G1 : over ? CogUI.G4 : red ? CogUI.RED : CogUI.G3, 12, false, TextAnchor.MiddleCenter, false, true);
            if (!on) return false;
            TooltipHandler.TipRegion(r, tip);
            if (!Widgets.ButtonInvisible(r)) return false;
            SoundDefOf.Tick_Low.PlayOneShotOnCamera();
            return true;
        }

        void AddToQueue()
        {
            if (pick == null) return;
            RecipeDef r = pick;
            int have, need;
            string no = STCLocked(r, out have, out need) ? "This pattern is lost: " + (need - have) + " more STC fragment(s) must be studied first."
                : !Available(r) ? "This pattern has not been researched yet."
                : m.billStack.Count >= BillStack.MaxCount ? "The queue is full (" + BillStack.MaxCount + " orders)." : null;
            if (no != null) { Messages.Message(no, MessageTypeDefOf.RejectInput, false); return; }
            if (!m.Map.mapPawns.FreeColonists.Any(p => r.PawnSatisfiesSkillRequirements(p))) Bill.CreateNoPawnsWithSkillDialog(r);
            Bill bill = r.MakeNewBill();
            if (bill is Bill_Production bp)
            {
                bp.repeatMode = mode;
                if (mode == BillRepeatModeDefOf.RepeatCount) bp.repeatCount = amount;
                if (mode == BillRepeatModeDefOf.TargetCount) bp.targetCount = amount;
            }
            m.billStack.AddBill(bill);
            amount = 1;
            queueScroll.y = Mathf.Max(0f, m.billStack.Count * 59f - 298f);
            SoundDefOf.Tick_High.PlayOneShotOnCamera();
        }
    }
}
