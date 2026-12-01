using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.AI;

namespace LIK
{
    /// <summary>
    /// FORGING HAPPENS INSIDE THE MANUFACTORUM (user 2026-11-30: "have it stay inside the forge as we wont need to pull it out till its done ...
    /// also add a cancel forge button that returns the items placed in"). Steam 2026-11-25 (aManInBlack): bills without an unfinished item are
    /// never interrupted, so a worker starved over a 79 000-work weapon. Now a bill's materials are carried to the bench the vanilla way, then
    /// go INTO the forge (Building_Manufactorum.TryLoad); the work is our own job, which stops for food and sleep, keeps its progress and can be
    /// continued by anyone skilled enough. Bills stay ordinary bills, so saves need no conversion.
    /// </summary>
    public partial class Building_Manufactorum : IThingHolder
    {
        RecipeDef forging;
        Bill forgeBill;
        float forgeLeft, forgeTotal;
        ThingOwner<Thing> inside;
        ThingOwner<Thing> Inside { get { return inside ?? (inside = new ThingOwner<Thing>(this, false, LookMode.Deep)); } }
        public ThingOwner GetDirectlyHeldThings() { return Inside; }
        public void GetChildHolders(List<IThingHolder> outChildren) { ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings()); }

        public bool Forging { get { return forging != null; } }
        public RecipeDef ForgingRecipe { get { return forging; } }
        public float ForgeProgress { get { return forging == null ? 0f : Mathf.Clamp01(1f - forgeLeft / Mathf.Max(1f, forgeTotal)); } }
        public float ForgeLeft { get { return forgeLeft; } }
        public Bill ForgingBill { get { return Forging ? LiveBill : null; } }
        Bill LiveBill { get { return forgeBill != null && !forgeBill.deleted && billStack.Bills.Contains(forgeBill) ? forgeBill : null; } }

        /// <summary>May this pawn work on what is inside?</summary>
        public bool WorkAllowed(Pawn p)
        {
            if (!Forging || !CurrentlyUsableForBills()) return false;
            if (!forging.PawnSatisfiesSkillRequirements(p)) { JobFailReason.Is("needs " + forging.MinSkillString.Trim()); return false; }
            Bill b = LiveBill;
            return b == null || (!b.suspended && b.PawnAllowedToStartAnew(p));
        }

        public bool Paused { get { return LiveBill != null && LiveBill.suspended; } }

        /// <summary>The pawn has put all materials on the bench: they go into the forge. False = not possible (vanilla work goes on).</summary>
        public bool TryLoad(Pawn pawn, Job job)
        {
            if (Forging || job?.bill == null || job.RecipeDef == null || job.placedThings.NullOrEmpty()) return false;
            foreach (ThingCountClass c in job.placedThings)
            {
                if (c.thing == null || c.thing.Destroyed || c.Count <= 0) continue;
                Thing t = c.Count >= c.thing.stackCount ? c.thing : c.thing.SplitOff(c.Count);
                c.Count = 0;
                if (t.Spawned) { Map.designationManager.RemoveAllDesignationsOn(t); t.DeSpawn(); }
                Inside.TryAddOrTransfer(t);
            }
            job.placedThings = null;
            forging = job.RecipeDef;
            forgeBill = job.bill;
            forgeTotal = forgeLeft = Mathf.Max(1f, job.bill.GetWorkAmount());
            job.bill.Notify_BillWorkStarted(pawn);
            return true;
        }

        /// <summary>One tick of work; true when the item is finished.</summary>
        public bool ForgeTick(Pawn pawn)
        {
            if (!Forging) return true;
            UsedThisTick();
            if (forging.workSkill != null && pawn.skills != null) pawn.skills.Learn(forging.workSkill, 0.1f * forging.workSkillLearnFactor);
            float speed = forging.workSpeedStat == null ? 1f : pawn.GetStatValue(forging.workSpeedStat);
            if (forging.workTableSpeedStat != null) speed *= this.GetStatValue(forging.workTableSpeedStat);
            if (DebugSettings.fastCrafting) speed *= 30f;
            forgeLeft -= speed;
            if (forgeLeft > 0f) return false;
            FinishForging(pawn);
            return true;
        }

