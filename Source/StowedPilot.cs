using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;
using Verse.AI;
using Verse.Sound;

namespace LIK
{
    /// <summary>
    /// BOARD A STOWED KNIGHT (user 2026-12-03: "a pilot to enter a knight when its in a hangar stowed"). A colonist walks to the hangar,
    /// climbs the gantry (3 s) and takes the Throne of the Knight clamped in the cradle; aboard, the pilot is held in stasis like one who stayed
    /// aboard on docking. 'Pilot climbs out' brings them down again. From the hangar's buttons, or right-click the hangar with a colonist.
    /// </summary>
    public static class StowedPilot
    {
        public const int ClimbTicks = 180;
        static JobDef boardJob;
        public static JobDef BoardJob { get { return boardJob ?? (boardJob = DefDatabase<JobDef>.GetNamedSilentFail("LIK_BoardStowedKnight")); } }

        public static VehicleRoleHandler Seat(VehiclePawn v) { return v == null ? null : Dialog_KnightDrop.PilotSeat(v); }

        /// <summary>Null = this colonist can go and board it.</summary>
        public static string Problem(Building_KnightHangar h, Pawn p)
        {
            VehiclePawn v = h?.StowedKnight;
            if (v == null) return "no Knight is clamped in the cradle";
            if (OrbitalDropUtil.HasPilot(v)) return v.LabelShort + " already has a pilot";
            VehicleRoleHandler seat = Seat(v);
            if (seat == null) return "no free seat";
            if (p == null || !p.Spawned || p.Map != h.Map) return "not here";
            if (p.Downed || p.InMentalState) return p.LabelShortCap + " cannot right now";
            string why = BoardReasons.Why(seat, p) ?? (seat.CanOperateRole(p) ? null : p.LabelShortCap + " cannot take the pilot seat");
            if (why != null) return why;
            if (!GantryCell(p, h).IsValid) return "cannot reach the gantry";
            return null;
        }

        /// <summary>A standing spot on the apron in front of the bay, where the gantry comes down.</summary>
        public static IntVec3 GantryCell(Pawn pawn, Building_KnightHangar h)
        {
            IntVec3 bay = h.BayCell;
            for (int r = 0; r < 5; r++)
                foreach (IntVec3 c in GenRadial.RadialCellsAround(bay + h.KnightFacing.FacingCell * 3, r, true))
                    if (c.InBounds(h.Map) && c.Standable(h.Map) && pawn.CanReach(c, PathEndMode.OnCell, Danger.Some)) return c;
            return IntVec3.Invalid;
        }

        public static void Order(Building_KnightHangar h, Pawn p)
        {
            if (BoardJob == null) return;
            IntVec3 c = GantryCell(p, h);
            if (!c.IsValid) return;
            Job j = JobMaker.MakeJob(BoardJob, h, c);
            p.jobs.TryTakeOrderedJob(j, JobTag.Misc);
        }

        public static IEnumerable<Gizmo> Gizmos(Building_KnightHangar h)
        {
            VehiclePawn v = h.StowedKnight;
            if (v == null) yield break;
            if (!OrbitalDropUtil.HasPilot(v))
            {
                var board = new Command_Action
                {
                    defaultLabel = "Board pilot",
                    defaultDesc = "Pick a colonist to climb the gantry into " + v.LabelShort + "'s Throne (" + ClimbTicks / 60 + " s). Aboard, the pilot is held in stasis - no hunger, no rest needed - ready for an orbital drop or to undock and fight.",
                    icon = GizmoIcons.Get("LIK_PilotAboard", v.VehicleDef, TexCommand.ReleaseAnimals),
                    action = delegate
                    {
                        var opts = new List<FloatMenuOption>();
                        foreach (Pawn p in h.Map.mapPawns.FreeColonistsSpawned)
                        {
                            string why = Problem(h, p);
                            Pawn pilot = p;
                            opts.Add(why == null ? new FloatMenuOption(p.LabelShortCap, delegate { Order(h, pilot); }) : new FloatMenuOption(p.LabelShortCap + ": " + why, null));
                        }
                        if (opts.Count == 0) opts.Add(new FloatMenuOption("No free colonists here", null));
                        Find.WindowStack.Add(new FloatMenu(opts));
                    }
                };
                if (Seat(v) == null) board.Disable("No free pilot seat.");
                yield return board;
            }
            if (v.AllPawnsAboard.Count > 0)
                yield return new Command_Action
                {
                    defaultLabel = "Pilot climbs out",
                    defaultDesc = "Whoever is aboard " + v.LabelShort + " climbs down the gantry and is free around the base again. The Knight stays clamped in the cradle.",
                    icon = GizmoIcons.Get("LIK_PilotAboard", v.VehicleDef, TexCommand.ReleaseAnimals),
                    action = delegate { ClimbOut(h); }
                };
        }

