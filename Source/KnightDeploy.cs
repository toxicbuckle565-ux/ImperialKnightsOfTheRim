using System.Collections.Generic;
using System.Linq;
using RimWorld;
using UnityEngine;
using Vehicles;
using Verse;

namespace LIK
{
    /// <summary>
    /// DECK PLACING + DEPLOY ARMIGERS (user 2026-11-30).
    ///  - Recovery: a Knight without a free bay is placed by the player on open gravship floor ("if there isnt space the player would have to
    ///    manually place the knight some place else"); chosen before launch, Place().
    ///  - Deploy: up to 3 (Thunderhawk) / 4 (Stormbird) Armigers "required to be lined up like how they are picked up to load up and then
    ///    shipped off to attack". Docked ones undock and walk into line on the deck; the craft clamps them, flies down and lowers them in the same
    ///    row (KnightThunderhawk.Leg.Deploy). Armigers are too light for the orbital drop, so this is their way into battle.
    /// The line-up itself is a RecoveryOrder on the ship's map with deployMap / deploySpots set.
    /// </summary>
    public static class KnightDeploy
    {
        public static int Fuel(bool storm) { return CostConfig.Fuel(storm ? 160 : 100); }      // at the cost level (2026-12-03)

        static void Reject(string s) { Messages.Message(s, MessageTypeDefOf.RejectInput, false); }

        // ------------------------------------------------------------ open gravship floor
        static bool OnDeck(IntVec3 c, Map map)
        {
            if (!ModsConfig.OdysseyActive) return false;
            foreach (Building_GravEngine e in map.listerBuildings.AllBuildingsColonistOfClass<Building_GravEngine>())
                if (e.ValidSubstructure.Contains(c)) return true;
            return false;
        }

        public static CellRect Rect(ThingDef d, IntVec3 c) { return GenAdj.OccupiedRect(c, Rot4.West, d.size); }

        /// <summary>Why a Knight cannot be set down here (null = it can).</summary>
        public static string DeckProblem(ThingDef d, IntVec3 c, Map map, List<CellRect> taken = null, List<VehiclePawn> ignore = null)
        {
            CellRect r = Rect(d, c);
            if (!r.InBounds(map)) return "Too close to the map edge";
            if (taken != null) foreach (CellRect t in taken) if (t.Overlaps(r)) return "Too close to another Knight";
            foreach (IntVec3 x in r)
            {
                if (x.Fogged(map)) return "Unexplored";
                if (!OnDeck(x, map)) return "Must be on gravship floor";
                if (x.Roofed(map)) return "Must not be roofed";
                TerrainDef ter = x.GetTerrain(map);
                if (ter == null || ter.passability == Traversability.Impassable) return "Cannot stand here";
                foreach (Thing t in x.GetThingList(map))
                {
                    if (t is VehiclePawn v) { if (ignore == null || !ignore.Contains(v)) return v.LabelShortCap + " is in the way"; }
                    else if (t is Building_LandingPad || t is Building_ThunderhawkCraft) return "Keep the landing pad free";
                    else if (t is Building b && (b.def.passability != Traversability.Standable || b.def.IsEdifice())) return "Blocked by " + b.LabelShort;
                    else if (t is Skyfaller) return "Something is landing there";
                }
            }
            return null;
        }

        /// <summary>The nearest place to 'near' where it can be set down (its own spot was built over meanwhile).</summary>
        public static IntVec3 NearestDeck(ThingDef d, IntVec3 near, Map map)
        {
            foreach (IntVec3 c in GenRadial.RadialCellsAround(near, 24f, true))
                if (c.InBounds(map) && DeckProblem(d, c, map) == null) return c;
            return IntVec3.Invalid;
        }