        void FinishForging(Pawn pawn)
        {
            RecipeDef r = forging;
            Bill bill = LiveBill;
            List<Thing> used = Inside.ToList();
            Thing main = used.Count == 0 ? null : used.RandomElementByWeight(t => t.stackCount);
            List<Thing> made = GenRecipe.MakeRecipeProducts(r, pawn, used, main, this, bill?.precept).ToList();
            foreach (Thing t in used)
            {
                Inside.Remove(t);
                r.Worker.ConsumeIngredient(t, r, Map);
            }
            ClearForge();
            if (bill != null)
            {
                bill.Notify_BillWorkFinished(pawn);
                bill.Notify_IterationCompleted(pawn, used);
            }
            RecordsUtility.Notify_BillDone(pawn, made);
            foreach (Thing t in made) GenPlace.TryPlaceThing(t, InteractionCell, Map, ThingPlaceMode.Near);
            if (made.Count > 0) Find.QuestManager.Notify_ThingsProduced(pawn, made);
            Map.resourceCounter.UpdateResourceCounts();
        }

        /// <summary>Instant build button: finish what is inside, no worker.</summary>
        public void FinishInstantly()
        {
            if (!Forging || !Spawned) return;
            RecipeDef r = forging;
            Bill_Production bill = LiveBill as Bill_Production;
            Inside.ClearAndDestroyContents();
            ClearForge();
            Notify_Produced(r);
            InstantBuild.MakeProducts(this, r, bill);
        }

        void ClearForge() { forging = null; forgeBill = null; forgeLeft = forgeTotal = 0f; }

        /// <summary>Stop: everything that was put in comes back out, the progress is lost.</summary>
        public void CancelForging()
        {
            if (Map != null) Inside.TryDropAll(InteractionCell, Map, ThingPlaceMode.Near);
            ClearForge();
        }

        public override void Destroy(DestroyMode mode = DestroyMode.Vanish)
        {
            if (Spawned && Forging && mode != DestroyMode.WillReplace) CancelForging();      // gravship flights keep everything inside
            base.Destroy(mode);
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Defs.Look(ref forging, "forging");
            Scribe_References.Look(ref forgeBill, "forgeBill");
            Scribe_Values.Look(ref forgeLeft, "forgeLeft", 0f);
            Scribe_Values.Look(ref forgeTotal, "forgeTotal", 0f);
            Scribe_Deep.Look(ref inside, "forgeInside", this);
            if (Scribe.mode == LoadSaveMode.PostLoadInit && forging != null)       // the animation is not saved: show it as already loaded
            {
                state = 2;
                inDef = FirstIngredient(forging);
                outDef = forging.ProducedThingDef ?? inDef;
            }
        }

