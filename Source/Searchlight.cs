using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.AI;

namespace LIK
{
    /// <summary>
    /// SEARCHLIGHT (module). User 2026-11-30: "wanna make the spotlight look better visually" (preview A approved), "have it sweep across only when in
    /// combat and any pawn caught in the beam gets a small percentage to aim per any pawn that has them in sights and needs a bit longer distance".
    ///  - dark: a shaft from a lamp on the carapace to an oval spot on the ground; straight ahead when idle, sweeping over the enemies in combat
    ///  - everybody shooting at a pawn inside the spot (friend or foe) hits it AimBonus more often
    ///  - the spot is a small moving glower (LIK_SearchlightSpot, not saved), so the ground is really lit
    /// </summary>
    [StaticConstructorOnStartup]
    public static class Searchlight
    {
        public const float Reach = 18f, MinReach = 8f, MaxReach = 22f;           // cells from the Knight to the spot (the old glow: 8)
        public const float SpotX = 3.9f, SpotZ = 2.6f;                            // half axes of the oval
        public const float AimBonus = 0.08f;
        public const float SweepAngle = 28f, SweepTicks = 340f, FightRange = 55f, TurnPerTick = 0.9f, ReachPerTick = 0.06f;

        static readonly Material[] Shaft = { Mat("searchlight_shaft0"), Mat("searchlight_shaft1") };
        static readonly Material Pool = Mat("searchlight_pool"), Lamp = Mat("searchlight_lamp");
        static readonly MaterialPropertyBlock mpb = new MaterialPropertyBlock();
        static Material Mat(string n) { return MaterialPool.MatFrom("Things/Knights/Effects/" + n, ShaderDatabase.MoteGlow); }

        /// <summary>Where the lamp sits, as a share of the body picture (x right, y up), per class: north, east, south (west = east mirrored).</summary>
        static readonly Dictionary<string, Vector2[]> lamps = new Dictionary<string, Vector2[]>
        {
            { "Armiger", new[] { new Vector2(0.10f, 0.28f), new Vector2(0.12f, 0.28f), new Vector2(-0.10f, 0.28f) } },
            { "Questoris", new[] { new Vector2(0.10f, 0.25f), new Vector2(0.16f, 0.24f), new Vector2(-0.10f, 0.20f) } },
            { "Destrier", new[] { new Vector2(0.10f, 0.25f), new Vector2(0.14f, 0.26f), new Vector2(-0.10f, 0.22f) } },   // 2026-12-03: estimate, like the Questoris
            { "Cerastus", new[] { new Vector2(0.10f, 0.35f), new Vector2(0.12f, 0.36f), new Vector2(-0.10f, 0.34f) } },
            { "Dominus", new[] { new Vector2(0.10f, 0.23f), new Vector2(0.14f, 0.28f), new Vector2(-0.11f, 0.20f) } },
            { "Acastus", new[] { new Vector2(0.12f, 0.27f), new Vector2(0.17f, 0.26f), new Vector2(-0.12f, 0.24f) } },
        };

        public static Vector3 LampPos(VehiclePawn v)
        {
            KnightClassDef c = KnightLoadout.ClassFor(v.VehicleDef);
            Vector2[] l = null;
            if (c != null) foreach (KeyValuePair<string, Vector2[]> kv in lamps) if (c.defName.EndsWith(kv.Key)) l = kv.Value;
            if (l == null) return v.DrawPos;
            Rot4 r = v.Rotation;
            Vector2 p = r == Rot4.North ? l[0] : r == Rot4.South ? l[2] : l[1];
            if (r == Rot4.West) p.x = -p.x;
            return v.DrawPos + new Vector3(p.x, 0f, p.y) * c.drawCells;
        }

        public class Beam
        {
            public VehiclePawn v;
            public Thing glow;
            public float angle, reach = Reach;         // now
            public float aim, aimReach = Reach;        // middle of the sweep
            public bool fighting;
            public float sweepT;

            public Vector3 Spot { get { return v.DrawPos + Vector3.forward.RotatedBy(angle) * reach; } }

            public bool Lights(Vector3 p)
            {
                Vector3 d = p - Spot;
                return d.x * d.x / (SpotX * SpotX) + d.z * d.z / (SpotZ * SpotZ) <= 1f;
            }

            /// <summary>Is there a fight, and where? (every 30 ticks)</summary>
            public void Look()
            {
                float face = IonShield.FacingAngle(v);
                Vector3 sum = Vector3.zero;
                float near = 999f;
                if (v.Faction != null && (v.Drafted || v.Faction != Faction.OfPlayer))
                    foreach (IAttackTarget t in v.Map.attackTargetsCache.TargetsHostileToFaction(v.Faction))
                    {
                        Thing th = t.Thing;
                        if (th == null || !th.Spawned || t.ThreatDisabled(null) || th is Pawn p && (p.Downed || p.Dead)) continue;
                        Vector3 d = (th.DrawPos - v.DrawPos).Yto0();
                        float dist = d.magnitude;
                        if (dist < 0.5f || dist > FightRange || th.Position.Fogged(v.Map)) continue;
                        sum += d / (dist * dist);
                        near = Mathf.Min(near, dist);
                    }
                fighting = near < 900f;
                aim = face;
                aimReach = Reach;
                if (!fighting) return;
                float dir = sum.sqrMagnitude > 1e-6f ? sum.AngleFlat() : face;
                aim = face + Mathf.Clamp(Mathf.DeltaAngle(face, dir), -75f, 75f);       // the yoke does not turn further
                aimReach = Mathf.Clamp(near + 1f, MinReach, MaxReach);
            }