        /// <summary>The player places 'n' Knights on the ship, one after another.</summary>
        public static void Place(Map ship, ThingDef d, int n, string what, System.Action<List<IntVec3>> done, System.Action cancelled)
        {
            GameComponent_LIKDeferred.Next(() =>
            {
                if (!Find.Maps.Contains(ship)) { cancelled?.Invoke(); return; }
                Current.Game.CurrentMap = ship;
                PlaceNext(ship, d, n, what, new List<IntVec3>(), done, cancelled);
            });
        }

        static void PlaceNext(Map ship, ThingDef d, int n, string what, List<IntVec3> spots, System.Action<List<IntVec3>> done, System.Action cancelled)
        {
            bool clicked = false;
            List<CellRect> taken = spots.Select(s => Rect(d, s)).ToList();
            IntVec3 last = IntVec3.Invalid; string lastP = null;
            System.Func<IntVec3, string> problem = c => { if (c != last) { last = c; lastP = DeckProblem(d, c, ship, taken); } return lastP; };
            var tp = new TargetingParameters { canTargetLocations = true, canTargetPawns = false, canTargetBuildings = false, canTargetItems = false };
            Find.Targeter.BeginTargeting(tp,
                lt =>
                {
                    clicked = true;
                    List<IntVec3> next = spots.ToList(); next.Add(lt.Cell);
                    if (next.Count < n) GameComponent_LIKDeferred.Next(() => PlaceNext(ship, d, n, what, next, done, cancelled));
                    else done(next);
                },
                lt =>
                {
                    foreach (CellRect t in taken) GenDraw.DrawFieldEdges(t.Cells.ToList(), new Color(0.55f, 0.9f, 1f));
                    if (lt.IsValid) GenDraw.DrawFieldEdges(Rect(d, lt.Cell).Cells.ToList(), problem(lt.Cell) == null ? Color.green : Color.red);
                },
                lt => lt.IsValid && problem(lt.Cell) == null, null,
                () => { if (!clicked) cancelled?.Invoke(); }, null, true,
                lt => { string p = lt.IsValid ? problem(lt.Cell) : null; Widgets.MouseAttachedLabel(what + (n > 1 ? " " + (spots.Count + 1) + "/" + n : "") + (p != null ? " - " + p : "")); });
        }

        // ------------------------------------------------------------ deploy
        public static Building_KnightHangar HangarOf(VehiclePawn v, Map ship)
        {
            return ship.listerBuildings.AllBuildingsColonistOfClass<Building_KnightHangar>().FirstOrDefault(h => h.StowedKnight == v);
        }

        /// <summary>Armigers on this ship: docked, or standing on it.</summary>
        public static List<VehiclePawn> Armigers(Map ship)
        {
            var l = ship.listerBuildings.AllBuildingsColonistOfClass<Building_KnightHangar>().Select(h => h.StowedKnight).Where(v => v != null).ToList();
            l.AddRange(ship.mapPawns.AllPawnsSpawned.OfType<VehiclePawn>().Where(v => v.Faction == Faction.OfPlayer));
            return l.Where(v => v.def.defName == "LIK_Armiger").Distinct().ToList();
        }

        public static string Blocked(VehiclePawn v, Map ship)
        {
            if (v.Destroyed || v.Dead) return "gone";
            if (ThunderhawkUtil.OrderOf(v) != null) return "already in line for a flight";
            if (!OrbitalDropUtil.HasPilot(v)) return "no pilot aboard";
            Building_KnightHangar h = HangarOf(v, ship);
            if (h != null) return h.UndockProblem();
            return v.Spawned && v.CanMoveFinal ? null : "cannot move";
        }

        /// <summary>The window's Begin: the line on deck, then the world tile, then the landing row.</summary>
        public static void Begin(Building_LandingPad pad, List<VehiclePawn> ks)
        {
            string why = Ready(pad, ks);
            if (why != null) { Reject(why); return; }
            Map ship = pad.Map;
            ThingDef d = ks[0].def;
            GameComponent_LIKDeferred.Next(() => Row(ship, ks, "Line up for loading",
                c => { foreach (IntVec3 s in ThunderhawkUtil.Spots(ks.Count, c, d)) { string p = DeckProblem(d, s, ship, null, ks); if (p != null) return p; } return null; },
                deck =>
                {
                    PlanetTileTarget(pad, ks, ThunderhawkUtil.Spots(ks.Count, deck, d));
                }, null));
        }

