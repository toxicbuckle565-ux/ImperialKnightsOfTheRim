using System.Collections.Generic;
using System.Linq;
using RimWorld;
using Verse;

namespace LIK
{
    /// <summary>RimWorld expects anything solid or roof-holding to be the edifice of its cell. These pieces take that place themselves
    /// (Building_HangarPart.Claim), because a second real edifice would wipe the hangar - so these two complaints do not apply.</summary>
    public class HangarPartDef : ThingDef
    {
        public override IEnumerable<string> ConfigErrors()
        {
            foreach (string e in base.ConfigErrors()) if (!e.Contains("edifice")) yield return e;
        }
    }

    /// <summary>
    /// HANGAR HITBOXES (user 2026-11-30: "id like for them to have actual hitboxes"; cells approved on hangar_hitbox_PREVIEW.png). RimWorld gives
    /// a whole building one passability, and the bay must stay open, so invisible pieces stand on the solid cells: LIK_HangarSolid (cabin,
    /// pillars: blocks walking, sight and shots) and LIK_HangarCover (crates, barrels, cart: low cover). Knights ignore them
    /// (Patches/LIK_HangarSolid.xml: customThingCosts 0), so docking works exactly as before. Not saved: the hangar puts them back.
    /// </summary>
    public class Building_HangarPart : Building
    {
        public Building_KnightHangar Owner
        {
            get
            {
                if (!Spawned) return null;
                foreach (Thing t in Position.GetThingList(Map)) if (t is Building_KnightHangar h) return h;
                return null;
            }
        }

        /// <summary>Hits go to the hangar. Blasts do not: the hangar is hit by the same blast itself, once.</summary>
        public override void PreApplyDamage(ref DamageInfo dinfo, out bool absorbed)
        {
            absorbed = true;
            if (dinfo.Def == null || dinfo.Def.isExplosive) return;
            Owner?.TakeDamage(dinfo);
        }

        /// <summary>Sight and roofs look at the edifice of a cell. The hangar is that for its whole footprint; on these cells the piece is
        /// (it holds the roof as well).</summary>
        public void Claim()
        {
            if (Spawned) Map.edificeGrid.InnerArray[Map.cellIndices.CellToIndex(Position)] = this;
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            if (Spawned)
            {
                Building[] grid = Map.edificeGrid.InnerArray;
                int i = Map.cellIndices.CellToIndex(Position);
                if (grid[i] == this) grid[i] = Owner;
            }
            base.DeSpawn(mode);
        }

        public override void TickRare()
        {
            base.TickRare();
            if (Spawned && Owner == null) Destroy();       // left over without a hangar
        }
    }

    public partial class Building_KnightHangar
    {
        static ThingDef solidDef, coverDef;
        static ThingDef SolidDef { get { return solidDef ?? (solidDef = DefDatabase<ThingDef>.GetNamed("LIK_HangarSolid")); } }
        static ThingDef CoverDef { get { return coverDef ?? (coverDef = DefDatabase<ThingDef>.GetNamed("LIK_HangarCover")); } }

        static IEnumerable<IntVec2> Block(int x0, int x1, int z0, int z1)
        {
            for (int x = x0; x <= x1; x++) for (int z = z0; z <= z1; z++) yield return new IntVec2(x, z);
        }

        // cells from the footprint's bottom left corner, per facing (preview picture numbers)
        static readonly HashSet<IntVec2> southSolid = new HashSet<IntVec2>(Block(0, 3, 0, 3).Concat(Block(5, 6, 9, 10)).Concat(Block(18, 19, 9, 10)));
        static readonly HashSet<IntVec2> southCover = new HashSet<IntVec2>(Block(4, 5, 0, 1).Concat(Block(17, 18, 0, 1)).Concat(Block(4, 4, 8, 8)));
        static readonly HashSet<IntVec2> westSolid = new HashSet<IntVec2>(Block(1, 4, 9, 11).Concat(Block(16, 17, 0, 11)));
        static readonly HashSet<IntVec2> westCover = new HashSet<IntVec2>(Block(0, 1, 8, 8).Concat(Block(0, 0, 9, 9)).Concat(Block(0, 1, 1, 2)).Concat(Block(12, 12, 9, 9)));
        static readonly HashSet<IntVec2> eastSolid = new HashSet<IntVec2>(Block(14, 16, 0, 2).Concat(Block(0, 1, 0, 11)));
        static readonly HashSet<IntVec2> eastCover = new HashSet<IntVec2>(Block(16, 17, 10, 11).Concat(Block(4, 5, 3, 3)));