        public override string GetInspectString()
        {
            string s = base.GetInspectString();
            if (!Forging) return s;
            string f = "Forging: " + (forging.ProducedThingDef?.label ?? forging.label) + " (" + ForgeProgress.ToStringPercent() + (Paused ? ", bill suspended" : "") + ")";
            return s.NullOrEmpty() ? f : s + "\n" + f;
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos()) yield return g;
            if (Faction != Faction.OfPlayer) yield break;
            if (CogUI.FrameReady)
                yield return new Command_Action
                {
                    defaultLabel = "Forge orders",
                    defaultDesc = "Open the manufactorum's cogitator: choose what to forge by Knight class, see the materials and arrange the queue.\n\nThe same orders are listed in the Bills tab.",
                    icon = CogUI.emblem,
                    action = () => Find.WindowStack.Add(new Dialog_Manufactorum(this))
                };
            if (Forging)
                yield return new Command_Action
                {
                    defaultLabel = "Cancel forging",
                    defaultDesc = "Stop forging the " + (forging.ProducedThingDef?.label ?? forging.label) + ". All materials that were put in come back out; the progress is lost.\n\nThe bill stays: suspend or delete it too, or it will be started again.",
                    icon = TexCommand.ClearPrioritizedWork,
                    action = CancelForging
                };
            if (InstantBuild.On) foreach (Gizmo g in InstantBuild.Manufactorum(this)) yield return g;
        }
    }

    /// <summary>When the materials are all on the bench, they go into the manufactorum and our own (interruptible) job takes over.</summary>
    [HarmonyPatch(typeof(Toils_Recipe), nameof(Toils_Recipe.DoRecipeWork))]
    public static class Patch_ManufactorumLoads
    {
        static void Postfix(Toil __result)
        {
            System.Action vanilla = __result.initAction;
            __result.initAction = () =>
            {
                Pawn actor = __result.actor;
                Job cur = actor.CurJob;
                Building_Manufactorum m = cur?.GetTarget(TargetIndex.A).Thing as Building_Manufactorum;
                if (m == null || !m.TryLoad(actor, cur)) { vanilla?.Invoke(); return; }
                Job next = JobMaker.MakeJob(ForgeDefs.Job, m);
                next.playerForced = cur.playerForced;
                actor.jobs.jobQueue.EnqueueFirst(next);
                actor.jobs.EndCurrentJob(JobCondition.Succeeded);
            };
        }
    }

    /// <summary>No new bill is started while something is being forged.</summary>
    [HarmonyPatch(typeof(WorkGiver_DoBill), nameof(WorkGiver_DoBill.JobOnThing))]
    public static class Patch_ManufactorumBusy
    {
        static void Postfix(Thing thing, ref Job __result)
        {
            if (__result == null || !(thing is Building_Manufactorum m) || !m.Forging) return;
            __result = null;
        }
    }

    public static class ForgeDefs
    {
        public static JobDef Job { get { return DefDatabase<JobDef>.GetNamed("LIK_ForgeWork"); } }
    }

    public class WorkGiver_ForgeWork : WorkGiver_Scanner
    {
        public override ThingRequest PotentialWorkThingRequest { get { return ThingRequest.ForDef(HangarDefOf.LIK_MechanicumManufactorum); } }
        public override PathEndMode PathEndMode { get { return PathEndMode.InteractionCell; } }

        public override bool HasJobOnThing(Pawn pawn, Thing t, bool forced = false)
        {
            Building_Manufactorum m = t as Building_Manufactorum;
            if (m == null || !m.Forging || t.Faction != pawn.Faction || t.IsForbidden(pawn) || t.IsBurning()) return false;
            return pawn.CanReserve(t, 1, -1, null, forced) && m.WorkAllowed(pawn);
        }

        public override Job JobOnThing(Pawn pawn, Thing t, bool forced = false) { return JobMaker.MakeJob(ForgeDefs.Job, t); }
    }

    public class JobDriver_ForgeWork : JobDriver
    {
        Building_Manufactorum Forge { get { return job.GetTarget(TargetIndex.A).Thing as Building_Manufactorum; } }

        public override bool TryMakePreToilReservations(bool errorOnFailed) { return pawn.Reserve(job.targetA, job, 1, -1, null, errorOnFailed); }

        protected override IEnumerable<Toil> MakeNewToils()
        {
            this.FailOnDespawnedNullOrForbidden(TargetIndex.A);
            this.FailOnBurningImmobile(TargetIndex.A);
            this.FailOn(() => Forge == null || !Forge.Forging || Forge.Paused || !Forge.CurrentlyUsableForBills());
            yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.InteractionCell);
            Toil work = new Toil();
            work.defaultCompleteMode = ToilCompleteMode.Never;
            work.tickAction = delegate
            {
                pawn.rotationTracker.FaceTarget(Forge);
                if (Forge.ForgeTick(pawn)) { EndJobWith(JobCondition.Succeeded); return; }
                if (pawn.IsHashIntervalTick(1000)) pawn.jobs.CheckForJobOverride();          // food, sleep ...; the progress stays in the forge
            };
            work.WithEffect(() => Forge?.ForgingRecipe?.effectWorking, TargetIndex.A);
            work.PlaySustainerOrSound(() => Forge?.ForgingRecipe?.soundWorking);
            work.WithProgressBar(TargetIndex.A, () => Forge == null ? 0f : Forge.ForgeProgress);
            work.activeSkill = () => Forge?.ForgingRecipe?.workSkill;
            yield return work;
        }
    }
}