        static string Ready(Building_LandingPad pad, List<VehiclePawn> ks)
        {
            if (pad == null || !pad.Spawned) return "The landing pad is gone.";
            string no = pad.NotReady ?? pad.NoPilot;
            if (no != null) return "It cannot fly: " + no + ".";
            if (ks.Count == 0 || ks.Count > ThunderhawkUtil.Capacity(ks[0], pad.Craft.Storm)) return "Mark up to " + (pad.Craft.Storm ? 4 : 3) + " Armigers.";
            foreach (VehiclePawn v in ks) { string b = Blocked(v, pad.Map); if (b != null) return v.LabelShortCap + ": " + b + "."; }
            int fuel = Fuel(pad.Craft.Storm);
            if (pad.CraftThing.FuelLevel < fuel) return "Needs " + fuel + " promethium (" + pad.CraftThing.FuelLevel.ToString("F0") + " in the tank).";
            return null;
        }

        /// <summary>Picks the middle of a row of Armigers on a map.</summary>
        static void Row(Map map, List<VehiclePawn> ks, string what, System.Func<IntVec3, string> check, System.Action<IntVec3> done, System.Action cancelled)
        {
            Current.Game.CurrentMap = map;
            bool clicked = false;
            ThingDef d = ks[0].def;
            IntVec3 last = IntVec3.Invalid; string lastP = null;
            System.Func<IntVec3, string> problem = c => { if (c != last) { last = c; lastP = check(c); } return lastP; };
            var tp = new TargetingParameters { canTargetLocations = true, canTargetPawns = false, canTargetBuildings = false, canTargetItems = false };
            Find.Targeter.BeginTargeting(tp,
                lt => { clicked = true; IntVec3 c = lt.Cell; GameComponent_LIKDeferred.Next(() => done(c)); },
                lt =>
                {
                    if (!lt.IsValid) return;
                    Color col = problem(lt.Cell) == null ? Color.green : Color.red;
                    foreach (IntVec3 s in ThunderhawkUtil.Spots(ks.Count, lt.Cell, d)) GenDraw.DrawFieldEdges(Rect(d, s).Cells.ToList(), col);
                },
                lt => lt.IsValid && problem(lt.Cell) == null, null,
                () => { if (!clicked) cancelled?.Invoke(); }, null, true,
                lt => { string p = lt.IsValid ? problem(lt.Cell) : null; Widgets.MouseAttachedLabel(what + (p != null ? " - " + p : "")); });
        }

        static void PlanetTileTarget(Building_LandingPad pad, List<VehiclePawn> ks, List<IntVec3> deck)
        {
            OrbitalDropUtil.PickTile(pad.Map, "Deploy", map =>
            {
                OrbitalDropUtil.pendingMap = map;
                ThingDef d = ks[0].def;
                Current.Game.CurrentMap = map;
                CameraJumper.TryJump(map.Center, map);
                Row(map, ks, "Set the Armigers down here",
                    c => { foreach (IntVec3 s in ThunderhawkUtil.Spots(ks.Count, c, d)) { string p = GroundProblem(ks[0], map, s); if (p != null) return p; } return null; },
                    c =>
                    {
                        if (OrbitalDropUtil.pendingMap == map) OrbitalDropUtil.pendingMap = null;
                        if (Start(pad, ks, deck, map, ThunderhawkUtil.Spots(ks.Count, c, d), c.x >= map.Size.x / 2)) OrbitalDropUtil.KeepCamp();
                        else OrbitalDropUtil.CancelDrop(map);
                    },
                    () => { OrbitalDropUtil.CancelDrop(map); Reject("Deployment cancelled."); });
            });
        }