        /// <summary>The piece that belongs on this cell (null = open floor).</summary>
        ThingDef PartAt(IntVec3 c)
        {
            CellRect r = this.OccupiedRect();
            var k = new IntVec2(c.x - r.minX, c.z - r.minZ);
            bool west = KnightFacing == Rot4.West, east = KnightFacing == Rot4.East;
            if ((west ? westSolid : east ? eastSolid : southSolid).Contains(k)) return SolidDef;
            return (west ? westCover : east ? eastCover : southCover).Contains(k) ? CoverDef : null;
        }

        /// <summary>Puts the pieces where they belong (after spawning, loading, a gravship landing) and removes wrong ones.</summary>
        void EnsureParts()
        {
            if (!Spawned || BeingTransportedOnGravship) return;
            foreach (IntVec3 c in this.OccupiedRect())
            {
                if (!c.InBounds(Map)) continue;
                ThingDef want = PartAt(c);
                Building_HangarPart have = null;
                foreach (Thing t in c.GetThingList(Map).ToList())
                {
                    var p = t as Building_HangarPart;
                    if (p == null) continue;
                    if (p.def == want && have == null) have = p;
                    else p.Destroy();
                }
                if (want == null) continue;
                if (have == null)
                {
                    have = (Building_HangarPart)ThingMaker.MakeThing(want);
                    have.SetFactionDirect(Faction);
                    GenSpawn.Spawn(have, c, Map, WipeMode.VanishOrMoveAside);
                }
                have.Claim();
            }
            FreeMisplacedItems();
        }

        /// <summary>Orders from before the hitboxes: pieces already delivered to a spot that is no longer a delivery spot can be picked up again.</summary>
        void FreeMisplacedItems()
        {
            if (order == null) return;
            List<ThingDef> req = order.RequiredItems;
            foreach (IntVec3 c in this.OccupiedRect().ExpandedBy(2).ClipInsideMap(Map))
                foreach (Thing t in c.GetThingList(Map))
                {
                    if (t.def.category != ThingCategory.Item || !req.Contains(t.def) || IsDelivered(t)) continue;
                    var cf = t.TryGetComp<CompForbiddable>();
                    if (cf != null && cf.Forbidden && this.OccupiedRect().ExpandedBy(2).Contains(c)) cf.Forbidden = false;
                }
        }

        /// <summary>This thing lies on the delivery spot of a piece it is needed for.</summary>
        public bool IsDelivered(Thing t)
        {
            if (order == null) return false;
            List<ThingDef> req = order.RequiredItems;
            for (int i = 0; i < req.Count; i++) if (req[i] == t.def && SlotCell(i) == t.Position) return true;
            return false;
        }

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            slotCells = null;
            LongEventHandler.ExecuteWhenFinished(() => { if (Spawned) EnsureParts(); });
        }

        public override void DeSpawn(DestroyMode mode = DestroyMode.Vanish)
        {
            // a gravship flight (WillReplace) carries the pieces along itself; anything else takes them away with the hangar
            if (Spawned && mode != DestroyMode.WillReplace)
            {
                var parts = new List<Thing>();
                foreach (IntVec3 c in this.OccupiedRect())
                    if (c.InBounds(Map)) parts.AddRange(c.GetThingList(Map).Where(t => t is Building_HangarPart));
                foreach (Thing t in parts) if (!t.Destroyed) t.Destroy();
            }
            base.DeSpawn(mode);
        }

        List<IntVec3> slotCells;                             // delivery spots: the two apron rows / columns without the solid and cover cells

        List<IntVec3> SlotCells
        {
            get
            {
                if (slotCells != null && slotCells.Count > 0) return slotCells;
                slotCells = new List<IntVec3>();
                CellRect r = this.OccupiedRect();
                if (KnightFacing == Rot4.West || KnightFacing == Rot4.East)
                {
                    for (int col = 0; col < 2; col++)
                        for (int z = r.minZ; z <= r.maxZ; z++) Add(new IntVec3(KnightFacing == Rot4.West ? r.minX + col : r.maxX - col, Position.y, z));
                }
                else
                    for (int row = 0; row < 2; row++)
                        for (int x = r.minX; x <= r.maxX; x++) Add(new IntVec3(x, Position.y, r.minZ + row));
                return slotCells;
            }
        }

        void Add(IntVec3 c) { if (PartAt(c) == null) slotCells.Add(c); }
    }
}
