using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// KNIGHTLY CODE ideology (user 2026-12-03 'build the ideology'; defs in Defs/Ideology/LIK_Ideology.xml, Ideology DLC only).
    /// Believers holding 'Imperial Knights: revered' or 'honoured' get moods when a Knight of the colony falls, a pilot makes a Noble Sacrifice,
    /// a squire completes the Ritual of Becoming, or a pilot abandons a sound Knight with enemies about (the pilot is ashamed, others think less
    /// of them); plus the situational 'our house stands' while the colony has a Knight. A Knight Preceptor (role) speeds squire training x1.5.
    /// </summary>
    public static class IdeoKnights
    {
        static PreceptDef revered, honoured;
        static bool looked;
        static void Look()
        {
            if (looked) return;
            looked = true;
            revered = DefDatabase<PreceptDef>.GetNamedSilentFail("LIK_Knights_Revered");
            honoured = DefDatabase<PreceptDef>.GetNamedSilentFail("LIK_Knights_Honoured");
        }

        /// <summary>2 = revered, 1 = honoured, 0 = neither.</summary>
        public static int Level(Pawn p)
        {
            Look();
            Ideo ideo = p?.Ideo;
            if (ideo == null || !ModsConfig.IdeologyActive) return 0;
            if (revered != null && ideo.HasPrecept(revered)) return 2;
            if (honoured != null && ideo.HasPrecept(honoured)) return 1;
            return 0;
        }

        static IEnumerable<Pawn> Believers()
        {
            if (!ModsConfig.IdeologyActive) yield break;
            foreach (Pawn p in PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_OfPlayerFaction)
                if (p.RaceProps.Humanlike && p.needs?.mood != null && Level(p) > 0) yield return p;
        }

        static void Gain(Pawn p, string baseName, Pawn other = null)
        {
            int lv = Level(p);
            if (lv == 0) return;
            ThoughtDef t = DefDatabase<ThoughtDef>.GetNamedSilentFail(baseName + (lv == 2 ? "_Revered" : "_Honoured"));
            if (t != null) p.needs.mood.thoughts.memories.TryGainMemory(t, other);
        }

        public static void KnightLost() { foreach (Pawn p in Believers().ToList()) Gain(p, "LIK_KnightLost"); }
        public static void NobleSacrifice() { foreach (Pawn p in Believers().ToList()) Gain(p, "LIK_NobleSacrifice"); }
        public static void Becoming(Pawn noble) { foreach (Pawn p in Believers().ToList()) Gain(p, "LIK_Becoming"); }

        /// <summary>'Abandon Knight' pressed: dishonour only when the Knight could still fight and the enemy is at hand.</summary>
        public static void Abandoning(VehiclePawn v)
        {
            if (v == null || !v.Spawned || v.Faction != Faction.OfPlayer || Meltdown.BadlyDamaged(v)) return;
            if (!GenHostility.AnyHostileActiveThreatToPlayer(v.Map, true)) return;
            List<Pawn> crew = Meltdown.Crew(v);
            foreach (Pawn pilot in crew)
            {
                if (pilot.needs?.mood != null) Gain(pilot, "LIK_AbandonedKnight_Self");
                foreach (Pawn p in Believers().ToList())
                    if (p != pilot) Gain(p, "LIK_AbandonedKnight_Know", pilot);
            }
        }

        public static bool IsPreceptorRole(Pawn p)
        {
            if (!ModsConfig.IdeologyActive || p?.Ideo == null) return false;
            Precept_Role r = p.Ideo.GetRole(p);
            return r != null && r.def.defName == "LIK_IdeoRole_Preceptor";
        }

        // ---- 'our house stands': does the colony have a Knight anywhere (on a map, stowed in a hangar, in a caravan)? Checked every 4 s.
        static int at = -99999; static bool has;
        public static bool ColonyHasKnight()
        {
            int now = Find.TickManager.TicksGame;
            if (now - at < 250) return has;
            at = now;
            has = PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_OfPlayerFaction.Any(p => p is VehiclePawn v && KnightLoadout.ClassFor(v.VehicleDef) != null);
            if (!has)
                foreach (Map m in Find.Maps)
                    if (m.listerBuildings.AllBuildingsColonistOfClass<Building_KnightHangar>().Any(h => h.StowedKnight != null)) { has = true; break; }
            return has;
        }
    }

    public class ThoughtWorker_Precept_HouseKnights : ThoughtWorker_Precept
    {
        protected override ThoughtState ShouldHaveThought(Pawn p)
        {
            if (p.Faction != Faction.OfPlayer) return ThoughtState.Inactive;
            return ThoughtState.ActiveAtStage(IdeoKnights.ColonyHasKnight() ? 1 : 0);
        }
    }

    public class ThoughtWorker_Precept_HouseKnightsOnly : ThoughtWorker_Precept
    {
        protected override ThoughtState ShouldHaveThought(Pawn p)
        {
            return p.Faction == Faction.OfPlayer && IdeoKnights.ColonyHasKnight() ? ThoughtState.ActiveAtStage(0) : ThoughtState.Inactive;
        }
    }

    /// <summary>A Knight of the colony is destroyed: believers mourn.</summary>
    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.Kill), new[] { typeof(DamageInfo?), typeof(DestroyMode), typeof(bool) })]
    public static class Patch_IdeoKnightLost
    {
        static void Prefix(VehiclePawn __instance, out bool __state)
        {
            __state = __instance != null && !__instance.Dead && __instance.Faction == Faction.OfPlayer && KnightLoadout.ClassFor(__instance.VehicleDef) != null;
        }
        static void Postfix(VehiclePawn __instance, bool __state)
        {
            if (!__state || __instance == null || !__instance.Dead) return;
            try { IdeoKnights.KnightLost(); } catch (System.Exception e) { Log.ErrorOnce("[LIK] ideology knight lost: " + e, 0x1DE0); }
        }
    }
}
