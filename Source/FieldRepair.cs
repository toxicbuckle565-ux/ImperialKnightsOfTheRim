using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.AI;

namespace LIK
{
    /// <summary>
    /// FIELD REPAIR (Steam 2026-11-26, Rigel: a Knight too damaged to walk can't reach a hangar; user 2026-11-30: "a field repair for the legs
    /// to barely function and be slow"). A builder jury-rigs a stuck Knight until it can only just limp to a hangar (about 19 % speed); real
    /// repairs stay a hangar job. Vehicle Framework walks at the average of reactor, legs and servos, but never better than the REACTOR, which
    /// gives nothing at 25 % health or less - so the reactor is patched too, else repaired legs would still not move. All Knight classes.
    /// </summary>
    public static class FieldRepair
    {
        public const float Cap = 0.32f;                 // part health a field repair reaches (VF efficiency there: about 0.19)
        public const float LimpEfficiency = 0.18f;      // walking at least this well: no field repair needed
        public const float Step = 0.04f;                // share of a part's health per step
        const float SteelPerHealth = 0.2f;              // twice the hangar's price

        public static List<VehicleComponent> Parts(VehiclePawn v)
        {
            var list = new List<VehicleComponent>();
            if (v?.statHandler?.components == null) return list;
            foreach (VehicleComponent c in v.statHandler.components)
                if (c?.props?.categories != null && c.props.categories.Contains(VehicleStatDefOf.MoveSpeed) && c.HealthPercent < Cap) list.Add(c);
            return list.OrderByDescending(c => c.props.priorityStatEfficiency).ThenBy(c => c.HealthPercent).ToList();   // reactor first
        }

        /// <summary>A player Knight that cannot even limp and is not being serviced by a hangar.</summary>
        public static bool Needed(VehiclePawn v)
        {
            if (v == null || !v.Spawned || v.Dead || v.Faction != Faction.OfPlayer || KnightLoadout.ClassFor(v.VehicleDef) == null) return false;
            if (v.statHandler == null || v.statHandler.StatEfficiency(VehicleStatDefOf.MoveSpeed) >= LimpEfficiency) return false;
            if (Parts(v).Count == 0) return false;
            foreach (ThingDef d in HangarGeo.AllDefs)
                foreach (Thing t in v.Map.listerThings.ThingsOfDef(d))
                    if (t is Building_KnightHangar h && h.FindDockedKnight() == v) return false;
            return true;
        }

        public static int StepSteel(VehicleComponent c) { return Mathf.Max(1, Mathf.CeilToInt(c.MaxHealth * Step * SteelPerHealth)); }

        static int Carried(VehiclePawn v)
        {
            return v.inventory?.innerContainer == null ? 0 : v.inventory.innerContainer.Where(t => t.def == ThingDefOf.Steel).Sum(t => t.stackCount);
        }

        public static bool HasSteel(VehiclePawn v, int amount)
        {
            return Carried(v) >= amount || v.Map.listerThings.ThingsOfDef(ThingDefOf.Steel).Sum(t => t.stackCount) >= amount;
        }

        /// <summary>Steel from the Knight's own cargo first (far from home), else from the map.</summary>
        public static bool TakeSteel(VehiclePawn v, int amount)
        {
            if (Carried(v) < amount) return DockUtil.TakeSteel(v.Map, amount);
            int left = amount;
            foreach (Thing t in v.inventory.innerContainer.Where(x => x.def == ThingDefOf.Steel).ToList())
            {
                if (left <= 0) break;
                int take = Mathf.Min(left, t.stackCount);
                t.SplitOff(take).Destroy();
                left -= take;
            }
            return true;
        }
    }

    public class WorkGiver_FieldRepairKnight : VehicleWorkGiver
    {
        public override JobDef JobDef { get { return DefDatabase<JobDef>.GetNamed("LIK_FieldRepairKnight"); } }

        public override IEnumerable<Thing> PotentialWorkThingsGlobal(Pawn pawn)
        {
            return pawn.Map.mapPawns.AllPawnsSpawned.Where(p => p is VehiclePawn v && FieldRepair.Needed(v)).Cast<Thing>().ToList();
        }

        public override bool CanBeWorkedOn(VehiclePawn vehicle) { return FieldRepair.Needed(vehicle); }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            VehiclePawn v = t as VehiclePawn;
            if (v == null || t.Faction != pawn.Faction || !FieldRepair.Needed(v)) return null;
            // on its own only at home, in the home area (nobody runs into a battle for it); ordered by right-click: anywhere
            if (!forced && !(v.Map.IsPlayerHome && v.Map.areaManager.Home[v.Position])) return null;
            VehicleComponent c = FieldRepair.Parts(v)[0];
            int steel = FieldRepair.StepSteel(c);
            if (!FieldRepair.HasSteel(v, steel)) { JobFailReason.Is("needs steel"); return null; }
            return base.JobOnThing(pawn, t, forced);
        }
    }

    public class JobDriver_FieldRepairKnight : JobDriver_WorkVehicle
    {
        protected override JobDef JobDef { get { return DefDatabase<JobDef>.GetNamed("LIK_FieldRepairKnight"); } }
        protected override float TotalWork { get { return 220f; } }
        protected override StatDef Stat { get { return StatDefOf.ConstructionSpeed; } }
        protected override SkillDef Skill { get { return SkillDefOf.Construction; } }
        protected override float SkillAmount { get { return 0.05f; } }

        protected override void WorkComplete(Pawn actor)
        {
            VehiclePawn v = Vehicle;
            if (!FieldRepair.Needed(v)) { actor.jobs.EndCurrentJob(JobCondition.Succeeded); return; }
            VehicleComponent c = FieldRepair.Parts(v)[0];
            if (!FieldRepair.TakeSteel(v, FieldRepair.StepSteel(c)))
            {
                Messages.Message("The field repair of " + v.LabelShort + " stopped: it needs steel.", v, MessageTypeDefOf.RejectInput, false);
                actor.jobs.EndCurrentJob(JobCondition.Incompletable);
                return;
            }
            c.HealComponent(Mathf.Min(c.MaxHealth * FieldRepair.Step, c.MaxHealth * (Cap01() - c.HealthPercent) + 1f));
            if (FieldRepair.Needed(v)) { ResetWork(); return; }
            Messages.Message(v.LabelShort + " is patched up enough to limp to a hangar.", v, MessageTypeDefOf.PositiveEvent, false);
            actor.jobs.EndCurrentJob(JobCondition.Succeeded);
        }

        static float Cap01() { return FieldRepair.Cap; }
    }
}