            public void Tick()
            {
                float want = aim, wantReach = aimReach;
                if (fighting)
                {
                    sweepT += 1f;
                    want += SweepAngle * Mathf.Sin(sweepT / SweepTicks * 2f * Mathf.PI);
                    wantReach += 1.2f * Mathf.Sin(sweepT / SweepTicks * 4f * Mathf.PI);
                }
                else sweepT = 0f;
                angle += Mathf.Clamp(Mathf.DeltaAngle(angle, want), -TurnPerTick, TurnPerTick);
                Map map = v.Map;                                                          // the spot stays on the map
                for (int i = 0; i < 20 && wantReach > 3f && !(v.DrawPos + Vector3.forward.RotatedBy(angle) * wantReach).InBounds(map); i++) wantReach -= 1f;
                reach += Mathf.Clamp(wantReach - reach, reach > wantReach + 2f ? -0.5f : -ReachPerTick, ReachPerTick);
            }
        }

        public static void Draw(Beam b)
        {
            VehiclePawn v = b.v;
            Vector3 lamp = LampPos(v), spot = b.Spot;
            float y = AltitudeLayer.VisEffects.AltitudeFor();
            lamp.y = spot.y = y;
            float t = Time.realtimeSinceStartup, flick = 0.96f + 0.04f * Mathf.PerlinNoise(t * 6f, v.thingIDNumber * 0.37f);
            // oval on the ground
            Put(Pool, spot, 0f, SpotX * 2f / 0.80f, SpotZ * 2f / 0.80f, 0.85f * flick);
            // the shaft: two dust pictures fading against each other
            Vector3 d = spot - lamp;
            float len = d.magnitude;
            if (len > 1f)
            {
                float ang = d.AngleFlat(), width = SpotX * 2f * Mathf.Lerp(0.72f, 1f, Mathf.Abs(d.z) / len), mix = 0.5f + 0.5f * Mathf.Sin(t * 0.9f);
                Put(Shaft[0], lamp + d * 0.5f, ang, width, len, (0.35f + 0.65f * mix) * 0.8f * flick);
                Put(Shaft[1], lamp + d * 0.5f, ang, width, len, (1f - 0.65f * mix) * 0.8f * flick);
            }
            // the lamp itself (facing away from the camera: hardly visible)
            float seen = v.Rotation == Rot4.North ? 0.35f : 1f;
            Put(Lamp, lamp, 0f, 2.6f, 2.6f, seen * flick);
        }

        static void Put(Material m, Vector3 pos, float ang, float w, float h, float a)
        {
            mpb.SetColor(ShaderPropertyIDs.Color, new Color(a, a, a, a));      // glow shader adds light: fade the colour too
            Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(pos, Quaternion.AngleAxis(ang, Vector3.up), new Vector3(w, 1f, h)), m, 0, null, 0, mpb);
        }

        /// <summary>Is this pawn in the light of any searchlight?</summary>
        public static bool Caught(Thing t)
        {
            if (!(t is Pawn) || !t.Spawned) return false;
            MapComponent_KnightModules m = t.Map.GetComponent<MapComponent_KnightModules>();
            if (m == null || m.beams.Count == 0) return false;
            foreach (Beam b in m.beams.Values) if (b.v != t && b.v.Spawned && b.Lights(t.DrawPos)) return true;
            return false;
        }
    }

    /// <summary>Shooters see a pawn in the searchlight better (friend and foe alike).</summary>
    [HarmonyPatch(typeof(ShotReport), nameof(ShotReport.HitReportFor))]
    public static class Patch_SearchlightAim
    {
        static readonly AccessTools.StructFieldRef<ShotReport, float> Offset = AccessTools.StructFieldRefAccess<ShotReport, float>("offsetFromDarkness");

        static void Postfix(LocalTargetInfo target, ref ShotReport __result)
        {
            if (target.HasThing && Searchlight.Caught(target.Thing)) Offset(ref __result) += Searchlight.AimBonus;
        }
    }

    [HarmonyPatch(typeof(TurretShotReport), nameof(TurretShotReport.HitReportFor))]
    public static class Patch_SearchlightTurretAim
    {
        static readonly AccessTools.StructFieldRef<TurretShotReport, float> Offset = AccessTools.StructFieldRefAccess<TurretShotReport, float>("offsetFromDarkness");

        [HarmonyPriority(Priority.Last)]          // after the ocular augmetics
        static void Postfix(LocalTargetInfo target, ref TurretShotReport __result)
        {
            if (target.HasThing && Searchlight.Caught(target.Thing)) Offset(ref __result) += Searchlight.AimBonus;
        }
    }
}