        public static void ClimbOut(Building_KnightHangar h)
        {
            VehiclePawn v = h?.StowedKnight;
            if (v == null || !h.Spawned) return;
            var out_ = new List<Pawn>();
            foreach (VehicleRoleHandler hd in v.handlers.ToList())
                foreach (Pawn p in hd.thingOwner.OfType<Pawn>().ToList())
                    if (v.TryRemovePawn(p, hd)) out_.Add(p);
            foreach (Pawn p in out_)
            {
                IntVec3 c = h.BayCell + h.KnightFacing.FacingCell * 3;
                if (!c.InBounds(h.Map) || !c.Standable(h.Map)) CellFinder.TryFindRandomCellNear(h.BayCell, h.Map, 6, x => x.Standable(h.Map), out c);
                GenSpawn.Spawn(p, c, h.Map);
            }
            if (out_.Count > 0) Messages.Message(string.Join(", ", out_.Select(p => p.LabelShort)) + " climbs down from " + v.LabelShort + ".", new LookTargets(out_), MessageTypeDefOf.TaskCompletion, false);
        }
    }

    public class JobDriver_BoardStowedKnight : JobDriver
    {
        Building_KnightHangar Hangar { get { return (Building_KnightHangar)job.targetA.Thing; } }

        public override bool TryMakePreToilReservations(bool errorOnFailed) { return pawn.Reserve(job.targetA, job, 1, -1, null, errorOnFailed); }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedOrNull(TargetIndex.A);
            this.FailOn(() => Hangar.StowedKnight == null || OrbitalDropUtil.HasPilot(Hangar.StowedKnight));
            yield return Toils_Goto.GotoCell(TargetIndex.B, PathEndMode.OnCell);
            Toil climb = Toils_General.Wait(StowedPilot.ClimbTicks, TargetIndex.None);
            climb.WithProgressBarToilDelay(TargetIndex.B);
            climb.tickAction = delegate { pawn.rotationTracker.FaceCell(Hangar.BayCell); };
            climb.handlingFacing = true;
            yield return climb;
            yield return new Toil
            {
                initAction = delegate
                {
                    VehiclePawn v = Hangar.StowedKnight;
                    VehicleRoleHandler seat = StowedPilot.Seat(v);
                    if (v == null || seat == null) { EndJobWith(JobCondition.Incompletable); return; }
                    DefDatabase<SoundDef>.GetNamedSilentFail("LIK_Snd_hangar_clamps_lock")?.PlayOneShot(new TargetInfo(Hangar.Position, Hangar.Map));
                    Dialog_KnightDrop.Board(v, seat, pawn);          // despawns the pawn into the Throne (stasis while stowed)
                },
                defaultCompleteMode = ToilCompleteMode.Instant
            };
        }
    }

    /// <summary>Right-click the hangar with a colonist selected.</summary>
    public class FloatMenuOptionProvider_BoardStowedKnight : FloatMenuOptionProvider
    {
        protected override bool Drafted => true;
        protected override bool Undrafted => true;
        protected override bool Multiselect => false;

        protected override FloatMenuOption GetSingleOptionFor(Thing clickedThing, FloatMenuContext context)
        {
            var h = clickedThing as Building_KnightHangar;
            Pawn p = context.FirstSelectedPawn;
            if (h == null || p == null || p is VehiclePawn || !p.IsColonistPlayerControlled || h.StowedKnight == null) return null;
            string label = "Board " + h.StowedKnight.LabelShort + " as pilot";
            string why = StowedPilot.Problem(h, p);
            return why != null ? new FloatMenuOption(label + " (" + why + ")", null) : new FloatMenuOption(label, delegate { StowedPilot.Order(h, p); });
        }
    }
}