        static string GroundProblem(VehiclePawn v, Map map, IntVec3 c)
        {
            string p = OrbitalDropUtil.LandingProblem(v, map, c);
            if (p != null) return p;
            foreach (IntVec3 x in Rect(v.def, c))
            {
                if (x.Roofed(map)) return "Must be under open sky";
                foreach (Thing t in x.GetThingList(map))
                {
                    if (t is VehiclePawn) return t.LabelShortCap + " is in the way";
                    if (t is Building b && b.def.passability != Traversability.Standable) return "Blocked by " + b.LabelShort;
                }
            }
            return null;
        }

        static bool Start(Building_LandingPad pad, List<VehiclePawn> ks, List<IntVec3> deck, Map target, List<IntVec3> spots, bool west)
        {
            string why = Ready(pad, ks);
            if (why != null) { Reject(why); return false; }
            Map ship = pad.Map;
            foreach (VehiclePawn v in ks) HangarOf(v, ship)?.UndockForFlight();
            List<VehiclePawn> line = ks.Where(v => v.Spawned && v.Map == ship).OrderBy(v => v.Position.x).ToList();
            if (line.Count < ks.Count) { Reject("An Armiger could not leave its bay."); return false; }
            var o = new RecoveryOrder { craft = pad, knights = line, spots = deck, west = true, started = Find.TickManager.TicksGame, deploy = true, deployMap = target, deploySpots = spots, deployWest = west };
            ship.GetComponent<MapComponent_KnightRecovery>().orders.Add(o);
            for (int i = 0; i < line.Count; i++) { GameComponent_Seek.Instance?.Set(line[i], false); o.Send(i); }
            Current.Game.CurrentMap = ship;
            CameraJumper.TryJump(deck[0], ship);
            Messages.Message((line.Count == 1 ? line[0].LabelShortCap + " moves" : line.Count + " Armigers move") + " into line for loading.", line[0], MessageTypeDefOf.NeutralEvent, false);
            return true;
        }

        /// <summary>The flight arrives: an attack on a base that was not hostile yet makes its people hostile (as the orbital drop does).</summary>
        public static void Arrived(Map map)
        {
            try
            {
                if (map.Parent is RimWorld.Planet.Settlement st && st.Faction != null && st.Faction != Faction.OfPlayer)
                {
                    TaggedString label = "LetterLabelCaravanEnteredEnemyBase".Translate();
                    TaggedString text = ("Armigers are being landed at " + st.Label + ".").CapitalizeFirst();
                    RimWorld.Planet.SettlementUtility.AffectRelationsOnAttacked(st, ref text);
                    Find.LetterStack.ReceiveLetter(label, text, LetterDefOf.NeutralEvent, new LookTargets(st), st.Faction);
                }
                else if (map.Parent is RimWorld.Planet.Site site && site.Faction != null && site.Faction != Faction.OfPlayer && site.MainSitePartDef.considerEnteringAsAttack && !site.Faction.HostileTo(Faction.OfPlayer))
                    Faction.OfPlayer.TryAffectGoodwillWith(site.Faction, Faction.OfPlayer.GoodwillToMakeHostile(site.Faction), true, true, HistoryEventDefOf.AttackedSettlement);
            }
            catch (System.Exception e) { Log.Warning("[LIK] deploy: " + e.Message); }
        }
    }

    public partial class Building_KnightHangar
    {
        /// <summary>Why the docked Knight cannot step out now (null = it can).</summary>
        public string UndockProblem() { return StowedKnight == null ? "not docked" : BayBlocked() ?? KnightSpotBlocked(StowedKnight.VehicleDef); }
        public void UndockForFlight() { if (UndockProblem() == null) Release(false); }
    }

