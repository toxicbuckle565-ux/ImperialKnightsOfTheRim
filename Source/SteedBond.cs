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
    /// User 2026-12-03 (Workshop comment "Knight pilots are bonded with their steeds"): optional one-pilot-one-Knight bond.
    /// Setting "Pilots bonded to one Knight" (LIKSettings.bondedPilots, off = free hopping like before).
    /// On: a player pilot is bound to the first Knight they pilot (or the Knight they sat the Ritual of Becoming in);
    /// from then on they can only pilot that Knight, and that Knight only accepts them as pilot.
    /// The bond ends when either dies / the Knight is destroyed, or with the Knight's "Release rider" button.
    /// Throne Knights only: Armigers (Helm Mechanicum, Bondsmen) stay free (user 2026-12-03). Only the pilot seat (Movement) is bound; gunner seats stay open. Enemy / allied Knights are never affected.
    /// </summary>
    public class GameComponent_SteedBond : GameComponent
    {
        public static GameComponent_SteedBond Instance { get { return Current.Game?.GetComponent<GameComponent_SteedBond>(); } }

        public List<Pawn> riders = new List<Pawn>();
        public List<VehiclePawn> steeds = new List<VehiclePawn>();

        public GameComponent_SteedBond(Game game) { }

        static bool Gone(Pawn p) { return p == null || p.Dead || p.Discarded; }
        static bool GoneKnight(VehiclePawn v) { return v == null || v.Dead || v.Discarded; }

        public void Purge()
        {
            for (int i = riders.Count - 1; i >= 0; i--)
                if (i >= steeds.Count || Gone(riders[i]) || GoneKnight(steeds[i])) { riders.RemoveAt(i); if (i < steeds.Count) steeds.RemoveAt(i); }
            while (steeds.Count > riders.Count) steeds.RemoveAt(steeds.Count - 1);
        }

        public VehiclePawn SteedOf(Pawn p)
        {
            for (int i = 0; i < riders.Count && i < steeds.Count; i++)
                if (riders[i] == p) return GoneKnight(steeds[i]) ? null : steeds[i];
            return null;
        }

        public Pawn RiderOf(VehiclePawn v)
        {
            for (int i = 0; i < riders.Count && i < steeds.Count; i++)
                if (steeds[i] == v) return Gone(riders[i]) ? null : riders[i];
            return null;
        }

        public void Bind(Pawn p, VehiclePawn v)
        {
            Release(v); ReleasePawn(p);
            riders.Add(p); steeds.Add(v);
        }

        public void Release(VehiclePawn v)
        {
            for (int i = steeds.Count - 1; i >= 0; i--) if (steeds[i] == v) { steeds.RemoveAt(i); if (i < riders.Count) riders.RemoveAt(i); }
        }

        public void ReleasePawn(Pawn p)
        {
            for (int i = riders.Count - 1; i >= 0; i--) if (riders[i] == p) { riders.RemoveAt(i); if (i < steeds.Count) steeds.RemoveAt(i); }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode == LoadSaveMode.Saving) Purge();
            Scribe_Collections.Look(ref riders, "riders", LookMode.Reference);
            Scribe_Collections.Look(ref steeds, "steeds", LookMode.Reference);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                if (riders == null) riders = new List<Pawn>();
                if (steeds == null) steeds = new List<VehiclePawn>();
                Purge();
            }
        }
    }

    public static class SteedBond
    {
        public static bool On { get { return LIKMod.I.bondedPilots; } }

        static bool Applies(VehiclePawn v, Pawn p)
        {
            return On && v != null && p != null && v.Faction == Faction.OfPlayer && p.Faction == Faction.OfPlayer && BoardReasons.IsKnight(v)
                && PilotTraining.NeedsThroneClass(v);   // lore: an Armiger's Helm pilot (Bondsman) is bound to a Bond-liege, not to their own Knight -> Armigers never bond
        }

        /// <summary>Why this pawn may not take this Knight's pilot seat under the bond rule (null = allowed).</summary>
        public static string Why(Pawn p, VehiclePawn v)
        {
            if (!Applies(v, p)) return null;
            var gc = GameComponent_SteedBond.Instance;
            if (gc == null) return null;
            VehiclePawn own = gc.SteedOf(p);
            if (own != null && own != v) return p.LabelShortCap + " is bonded to " + own.LabelShort + " and will pilot no other Knight";
            Pawn rider = gc.RiderOf(v);
            if (rider != null && rider != p) return v.LabelShortCap + " is bonded to " + rider.LabelShort + " and accepts no other pilot (use Release rider to break the bond)";
            return null;
        }

        /// <summary>Bind a pilot who is sitting in a free Knight (called from the spirit tick and the Becoming).</summary>
        public static void Claim(Pawn p, VehiclePawn v, bool quiet = false)
        {
            if (!Applies(v, p)) return;
            var gc = GameComponent_SteedBond.Instance;
            if (gc == null || gc.SteedOf(p) == v) return;
            if (gc.SteedOf(p) != null || (gc.RiderOf(v) != null && gc.RiderOf(v) != p)) return;
            gc.Bind(p, v);
            if (!quiet) Messages.Message(p.LabelShortCap + " is now bonded to " + v.LabelShort + ". They will pilot no other Knight, and it will take no other pilot.", v, MessageTypeDefOf.PositiveEvent, false);
        }

        /// <summary>Every 250 ticks with the spirit tick: pilots of unbonded Knights claim them.</summary>
        public static void ClaimPass(Map map)
        {
            if (!On || map == null) return;
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Pawn).ToList())
            {
                VehiclePawn v = t as VehiclePawn;
                if (v == null || v.Faction != Faction.OfPlayer || !BoardReasons.IsKnight(v)) continue;
                foreach (Pawn p in TollUtil.Pilots(v)) Claim(p, v);
            }
        }
    }

    /// <summary>The bond rule on the pilot seat.</summary>
    [HarmonyPatch(typeof(VehicleRoleHandler), nameof(VehicleRoleHandler.CanOperateRole), new[] { typeof(Pawn) })]
    public static class Patch_SteedBondSeat
    {
        static void Postfix(VehicleRoleHandler __instance, Pawn pawn, ref bool __result)
        {
            if (!__result || __instance?.role == null || (__instance.role.HandlingTypes & HandlingType.Movement) == 0) return;
            // already sitting in it (e.g. bond made by another pilot while this one is aboard): don't throw them out
            if (__instance.thingOwner != null && __instance.thingOwner.Contains(pawn)) return;
            string why = SteedBond.Why(pawn, __instance.vehicle);
            if (why == null) return;
            __result = false;
            JobFailReason.Is(why);
            BoardReasons.lastPawn = pawn; BoardReasons.lastWhy = why; BoardReasons.lastFrame = Time.frameCount;
        }
    }

    /// <summary>"Release rider" button on a bonded player Knight.</summary>
    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.GetGizmos))]
    public static class Patch_SteedBondGizmo
    {
        static void Postfix(VehiclePawn __instance, ref IEnumerable<Gizmo> __result)
        {
            if (!SteedBond.On || __instance == null || __instance.Faction != Faction.OfPlayer || !BoardReasons.IsKnight(__instance)) return;
            Pawn rider = GameComponent_SteedBond.Instance?.RiderOf(__instance);
            if (rider == null) return;
            __result = Add(__result, __instance, rider);
        }

        static IEnumerable<Gizmo> Add(IEnumerable<Gizmo> gizmos, VehiclePawn v, Pawn rider)
        {
            foreach (Gizmo g in gizmos) yield return g;
            yield return new Command_Action
            {
                defaultLabel = "Release rider",
                defaultDesc = v.LabelShortCap + " is bonded to " + rider.LabelShort + ". Break the bond so " + rider.LabelShort + " may bond with another Knight and this Knight may take a new pilot.\n\nThe bond forms again with whoever next pilots it.",
                icon = ContentFinder<Texture2D>.Get("UI/Commands/LIK_Becoming", false) ?? BaseContent.BadTex,
                action = delegate
                {
                    GameComponent_SteedBond.Instance?.Release(v);
                    Messages.Message("The bond between " + rider.LabelShort + " and " + v.LabelShort + " is broken.", v, MessageTypeDefOf.NeutralEvent, false);
                }
            };
        }
    }
}
