using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.Sound;

namespace LIK
{
    /// <summary>
    /// THROWN BY A KNIGHT'S LANDING (user 2026-11-29: "pawns within the crater or nearby to be tossed away if they weren't squished"; "make sure
    /// they increase with knight size drops"). Everyone near an orbital drop who is not under the Knight is flung outward, tumbling: far and high in
    /// the crater, less with distance. Reach, distance, height and the landing all grow with the Knight's footprint (4 Armiger ... 8 Acastus).
    /// Heavy creatures fly less, walls stop the flight and hurt, the dead are thrown as corpses. Vehicles and Knights stay put.
    /// </summary>
    public static class DropToss
    {
        /// <summary>1 for a Questoris (6x6): Armiger 0.67, Dominus / Cerastus 1.17, Acastus 1.33.</summary>
        public static float SizeFactor(int size) { return size / 6f; }
        public static float Reach(int size) { return 11f * Mathf.Pow(SizeFactor(size), 1.2f); }

        public class Victim { public Pawn pawn; public IntVec3 from; public Vector3 vec; public Corpse corpse; }

        /// <summary>Before the blow: who will be thrown (not those under the Knight).</summary>
        public static List<Victim> Collect(Map map, VehiclePawn knight, CellRect under, int size)
        {
            float reach = Reach(size);
            Vector3 c = under.CenterVector3;
            var l = new List<Victim>();
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned)
                if (p != knight && !(p is VehiclePawn) && !p.Dead && !under.Contains(p.Position) && (p.Position.ToVector3Shifted() - c).MagnitudeHorizontal() <= reach)
                    l.Add(new Victim { pawn = p, from = p.Position, vec = p.DrawPos });
            return l;
        }

        /// <summary>After the blow, before the crater is cleared: the dead are taken off the ground so the crater does not destroy them.</summary>
        public static void TakeCorpses(List<Victim> l)
        {
            foreach (Victim v in l)
            {
                Corpse k = v.pawn.Dead ? v.pawn.Corpse : null;
                if (k == null || k.Destroyed || !k.Spawned) continue;
                v.corpse = k;
                k.DeSpawn();
            }
        }

        public static void Throw(List<Victim> l, Map map, CellRect under, int size)
        {
            float reach = Reach(size), k = SizeFactor(size);
            Vector3 c = under.CenterVector3;
            foreach (Victim v in l)
            {
                try { ThrowOne(v, map, under, c, reach, k); }
                catch (System.Exception e)
                {
                    Log.Warning("[LIK] drop toss: " + v.pawn?.LabelShort + ": " + e.Message);
                    if (v.corpse != null && !v.corpse.Destroyed && !v.corpse.Spawned && v.corpse.ParentHolder == null) GenSpawn.Spawn(v.corpse, v.from, map);
                }
            }
        }

        static void ThrowOne(Victim v, Map map, CellRect under, Vector3 c, float reach, float k)
        {
            Pawn p = v.pawn;
            bool dead = v.corpse != null;
            if (!dead && (p.Dead || p.Destroyed || !p.Spawned)) return;
            Vector3 d = v.from.ToVector3Shifted() - c; d.y = 0f;
            float dist = d.magnitude;
            if (dist < 0.1f) d = Vector3.back; else d /= dist;
            d = Quaternion.AngleAxis(Rand.Range(-7f, 7f), Vector3.up) * d;
            float f = Mathf.Clamp01(1f - dist / reach);
            float mass = 1f / Mathf.Pow(Mathf.Max(0.6f, p.BodySize), 0.7f);
            float want = (2f + 8.5f * f) * k * Mathf.Clamp(mass, 0f, 1.25f) * Rand.Range(0.85f, 1.15f);
            float height = (0.6f + 3.4f * f) * k * Mathf.Clamp(mass, 0.25f, 1.2f);

            // straight out, until something solid is in the way
            IntVec3 land = v.from; bool wall = false;
            for (float s = 0.5f; s <= want; s += 0.5f)
            {
                IntVec3 x = (v.from.ToVector3Shifted() + d * s).ToIntVec3();
                if (x == land) continue;
                if (!x.InBounds(map)) break;
                if (under.Contains(x)) continue;
                if (!x.WalkableBy(map, p) && !x.Standable(map)) { wall = x.GetEdifice(map) != null; break; }
                if (x.Standable(map)) land = x;
            }
            float flown = land.DistanceTo(v.from);
            float hurt = (3f + 11f * f) * k + (wall ? 20f * k * Mathf.Clamp01(1f - flown / Mathf.Max(1f, want)) : 0f);

            if (dead)
            {
                if (flown < 1.5f || p.BodySize > 8f) { GenSpawn.Spawn(v.corpse, Free(land, under, map), map); return; }
                var t = (TossedCorpse)ThingMaker.MakeThing(TossDefOf.LIK_TossedCorpse);
                t.Load(v.corpse, v.vec, land, height);
                GenSpawn.Spawn(t, land, map);
                return;
            }
            if (flown < 1.5f || p.BodySize > 8f || p.jobs == null) { PawnTossFlyer.Land(p, hurt); return; }
            var fl = (PawnTossFlyer)PawnFlyer.MakeFlyer(TossDefOf.LIK_PawnTossFlyer, p, land, null, SoundDefOf.Pawn_Melee_Punch_HitPawn);
            if (fl == null) { PawnTossFlyer.Land(p, hurt); return; }
            fl.arc = height; fl.hurt = hurt; fl.spin = (Rand.Bool ? 1f : -1f) * Rand.Range(300f, 620f);
            GenSpawn.Spawn(fl, land, map);
        }

