using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// 'LAST OF THE HOUSE' start (user 2026-12-03: 'a knight starting scenario that starts with a single armiger at low health as if their knight
    /// house ship was shot down and they are what remains'). After the crash the colony's one Armiger stands beside the survivors: every part
    /// at 35-50 % (the reactor at 45 % so it can still limp and fight), magazines half empty, a quarter tank of promethium. The survivor best
    /// suited to fight is its Bondsman: Piloting raised to the Armiger's minimum + 2 (major passion).
    /// </summary>
    public class ScenPart_LIK_CrashedArmiger : ScenPart
    {
        public override string Summary(Scenario scen) { return "Start with a badly damaged Armiger Knight; one survivor is its pilot."; }

        public override void PostGameStart()
        {
            Map map = Find.AnyPlayerHomeMap;
            if (map == null) return;
            // BUG 2026-12-03 (user: 'all pawns on the new start are invisible'): PostGameStart runs on the loading thread, and making the Armiger
            // there loaded its graphics off the main thread (broken textures for the whole map). Done on the main thread once loading finishes.
            LongEventHandler.ExecuteWhenFinished(delegate
            {
                try { Spawn(map); }
                catch (System.Exception e) { Log.Error("[LIK] Last of the House: could not set up the Armiger: " + e); }
            });
        }

        static void Spawn(Map map)
        {
            KnightClassDef cls = DefDatabase<KnightClassDef>.AllDefsListForReading.FirstOrDefault(c => c.defName.Contains("Armiger"));
            if (cls?.vehicle == null) { Log.Error("[LIK] Last of the House: no Armiger class."); return; }
            // the survivors are still in their drop pods at this point - count them wherever they are on the map
            List<Pawn> colonists = PawnsFinder.AllMaps_FreeColonists.Where(p => !(p is VehiclePawn) && p.MapHeld == map).ToList();
            IntVec3 near = MapGenerator.PlayerStartSpot;
            if (!near.IsValid) near = map.Center;

            VehiclePawn v = VehicleSpawner.GenerateVehicle(cls.vehicle, Faction.OfPlayer);
            if (v == null) return;
            KnightPaint.EnsureInitial(v);
            // user 2026-12-03: it comes down burning like the drop pods (the reason it is wrecked) - well clear of the survivors' landing
            IntVec3 spot = IntVec3.Invalid;
            foreach (IntVec3 c in GenRadial.RadialCellsAround(near, 26f, true))
                if (c.DistanceTo(near) >= 13f && Clear(GenAdj.OccupiedRect(c, Rot4.South, cls.vehicle.size).ExpandedBy(4), map)) { spot = c; break; }
            if (!spot.IsValid)
                foreach (IntVec3 c in GenRadial.RadialCellsAround(near, 26f, true))
                    if (c.DistanceTo(near) >= 8f && Clear(GenAdj.OccupiedRect(c, Rot4.South, cls.vehicle.size).ExpandedBy(1), map)) { spot = c; break; }
            if (!spot.IsValid) spot = near;

            // the crash: every part damaged, the reactor kept just able to walk (VF gives nothing at 25 % or less)
            var hp = AccessTools.FieldRefAccess<VehicleComponent, float>("health");
            if (v.statHandler?.components != null)
                foreach (VehicleComponent comp in v.statHandler.components)
                {
                    if (comp?.props == null) continue;
                    float f = comp.props.key == "Reactor" ? 0.45f : Rand.Range(0.35f, 0.5f);
                    hp(comp) = comp.props.health * f;
                }
            v.statHandler?.MarkAllDirty();
            // half the ammunition, a quarter tank
            if (v.CompVehicleTurrets != null)
                foreach (VehicleTurret t in v.CompVehicleTurrets.Turrets)
                    if (t.def.ammunition != null && t.def.magazineCapacity > 0 && t.def.magazineCapacity < 500) t.SetMagazineCount(Mathf.Max(1, t.def.magazineCapacity / 2));
            CompFueledTravel fuel = v.CompFueledTravel;
            if (fuel != null) { float want = fuel.FuelCapacity * 0.25f; if (fuel.Fuel > want) fuel.ConsumeFuel(fuel.Fuel - want); else fuel.Refuel(want - fuel.Fuel); }
            var faller = (KnightDropFaller)ThingMaker.MakeThing(KnightDropDefOf.LIK_KnightDropIncoming);
            faller.Load(v);
            faller.SetCrash();
            faller.delayTicks = 300;                          // a few seconds after the pods, so the survivors see it come down
            GenSpawn.Spawn(faller, spot, map, Rot4.South);

            // its Bondsman
            Pawn pilot = colonists.Where(p => !PilotingUtil.Incapable(p))
                .OrderByDescending(p => PilotingUtil.Level(p)).ThenByDescending(p => p.skills?.GetSkill(SkillDefOf.Shooting)?.Level ?? 0).FirstOrDefault();
            SkillRecord sk = pilot != null && PilotingDefOf.LIK_Piloting != null ? pilot.skills?.GetSkill(PilotingDefOf.LIK_Piloting) : null;
            if (sk != null)
            {
                sk.Level = Mathf.Clamp(Mathf.Max(sk.Level, PilotingUtil.MinLevelFor(v) + 2), 0, 20);
                if (sk.passion == Passion.None || sk.passion == Passion.Minor) sk.passion = Passion.Major;
            }
            Find.LetterStack.ReceiveLetter("Last of the House",
                "The house's ship is gone - shot from orbit, its Knights lost with it. Only one Armiger made it down, scorched and broken, " + (pilot != null ? "and " + pilot.LabelShort + ", its Bondsman, is still able to ride it." : "and no one is fit to ride it yet.") +
                "\n\nIts reactor and limbs are badly damaged, its magazines half spent and its promethium tank nearly dry. Repair it (a builder can field-repair a Knight that cannot walk), refuel it with chemfuel, and rebuild the house: research the Mechanicum manufactorum and a Knight hangar to restore it fully.",
                LetterDefOf.NeutralEvent, new LookTargets(spot, map));
        }

        static bool Clear(CellRect r, Map map)
        {
            foreach (IntVec3 c in r)
            {
                if (!c.InBounds(map) || !c.Standable(map) || c.Roofed(map)) return false;
                if (c.GetFirstPawn(map) != null || c.GetFirstBuilding(map) != null) return false;
            }
            return true;
        }
    }
}