    /// <summary>"Deploy Armigers": which ones.</summary>
    public class Dialog_DeployArmigers : Window
    {
        readonly Building_LandingPad pad;
        readonly List<VehiclePawn> all;
        readonly List<VehiclePawn> chosen = new List<VehiclePawn>();
        Vector2 scroll;
        const float RowH = 84f;
        int Cap { get { return pad.Craft != null && pad.Craft.Storm ? 4 : 3; } }
        public override Vector2 InitialSize { get { return CogUI.FrameReady ? new Vector2(1000f, 760f) : new Vector2(620f, 560f); } }
        protected override float Margin { get { return CogUI.FrameReady ? 0f : base.Margin; } }
        public override void PreOpen() { base.PreOpen(); CogWindow.Setup(this); }

        public Dialog_DeployArmigers(Building_LandingPad pad)
        {
            this.pad = pad;
            all = KnightDeploy.Armigers(pad.Map);
            foreach (VehiclePawn v in all) if (chosen.Count < Cap && KnightDeploy.Blocked(v, pad.Map) == null) chosen.Add(v);
            doCloseX = true; forcePause = true; absorbInputAroundWindow = true; closeOnClickedOutside = false;
        }

        public override void DoWindowContents(Rect inRect)
        {
            if (pad.Craft == null) { Close(); return; }
            bool go;
            if (CogUI.FrameReady)
            {
                Rect S = CogUI.MachineBack(inRect);
                GUI.BeginGroup(S);
                Rect R = new Rect(0f, 0f, S.width, S.height);
                float y = CogUI.Header(R, "FABRICATUM ++ LANDING PAD // DEPLOY ARMIGERS", "DESCENSUS.V1");
                CogUI.Label(new Rect(12f, y, R.width - 24f, 20f), "1. MARK UP TO " + Cap + "    2. PICK THE LINE ON DECK    3. PICK THE WORLD TILE    4. PICK WHERE THEY ARE SET DOWN", CogUI.G2, 12, false, TextAnchor.UpperLeft, false, true);
                CogUI.Label(new Rect(12f, y + 24f, R.width - 24f, 20f), chosen.Count + " / " + Cap + " MARKED    " + KnightDeploy.Fuel(pad.Craft.Storm) + " PROMETHIUM (" + pad.CraftThing.FuelLevel.ToString("F0") + " IN THE TANK)    LINE: " + chosen.Count * 4 + " x 4 CELLS OF OPEN DECK", CogUI.G3, 13, false, TextAnchor.UpperLeft, false, true);
                List(new Rect(12f, y + 52f, R.width - 24f, R.height - y - 64f));
                GUI.EndGroup();
                CogUI.MachineFront(inRect);
                Rect f = CogUI.FrameOf(inRect);
                go = CogUI.Key(new Rect(f.xMax - 480f, inRect.height - 78f, 280f, 56f), chosen.Count == 0 ? "MARK ARMIGERS" : "PICK THE LINE", true);
                if (CogUI.Key(new Rect(f.xMax - 190f, inRect.height - 78f, 170f, 56f), "CANCEL", false)) { Close(); return; }
            }
            else
            {
                Widgets.Label(new Rect(0f, 0f, inRect.width, 28f), "Deploy Armigers (" + chosen.Count + " / " + Cap + ")");
                List(new Rect(0f, 34f, inRect.width, inRect.height - 84f));
                go = Widgets.ButtonText(new Rect(inRect.width - 200f, inRect.height - 40f, 200f, 38f), "Pick the line");
            }
            if (!go) return;
            if (chosen.Count == 0) { Messages.Message("Mark at least one Armiger.", MessageTypeDefOf.RejectInput, false); return; }
            List<VehiclePawn> ks = chosen.ToList();
            Close();
            KnightDeploy.Begin(pad, ks);
        }