        static IntVec3 Free(IntVec3 c, CellRect under, Map map)
        {
            if (!under.Contains(c) && c.InBounds(map)) return c;
            return CellFinder.TryFindRandomCellNear(c, map, 8, x => x.Standable(map) && !under.Contains(x), out IntVec3 r) ? r : c;
        }

        /// <summary>The pawn as a picture that can be turned (the game draws a standing pawn upright only).</summary>
        public static bool DrawTumbling(Pawn p, Vector3 at, float alt, float angle, ref Material mat)
        {
            try
            {
                GraphicData gd = p.RaceProps != null && !p.RaceProps.Humanlike ? p.ageTracker?.CurKindLifeStage?.bodyGraphicData : null;      // people have no life-stage picture (the game logs an error)
                Vector2 ds = gd != null ? gd.drawSize : new Vector2(1.5f, 1.5f);
                float zoom = 1f / Mathf.Max(1f, Mathf.Max(ds.x, ds.y) / 1.6f);
                RenderTexture rt = PortraitsCache.Get(p, new Vector2(128f, 128f), Rot4.South, default(Vector3), zoom, true, false);
                if (rt == null) return false;
                if (mat == null) mat = new Material(ShaderDatabase.Transparent);
                mat.mainTexture = rt;
                float size = 2f / zoom;
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(new Vector3(at.x, alt, at.z), Quaternion.AngleAxis(angle, Vector3.up), new Vector3(size, 1f, size)), mat, 0);
                return true;
            }
            catch (System.Exception e) { Log.WarningOnce("[LIK] drop toss: could not draw a thrown pawn: " + e.Message, 0x70551); return false; }
        }

        public static void Shadow(Vector3 at, float height)
        {
            if (OrbitalDropDraw.Shadow == null) return;
            float s = Mathf.Lerp(1f, 0.55f, height / 5f);
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(new Vector3(at.x, AltitudeLayer.Shadows.AltitudeFor(), at.z - 0.2f), Quaternion.identity, new Vector3(s, 1f, s * 0.6f)), OrbitalDropDraw.Shadow, 0);
        }
    }

    [DefOf]
    public static class TossDefOf
    {
        public static ThingDef LIK_PawnTossFlyer;
        public static ThingDef LIK_TossedCorpse;
        static TossDefOf() { DefOfHelper.EnsureInitializedInCtor(typeof(TossDefOf)); }
    }

    /// <summary>A living pawn in the air (the game's own pawn flyer: keeps its orders and squad), tumbling; hurt and stunned when it lands.</summary>
    public class PawnTossFlyer : PawnFlyer
    {
        public float arc = 2f, hurt = 6f, spin = 400f;
        Material mat;

        public override void DynamicDrawPhaseAt(DrawPhase phase, Vector3 drawLoc, bool flip = false)
        {
            if (phase != DrawPhase.Draw) return;
            Pawn p = FlyingPawn;
            if (p == null) return;
            float u = Mathf.Clamp01(ticksFlying / (float)Mathf.Max(1, ticksFlightTime)), h = 4f * arc * u * (1f - u);
            Vector3 g = Vector3.Lerp(startVec, DestinationPos, u);
            DropToss.Shadow(g, h);
            DropToss.DrawTumbling(p, g + new Vector3(0f, 0f, h), AltitudeLayer.Skyfaller.AltitudeFor(), spin * ticksFlying / 60f, ref mat);
        }

        protected override void RespawnPawn()
        {
            Pawn p = FlyingPawn;
            float dmg = hurt;
            base.RespawnPawn();
            if (p != null && p.Spawned) Land(p, dmg);
        }

        public static void Land(Pawn p, float dmg)
        {
            if (p == null || p.Dead || !p.Spawned) return;
            FleckMaker.ThrowDustPuff(p.DrawPos, p.Map, 1.3f);
            p.TakeDamage(new DamageInfo(DamageDefOf.Blunt, Mathf.Max(1f, dmg * Rand.Range(0.8f, 1.2f)), 0.2f));
            if (!p.Dead && p.Spawned && p.stances?.stunner != null) p.stances.stunner.StunFor(Rand.Range(90, 200), null, false);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref arc, "arc", 2f);
            Scribe_Values.Look(ref hurt, "hurt", 6f);
            Scribe_Values.Look(ref spin, "spin", 400f);
        }
    }

    /// <summary>A body thrown by the impact.</summary>
    public class TossedCorpse : Thing, IThingHolder
    {
        ThingOwner<Thing> inner;
        ThingOwner<Thing> Inner { get { return inner ?? (inner = new ThingOwner<Thing>(this, true, LookMode.Deep)); } }
        public ThingOwner GetDirectlyHeldThings() { return Inner; }
        public void GetChildHolders(List<IThingHolder> outChildren) { ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings()); }
        Vector3 start; IntVec3 land; float arc = 2f, spin = 400f; int age, time = 30;
        Material mat;

        public void Load(Corpse c, Vector3 from, IntVec3 to, float height)
        {
            Inner.TryAdd(c);
            start = from; land = to; arc = height;
            spin = (Rand.Bool ? 1f : -1f) * Rand.Range(300f, 620f);
            time = Mathf.Max(24, Mathf.RoundToInt((0.38f + 0.055f * (to.ToVector3Shifted() - from).MagnitudeHorizontal()) * 60f));
        }

        protected override void Tick()
        {
            base.Tick();
            if (Spawned && ++age >= time) Drop();
        }

        void Drop()
        {
            Map map = Map; IntVec3 c = Position;
            Thing t = Inner.Count > 0 ? Inner[0] : null;
            if (t != null)
            {
                Inner.Remove(t);
                GenPlace.TryPlaceThing(t, c, map, ThingPlaceMode.Near);
                FleckMaker.ThrowDustPuff(c, map, 1.3f);
                Pawn p = (t as Corpse)?.InnerPawn;
                if (p?.RaceProps?.BloodDef != null) FilthMaker.TryMakeFilth(c, map, p.RaceProps.BloodDef, p.LabelIndefinite());
            }
            if (!Destroyed) Destroy();
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (Spawned && Inner.Count > 0) { Thing t = Inner[0]; Inner.Remove(t); GenPlace.TryPlaceThing(t, Position, Map, ThingPlaceMode.Near); }
            base.Destroy(mode);
        }

        protected override void DrawAt(Vector3 drawLoc, bool flip = false)
        {
            Pawn p = Inner.Count > 0 ? (Inner[0] as Corpse)?.InnerPawn : null;
            if (p == null) return;
            float u = Mathf.Clamp01(age / (float)time), h = 4f * arc * u * (1f - u);
            Vector3 g = Vector3.Lerp(start, land.ToVector3Shifted(), u);
            DropToss.Shadow(g, h);
            DropToss.DrawTumbling(p, g + new Vector3(0f, 0f, h), AltitudeLayer.Skyfaller.AltitudeFor(), spin * age / 60f, ref mat);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Deep.Look(ref inner, "inner", this);
            Scribe_Values.Look(ref start, "start");
            Scribe_Values.Look(ref land, "land");
            Scribe_Values.Look(ref arc, "arc", 2f);
            Scribe_Values.Look(ref spin, "spin", 400f);
            Scribe_Values.Look(ref age, "tossAge", 0);
            Scribe_Values.Look(ref time, "tossTime", 30);
        }
    }
}
