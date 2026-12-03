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
    /// FEWER BUTTONS (user 2026-12-03: 'how can we clean up the ui for some of these knights'). A Knight's buttons are gathered into menus:
    ///  - REACTOR &amp; CREW: Overload reactor, Abandon Knight (the countdown's 'Abort overload' stays its own button - it is urgent)
    ///  - SYSTEMS: Searchlight, Sound war horn, Rocket system, Align weapons
    ///  - DEV: buttons only with the mod setting 'Dev buttons' (and Dev mode).
    /// A group with a single button left shows that button as it is. Done last, over every other mod's and our own GetGizmos patches.
    /// </summary>
    [HarmonyPatch(typeof(VehiclePawn), nameof(VehiclePawn.GetGizmos))]
    public static class Patch_KnightGizmoGroups
    {
        static readonly string[] Reactor = { "Overload reactor", "Abandon Knight", "Climbing out..." };
        static readonly string[] Systems = { "Searchlight", "Sound war horn", "Rocket system", "Align weapons" };

        [HarmonyPriority(Priority.Last)]
        static void Postfix(VehiclePawn __instance, ref IEnumerable<Gizmo> __result)
        {
            if (__instance == null || KnightLoadout.ClassFor(__instance.VehicleDef) == null) return;
            __result = Group(__result.ToList());
        }

        static string Key(Gizmo g) { return (g as Command)?.defaultLabel ?? ""; }

        static IEnumerable<Gizmo> Group(List<Gizmo> all)
        {
            bool dev = Prefs.DevMode && LIKMod.I != null && LIKMod.I.devButtons;
            var reactor = new List<Command>(); var systems = new List<Command>();
            int reactorAt = -1, systemsAt = -1;
            var keep = new List<Gizmo>();
            foreach (Gizmo g in all)
            {
                string k = Key(g);
                if (k.StartsWith("DEV:") && !dev) continue;
                if (Reactor.Contains(k)) { if (reactorAt < 0) reactorAt = keep.Count; reactor.Add((Command)g); continue; }
                if (Systems.Contains(k)) { if (systemsAt < 0) systemsAt = keep.Count; systems.Add((Command)g); continue; }
                keep.Add(g);
            }
            // put each menu where its first button was (later index first so the earlier stays right)
            var inserts = new List<KeyValuePair<int, Gizmo>>();
            if (reactor.Count > 0) inserts.Add(new KeyValuePair<int, Gizmo>(reactorAt, Menu("Reactor & crew", "The pilot's last resorts", reactor)));
            if (systems.Count > 0) inserts.Add(new KeyValuePair<int, Gizmo>(systemsAt, Menu("Systems", "The Knight's other systems", systems)));
            foreach (var kv in inserts.OrderByDescending(x => x.Key)) keep.Insert(Mathf.Min(kv.Key, keep.Count), kv.Value);
            return keep;
        }

        static Gizmo Menu(string label, string what, List<Command> cmds)
        {
            if (cmds.Count == 1) return cmds[0];
            return new Command_Action
            {
                defaultLabel = label,
                defaultDesc = what + ":\n" + string.Join("\n", cmds.Select(c => "- " + Line(c))),
                icon = cmds[0].icon,
                action = delegate
                {
                    var opts = new List<FloatMenuOption>();
                    foreach (Command c in cmds)
                    {
                        Command cc = c;
                        if (cc.Disabled) opts.Add(new FloatMenuOption(Line(cc) + " (" + (cc.disabledReason ?? "not now").TrimEnd('.') + ")", null));
                        else opts.Add(new FloatMenuOption(Line(cc), () => cc.ProcessInput(Event.current)));
                    }
                    Find.WindowStack.Add(new FloatMenu(opts));
                }
            };
        }

        static string Line(Command c)
        {
            var t = c as Command_Toggle;
            return t != null && t.isActive != null ? c.LabelCap + ": " + (t.isActive() ? "on" : "off") : c.LabelCap.ToString();
        }
    }
}