        void List(Rect o)
        {
            if (all.Count == 0) CogUI.Label(o, "NO ARMIGER IS ON THIS SHIP.", CogUI.RED, 15, true, TextAnchor.MiddleCenter);
            Rect view = new Rect(0f, 0f, o.width - 18f, Mathf.Max(o.height - 4f, all.Count * (RowH + 6f)));
            Widgets.BeginScrollView(o, ref scroll, view);
            for (int i = 0; i < all.Count; i++)
            {
                VehiclePawn v = all[i];
                Rect r = new Rect(0f, i * (RowH + 6f), view.width, RowH);
                string why = KnightDeploy.Blocked(v, pad.Map);
                bool on = chosen.Contains(v);
                if (on && why != null) { chosen.Remove(v); on = false; }
                CogUI.Fill(r, on ? CogUI.PANEL_SEL : CogUI.PANEL);
                CogUI.Border(r, on ? CogUI.G4 : Mouse.IsOver(r) ? CogUI.G3 : CogUI.G1, on ? 2f : 1f);
                if (v.def.uiIcon != null) GUI.DrawTexture(new Rect(r.x + 6f, r.y + 6f, RowH - 12f, RowH - 12f), v.def.uiIcon, ScaleMode.ScaleToFit);
                float x = r.x + RowH + 6f;
                CogUI.Label(new Rect(x, r.y + 10f, 400f, 24f), v.LabelShortCap.ToUpperInvariant(), why == null ? CogUI.G4 : CogUI.G2, 18, true);
                CogUI.Label(new Rect(x, r.y + 34f, 500f, 18f), KnightDeploy.HangarOf(v, pad.Map) != null ? "DOCKED" : "ON DECK", CogUI.G2, 12);
                CogUI.Label(new Rect(x, r.y + 54f, 520f, 22f), why != null ? why.ToUpperInvariant() : "PILOT: " + string.Join(", ", TollUtil.Pilots(v).Select(p => p.LabelShort)).ToUpperInvariant(), why != null ? CogUI.RED : CogUI.G3, 13);
                if (why == "no pilot aboard" && KnightDeploy.HangarOf(v, pad.Map) != null)
                {
                    if (CogUI.Button(new Rect(r.xMax - 170f, r.center.y - 15f, 158f, 30f), "Choose pilot")) ChoosePilot(v);
                    continue;
                }
                if (why != null) continue;
                bool was = on;
                CogUI.Check(new Rect(r.xMax - 150f, r.center.y - 14f, 138f, 28f), on ? "MARKED" : "MARK", ref on);
                if (on == was) continue;
                if (!on) chosen.Remove(v);
                else if (chosen.Count < Cap) chosen.Add(v);
                else Messages.Message("This craft carries up to " + Cap + ".", MessageTypeDefOf.RejectInput, false);
            }
            Widgets.EndScrollView();
        }

        /// <summary>A docked Armiger without a pilot: a free colonist on this ship boards from the gantry (as in the drop window).</summary>
        void ChoosePilot(VehiclePawn v)
        {
            VehicleRoleHandler seat = Dialog_KnightDrop.PilotSeat(v);
            if (seat == null) return;
            var opts = new List<FloatMenuOption>();
            foreach (Pawn p in pad.Map.mapPawns.FreeColonistsSpawned)
            {
                string why = BoardReasons.Why(seat, p) ?? (seat.CanOperateRole(p) ? null : p.LabelShortCap + " cannot take the pilot seat");
                if (why != null) { opts.Add(new FloatMenuOption(p.LabelShortCap + ": " + why, null)); continue; }
                Pawn pilot = p;
                opts.Add(new FloatMenuOption(p.LabelShortCap, () => Dialog_KnightDrop.Board(v, seat, pilot)));
            }
            if (opts.Count == 0) opts.Add(new FloatMenuOption("No free colonists on this ship", null));
            Find.WindowStack.Add(new FloatMenu(opts));
        }
    }
}
