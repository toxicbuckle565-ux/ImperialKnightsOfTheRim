using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using SmashTools;
using UnityEngine;
using Vehicles;
using Vehicles.Rendering;
using Verse;

namespace LIK
{
    /// <summary>
    /// Destrier RAM JETS (user 2026-12-04; approved preview mod assets/destrier/preview/ramjets_torch_animated.gif). Passive: the two
    /// back-stack nozzles burn plasma-torch jets (blue cone + white core inside an orange flame) whenever the Knight is crewed - full length
    /// while it walks, a short idle burn when it stands. 48 looping frames (Tools/gen_ramjets.py, which also writes RamJetData.cs).
    /// Layering: the near jet over the body picture and UNDER the arm guns (+0.001) and the hull/pauldrons (+0.0025); the far one under the body.
    /// Animation runs on real time (25 fps) and stops while the game is paused.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class RamJets
    {
        public const string DefName = "LIK_Destrier";
        public const float SpeedFactor = 6.5f / 5.6f;              // jets lit: 5.6 -> 6.5 (tabletop +D3" on a 12" move)
        public const float FuelFactor = 1.5f;                       // jets lit: 50% more chemfuel, on the map and on the world map

        public static bool Lit(VehiclePawn v)
        {
            if (v?.VehicleDef == null || v.VehicleDef.defName != DefName) return false;
            CompKnightHead kc = v.GetComp<CompKnightHead>();
            return kc == null || kc.ramJets;
        }
        static readonly Material[] side = new Material[RamJetData.Frames], back = new Material[RamJetData.Frames];
        static readonly Material glowMat = MaterialPool.MatFrom("Things/Knights/Effects/weapon_light", ShaderDatabase.MoteGlow, new Color(1f, 0.55f, 0.2f, 0.45f));
        static float clock; static int clockFrame = -1;

        static RamJets()
        {
            for (int i = 0; i < RamJetData.Frames; i++)
            {
                side[i] = MaterialPool.MatFrom("Things/Knights/Destrier/RamJet/jet_side_" + i.ToString("00"), ShaderDatabase.Transparent);
                back[i] = MaterialPool.MatFrom("Things/Knights/Destrier/RamJet/jet_back_" + i.ToString("00"), ShaderDatabase.Transparent);
            }
        }

        static int Frame(int seed)
        {
            if (clockFrame != Time.frameCount)
            {
                clockFrame = Time.frameCount;
                if (Find.TickManager != null && !Find.TickManager.Paused) clock += Time.deltaTime;
            }
            return ((int)(clock * 25f) + seed) % RamJetData.Frames;
        }

        public static void Draw(VehiclePawn v, Vector3 loc, Rot8 rot, float rotation)
        {
            if (v.def.defName != DefName || rot.IsDiagonal || !v.Spawned || v.Downed) return;
            if (!WeaponGlow.Crewed(v)) return;
            CompKnightHead kc = v.GetComp<CompKnightHead>();
            if (kc != null && !kc.ramJets) return;                  // switched off (toggle)
            bool moving = (v.vehiclePather != null && v.vehiclePather.Moving)
                          || (kc != null && kc.lastMovedTick > 0 && Find.TickManager.TicksGame - kc.lastMovedTick <= 20);
            float lenK = moving ? 1f : 0.55f, widK = moving ? 1f : 0.8f;
            string facing = rot == Rot8.North ? "north" : rot == Rot8.East ? "east" : rot == Rot8.South ? "south" : "west";
            if (facing == "south") return;                         // the jets point away from the camera, hidden behind the Knight
            float scale = v.VehicleDef.graphicData.drawSize.x / 9.84f;
            Quaternion q = rotation != 0f ? Quaternion.AngleAxis(rotation, Vector3.up) : Quaternion.identity;
            int n = 0;
            foreach (RamJetData.Jet j in RamJetData.Jets)
            {
                if (j.facing != facing) continue;
                float[] s = RamJetData.Sprites[j.kind];
                Material m = (j.kind == "side" ? side : back)[Frame(n * 17 + v.thingIDNumber)];
                n++;
                Quaternion qa = q * Quaternion.AngleAxis(j.angle, Vector3.up);
                Vector3 nozzle = loc + q * new Vector3(j.x * scale, 0f, j.z * scale);
                Vector3 p = nozzle + qa * new Vector3(s[2] * lenK * scale, 0f, 0f);
                p.y = loc.y + (j.near ? 0.0007f : -0.0005f);
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(p, qa, new Vector3(s[0] * lenK * scale, 1f, s[1] * widK * scale)), m, 0);
                // warm light from the hot front of the jet (additive), over the body like the preview's glow
                Vector3 g = nozzle + qa * new Vector3(s[3] * 0.25f * lenK * scale, 0f, 0f);
                g.y = loc.y + 0.0031f;
                float gs = (moving ? 1.9f : 1.3f) * scale;
                Graphics.DrawMesh(MeshPool.plane10, Matrix4x4.TRS(g, Quaternion.identity, new Vector3(gs, 1f, gs)), glowMat, 0);
            }
        }
    }

    [HarmonyPatch(typeof(VehicleDrawTracker), nameof(VehicleDrawTracker.DynamicDrawPhaseAt))]
    public static class Patch_DrawRamJets
    {
        static readonly AccessTools.FieldRef<VehicleDrawTracker, VehiclePawn> vehicleRef = AccessTools.FieldRefAccess<VehicleDrawTracker, VehiclePawn>("vehicle");

        static void Postfix(VehicleDrawTracker __instance, DrawPhase phase, ref Vector3 drawLoc, Rot8 rot, float rotation)
        {
            if (phase != DrawPhase.Draw) return;
            try
            {
                VehiclePawn v = vehicleRef(__instance);
                if (v == null || v.def.defName != RamJets.DefName) return;
                RamJets.Draw(v, drawLoc, rot, rotation);
            }
            catch (Exception e) { Log.ErrorOnce("[LIK] ram jet drawing failed: " + e, 0x5A3E71); }
        }
    }

    /// <summary>Ram Jets toggle (user 2026-12-04): lit = faster and the jets show, but the Knight burns more chemfuel.</summary>
    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.GetGizmos))]
    public static class Patch_RamJetGizmo
    {
        public static void Postfix(VehiclePawn __instance, ref IEnumerable<Gizmo> __result)
        {
            if (__instance.Faction != Faction.OfPlayer || __instance.VehicleDef == null || __instance.VehicleDef.defName != RamJets.DefName) return;
            CompKnightHead comp = __instance.GetComp<CompKnightHead>();
            if (comp == null) return;
            __result = __result.Concat(Make(comp));
        }

        static IEnumerable<Gizmo> Make(CompKnightHead comp)
        {
            yield return new Command_Toggle
            {
                defaultLabel = "Ram jets",
                defaultDesc = "Light or shut down the ram jets on the Destrier's back.\n\nLit: walks " + Mathf.RoundToInt((RamJets.SpeedFactor - 1f) * 100f) +
                              "% faster, but burns " + Mathf.RoundToInt((RamJets.FuelFactor - 1f) * 100f) + "% more chemfuel (also when travelling on the world map).\n" +
                              "Off: normal speed and fuel use.",
                icon = ContentFinder<Texture2D>.Get("UI/Commands/Knights/RamJets", false) ?? ContentFinder<Texture2D>.Get("Things/Knights/Destrier/RamJet/jet_back_05", false) ?? TexCommand.Attack,
                isActive = () => comp.ramJets,
                toggleAction = () => comp.ramJets = !comp.ramJets
            };
        }
    }

    [HarmonyPatch(typeof(VehicleStatHandler), nameof(VehicleStatHandler.GetStatValue), new[] { typeof(VehicleStatDef) })]
    public static class Patch_RamJetSpeed
    {
        static readonly AccessTools.FieldRef<VehicleStatHandler, VehiclePawn> vehicleRef = AccessTools.FieldRefAccess<VehicleStatHandler, VehiclePawn>("vehicle");

        static void Postfix(VehicleStatHandler __instance, VehicleStatDef vehicleStatDef, ref float __result)
        {
            if (vehicleStatDef != VehicleStatDefOf.MoveSpeed) return;
            if (RamJets.Lit(vehicleRef(__instance))) __result *= RamJets.SpeedFactor;
        }
    }

    [HarmonyPatch(typeof(CompFueledTravel), nameof(CompFueledTravel.FuelEfficiency), MethodType.Getter)]
    public static class Patch_RamJetFuel
    {
        static void Postfix(CompFueledTravel __instance, ref float __result)
        {
            if (RamJets.Lit(__instance.parent as VehiclePawn)) __result *= RamJets.FuelFactor;
        }
    }
}
