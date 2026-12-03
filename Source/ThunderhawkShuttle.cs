using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LIK
{
    /// <summary>
    /// The Thunderhawk as a SHUTTLE (user 2026-11-29: "should also work similar to shuttles with them being able to travel to space and to other
    /// world tiles"). A real Odyssey player shuttle: loading, chemfuel, world targeting, caravans and orbit are the game's own (CompShuttle,
    /// CompLaunchable, CompTransporter, CompRefuelable). Assembled on a landing pad, which it can also land on again; with our own take-off and
    /// landing. While it recovers Knights it stays spawned on its pad but is hidden and cannot be used.
    /// </summary>
    public class Building_ThunderhawkCraft : Building_PassengerShuttle
    {
        public const float GroundZ = 2.3f, PadZ = 5.19f;          // picture centre above the footprint centre: on the ground / on a pad's deck

        public Building_LandingPad Pad { get { return Spawned ? PadUtil.PadAt(Position, Map) : null; } }
        public bool Away { get { return Pad?.Away ?? false; } }

        // ---- paint (CraftPaint.cs); null = the standard colours
        public PaintChoice paint;
        public int paintVersion;
        public bool Storm { get { return IsStorm(def); } }
        public PaintChoice Paint { get { return paint ?? CraftPaint.Defaults(Storm); } }
        public void SetPaint(PaintChoice p) { paint = p; paintVersion++; }

        public override void ExposeData()
        {
            base.ExposeData();
            bool has = paint != null;
            Scribe_Values.Look(ref has, "likPainted", false);
            if (!has) { if (Scribe.mode == LoadSaveMode.LoadingVars) paint = null; return; }
            if (paint == null) paint = CraftPaint.Defaults(Storm);
            Scribe_Values.Look(ref paint.one, "likPaintOne", paint.one);
            Scribe_Values.Look(ref paint.two, "likPaintTwo", paint.two);
            Scribe_Collections.Look(ref paint.stickers, "likStickers", LookMode.Deep);
            if (paint.stickers == null) paint.stickers = new System.Collections.Generic.List<KnightSticker>();
        }

        public static bool IsStorm(ThingDef d) { return d != null && d.defName.StartsWith("LIK_Stormbird"); }

        public static Vector3 PicturePos(IntVec3 cell, Map map, ThingDef def)
        {
            Vector3 c = GenThing.TrueCenter(cell, Rot4.North, def.size, 0f);
            if (IsStorm(def)) return c + (PadUtil.PadAt(cell, map) != null ? StormbirdGfx.OnPad : StormbirdGfx.OnGround);
            return c + new Vector3(0f, 0f, PadUtil.PadAt(cell, map) != null ? PadZ : GroundZ);
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            if (!Spawned || Away) return;
            bool storm = IsStorm(def);
            float size = storm ? StormbirdGfx.Size : 21.5f;
            ThunderhawkGfx.Quad(CraftPaint.Mat(this, storm, CraftPaint.Parked), PicturePos(Position, Map, def), AltitudeLayer.PawnState.AltitudeFor(), size, size, Quaternion.identity);
        }

        public override IEnumerable<FloatMenuOption> GetFloatMenuOptions(Pawn selPawn)
        {
            return Away ? Enumerable.Empty<FloatMenuOption>() : base.GetFloatMenuOptions(selPawn);      // nobody boards a craft that is in the air
        }

        public override IEnumerable<FloatMenuOption> GetMultiSelectFloatMenuOptions(IEnumerable<Pawn> selPawns)
        {
            return Away ? Enumerable.Empty<FloatMenuOption>() : base.GetMultiSelectFloatMenuOptions(selPawns);
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            Building_LandingPad pad = Pad;
            bool busy = pad != null && (pad.Away || ThunderhawkUtil.OrderOf(pad) != null);
            if (!busy) foreach (Gizmo g in base.GetGizmos()) yield return g;       // the shuttle's own buttons: load, launch, fuel, rename
            if (pad != null) foreach (Gizmo g in pad.CraftGizmos()) yield return g;
            if (!Away && Faction == Faction.OfPlayer) yield return CraftPaint.Button(this);
        }

        public override string GetInspectString()
        {
            if (Away) return "In the air";
            string s = base.GetInspectString();
            Building_LandingPad pad = Pad;
            if (pad == null) return s;
            string why = pad.NotReady ?? pad.NoPilot, st = "Knight recovery: " + (why == null ? "ready" : "not ready, " + why);
            return s.NullOrEmpty() ? st : s + "\n" + st;
        }
    }

    /// <summary>The shuttle's contents tab; closed while the craft is in the air, so its pilot cannot step out.</summary>
    public class ITab_CraftContents : ITab_ContentsTransporter
    {
        public override bool IsVisible { get { return !(SelThing is Building_ThunderhawkCraft c && c.Away) && base.IsVisible; } }
    }

    public static class PadUtil
    {
        /// <summary>One of our craft (Thunderhawk, Stormbird).</summary>
        public static bool IsCraft(ThingDef d) { return PadCraft.Of(d) != null; }

        /// <summary>The landing pad standing squarely at this cell.</summary>
        public static Building_LandingPad PadAt(IntVec3 c, Map map)
        {
            if (map == null || !c.InBounds(map)) return null;
            foreach (Thing t in c.GetThingList(map))
                if (t is Building_LandingPad p && p.Position == c) return p;
            return null;
        }

        /// <summary>Our craft's landing rule: open ground (trees are crushed), or squarely on an empty landing pad. Null = it can land.</summary>
        public static string LandingProblem(IntVec3 cell, Map map, ThingDef def, Rot4 rot)
        {
            if (rot != Rot4.North) return "It always lands facing west";
            Building_LandingPad pad = PadAt(cell, map);
            if (pad != null && pad.CraftThing != null) return "The landing pad is taken";
            foreach (IntVec3 c in GenAdj.OccupiedRect(cell, rot, def.size))
            {
                if (!c.InBounds(map)) return "Too close to the map edge";
                if (c.Fogged(map)) return "Unexplored";
                if (c.Roofed(map)) return "Must be under open sky";
                TerrainDef ter = c.GetTerrain(map);
                if (ter == null || ter.passability == Traversability.Impassable || !c.GetAffordances(map).Contains(TerrainAffordanceDefOf.Light)) return "The ground cannot carry it";
                foreach (Thing t in c.GetThingList(map))
                {
                    if (t == pad) continue;
                    if (t is Skyfaller || t is IActiveTransporter) return "Something is landing or taking off there";
                    if (t.def.category == ThingCategory.Building && !(t.def.building != null && t.def.building.isPowerConduit)) return t is Building_LandingPad ? "Line it up squarely with the landing pad" : "Blocked by " + t.LabelShort;
                }
            }
            return null;
        }
    }

    /// <summary>Vanilla refuses to land on any building and beside any tree: our craft uses its own rule.</summary>
    [HarmonyPatch(typeof(RoyalTitlePermitWorker_CallShuttle), nameof(RoyalTitlePermitWorker_CallShuttle.ShuttleCanLandHere))]
    public static class Patch_ThunderhawkLanding
    {
        static void Postfix(LocalTargetInfo target, Map map, ThingDef shuttleDef, Rot4? rot, ref AcceptanceReport __result)
        {
            if (!PadUtil.IsCraft(shuttleDef) || map == null || !target.IsValid) return;
            string no = PadUtil.LandingProblem(target.Cell, map, shuttleDef, rot ?? Rot4.North);
            __result = no == null ? AcceptanceReport.WasAccepted : new AcceptanceReport(no);
        }
    }

    /// <summary>Take-off to the world map.</summary>
    public class ThunderhawkLeaving : PassengerShuttleLeaving
    {
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            Vector3 home = Building_ThunderhawkCraft.PicturePos(Position, Map, def);
            KnightThunderhawk.Pose p = KnightThunderhawk.TakeoffFrom(home, Mathf.Min(ageTicks, KnightThunderhawk.TakeoffEnd));
            p.pos.x -= KnightThunderhawk.ShuttleOut(Map, home.x, ageTicks);
            ShipCover.Add(Map, p.pos, true, Building_ThunderhawkCraft.IsStorm(def));
            KnightThunderhawk.DrawShip(p, ageTicks, true, null, Building_ThunderhawkCraft.IsStorm(def), Map, Contents?.GetShuttle() as Building_ThunderhawkCraft);
        }
    }

    /// <summary>Landing from the world map.</summary>
    public class ThunderhawkIncoming : PassengerShuttleIncoming
    {
        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            float t = KnightThunderhawk.ReturnEnd - ticksToImpact;
            Vector3 home = Building_ThunderhawkCraft.PicturePos(Position, Map, def);
            KnightThunderhawk.Pose p = KnightThunderhawk.ReturnTo(home, Mathf.Max(0f, t));
            p.pos.x += KnightThunderhawk.ShuttleIn(Map, home.x, t);
            ShipCover.Add(Map, p.pos, true, Building_ThunderhawkCraft.IsStorm(def));
            KnightThunderhawk.DrawShip(p, (int)t + 1000, true, null, Building_ThunderhawkCraft.IsStorm(def), Map, Shuttle as Building_ThunderhawkCraft);
        }
    }
}
