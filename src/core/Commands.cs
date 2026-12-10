using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerK
{
    using Obj = Dictionary<string, object>;

    /// <summary>Commands sent by the panel. Always called on the Unity main thread.</summary>
    public static class Commands
    {
        public static object Execute(string cmd, Args a, WsClient client)
        {
            if (cmd == "ping") return "pong";
            if (cmd.StartsWith("mj.")) return MechJebLink.Execute(cmd, a, ActiveVessel(), client);

            switch (cmd)
            {
                case "node.add": return NodeAdd(a);
                case "node.set": return NodeSet(a);
                case "node.nudge": return NodeNudge(a);
                case "node.snap": return NodeSnap(a);
                case "node.remove": GetNode(a).RemoveSelf(); return null;
                case "node.clear": return NodeClear();
                case "node.pauseBefore": return PauseBeforeNode(a);
                case "plan.operations": return Planner.Describe();
                case "plan.make": return PlanNative(a, client);
                case "exec.start": return ExecuteNodes(a.Bool("all"), client);
                case "exec.abort": return ExecAbort(client);
                case "exec.autowarp": return ExecAutowarp(a, client);
                case "target.list": return TargetList();
                case "target.set": return TargetSet(a);
                case "target.clear": FlightGlobals.fetch.SetVesselTarget(null, true); return null;
                case "vessel.switch": return VesselSwitch(a);
                case "vessel.fly": return VesselFly(a);
                case "map.show": return MapShow(a);
                case "saves.list": return Saves.List();
                case "saves.load": return Saves.Load(a);
                case "alarm.add": return AlarmClock.Add(a);
                case "alarm.remove": return AlarmClock.Remove(a);
                case "body.list": return BodyList();
                case "map.focus": return MapFocus(a);
                case "warp.to": return WarpTo(a.Double("ut"));
                case "warp.toNode": return WarpTo(GetNode(a).UT - a.Double("lead", 60));
                case "warp.cancel": return WarpCancel();
            }
            throw new CommandException("Unknown command: " + cmd);
        }

        public static Vessel ActiveVessel()
        {
            if (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready ||
                FlightGlobals.ActiveVessel == null)
                throw new CommandException("No active vessel");
            return FlightGlobals.ActiveVessel;
        }

        // ------------------------------------------------------------ maneuver nodes

        static PatchedConicSolver Solver()
        {
            PatchedConicSolver solver = ActiveVessel().patchedConicSolver;
            if (solver == null)
                throw new CommandException("Maneuver nodes are not available for this vessel");
            return solver;
        }

        static ManeuverNode GetNode(Args a)
        {
            PatchedConicSolver solver = Solver();
            int i = a.Int("index");
            if (i < 0 || i >= solver.maneuverNodes.Count)
                throw new CommandException("No maneuver node " + (i + 1));
            return solver.maneuverNodes[i];
        }

        static void Apply(ManeuverNode node, Vector3d dv, double ut)
        {
            double now = Planetarium.GetUniversalTime();
            if (ut < now + 1) ut = now + 1;
            node.DeltaV = dv;
            node.UT = ut;
            node.solver.UpdateFlightPlan();
            // Keep the in-game gizmo, if it is open, in sync with the new values.
            if (node.attachedGizmo != null)
            {
                node.attachedGizmo.DeltaV = dv;
                node.attachedGizmo.UT = ut;
            }
        }

        /// <summary>Time of the next apoapsis/periapsis on an orbit, at or after 'after'.</summary>
        static double ApsisTime(Orbit o, string which, double after)
        {
            bool ap = which == "ap";
            if (!ap && which != "pe") throw new CommandException("Unknown point: " + which);
            if (ap && o.eccentricity >= 1) throw new CommandException("Orbit has no apoapsis");
            double ut = o.GetUTforTrueAnomaly(ap ? Math.PI : 0, 0);
            if (o.eccentricity < 1)
            {
                double period = o.period;
                ut += Math.Ceiling((after - ut) / period) * period;
            }
            else if (ut < after)
            {
                throw new CommandException("Periapsis has already been passed");
            }
            if (o.patchEndTransition != Orbit.PatchTransitionType.FINAL && ut > o.EndUT)
                throw new CommandException("That point is after the vessel leaves this orbit");
            return ut;
        }

        static object NodeAdd(Args a)
        {
            PatchedConicSolver solver = Solver();
            Vessel v = ActiveVessel();
            double now = Planetarium.GetUniversalTime();
            double ut;
            string at = a.String("at", "time");
            if (at == "time") ut = a.Has("ut") ? a.Double("ut") : now + a.Double("in", 600);
            else ut = ApsisTime(v.orbit, at, now + 1);
            if (ut < now + 1) ut = now + 1;

            ManeuverNode node = solver.AddManeuverNode(ut);
            Apply(node, new Vector3d(a.Double("radial"), a.Double("normal"),
                a.Double("prograde")), ut);
            return new Obj { { "index", solver.maneuverNodes.IndexOf(node) } };
        }

        static object NodeSet(Args a)
        {
            ManeuverNode node = GetNode(a);
            Vector3d dv = node.DeltaV;
            Apply(node, new Vector3d(a.Double("radial", dv.x), a.Double("normal", dv.y),
                a.Double("prograde", dv.z)), a.Double("ut", node.UT));
            return null;
        }

        static object NodeNudge(Args a)
        {
            ManeuverNode node = GetNode(a);
            Vector3d dv = node.DeltaV;
            Apply(node, new Vector3d(dv.x + a.Double("radial"), dv.y + a.Double("normal"),
                dv.z + a.Double("prograde")), node.UT + a.Double("ut"));
            return null;
        }

        static object NodeSnap(Args a)
        {
            ManeuverNode node = GetNode(a);
            if (node.patch == null) throw new CommandException("Node has no orbit");
            double after = Math.Max(Planetarium.GetUniversalTime() + 1, node.patch.StartUT);
            Apply(node, node.DeltaV, ApsisTime(node.patch, a.String("to"), after));
            return null;
        }

        static object NodeClear()
        {
            PatchedConicSolver solver = Solver();
            for (int i = solver.maneuverNodes.Count - 1; i >= 0; i--)
                solver.maneuverNodes[i].RemoveSelf();
            return null;
        }

        // ------------------------------------------------------- planning and burning

        // Burns are flown by MechJeb when the vessel has it, and by KerK's own
        // simple executor otherwise. The panel does not need to know which.

        static Args MechJebArgs(string key, object value)
        {
            return new Args(new Obj { { key, value } });
        }

        static object ExecuteNodes(bool all, WsClient client)
        {
            Vessel v = ActiveVessel();
            if (MechJebLink.AvailableFor(v))
                return MechJebLink.Execute("mj.execute", MechJebArgs("all", all), v, client);
            Executor.Start(v, all);
            return null;
        }

        static object ExecAbort(WsClient client)
        {
            Executor.Abort();
            Vessel v = ActiveVessel();
            if (MechJebLink.AvailableFor(v)) MechJebLink.Execute("mj.abort", MechJebArgs("all", false), v, client);
            return null;
        }

        static object ExecAutowarp(Args a, WsClient client)
        {
            Executor.Autowarp = a.Bool("on");
            // The panel also sends its remembered choice when it connects, which
            // can be outside a flight: then there is no MechJeb to tell.
            Vessel v = HighLogic.LoadedSceneIsFlight ? FlightGlobals.ActiveVessel : null;
            if (MechJebLink.AvailableFor(v))
                MechJebLink.Execute("mj.autowarp", MechJebArgs("on", Executor.Autowarp), v, client);
            return null;
        }

        static object PlanNative(Args a, WsClient client)
        {
            var result = (Obj)Planner.Plan(ActiveVessel(), a);
            if (a.Bool("execute")) ExecuteNodes((int)result["nodes"] > 1, client);
            return result;
        }

        /// <summary>Telemetry: who flies the burns, and what it is doing.</summary>
        public static object ExecStatus(Vessel v)
        {
            if (!MechJebLink.AvailableFor(v)) return Executor.Status();
            var mj = (Obj)MechJebLink.Status(v);
            return new Obj
            {
                { "by", "MechJeb" },
                { "executing", mj["executing"] },
                { "state", mj["state"] },
                { "autowarp", mj["autowarp"] },
                { "message", null },
            };
        }

        // -------------------------------------------------------------------- target

        static object TargetList()
        {
            Vessel active = ActiveVessel();
            var bodies = new List<object>();
            foreach (CelestialBody b in FlightGlobals.Bodies)
            {
                bodies.Add(new Obj
                {
                    { "name", b.bodyName },
                    { "parent", b.referenceBody != null && b.referenceBody != b
                        ? b.referenceBody.bodyName
                        : null },
                });
            }
            var vessels = new List<object>();
            foreach (Vessel v in FlightGlobals.Vessels)
            {
                if (v == active || v.vesselType == VesselType.Debris ||
                    v.vesselType == VesselType.Flag || v.vesselType == VesselType.EVA ||
                    v.vesselType == VesselType.SpaceObject ||
                    v.vesselType == VesselType.Unknown)
                    continue;
                vessels.Add(new Obj
                {
                    { "id", v.id.ToString() },
                    { "name", v.vesselName },
                    { "type", v.vesselType.ToString() },
                    { "body", v.mainBody.bodyName },
                });
            }
            return new Obj { { "bodies", bodies }, { "vessels", vessels } };
        }

        static object TargetSet(Args a)
        {
            Vessel active = ActiveVessel();
            ITargetable target = null;
            if (a.String("kind") == "body")
            {
                string name = a.String("name");
                foreach (CelestialBody b in FlightGlobals.Bodies)
                    if (b.bodyName == name) target = b;
                if (ReferenceEquals(target, active.mainBody))
                    throw new CommandException("Cannot target the body you are orbiting");
            }
            else
            {
                string id = a.String("id");
                foreach (Vessel v in FlightGlobals.Vessels)
                    if (v != active && v.id.ToString() == id) target = v;
            }
            if (target == null) throw new CommandException("Target not found");
            // Past the game's input locks (pause menu, mod windows under the mouse):
            // this is a deliberate command, not a stray click in the game window.
            FlightGlobals.fetch.SetVesselTarget(target, true);
            return null;
        }

        // ------------------------------------------------------------ nearby vessels

        static object VesselSwitch(Args a)
        {
            Vessel active = ActiveVessel();
            string id = a.String("id");
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == active || v == null || !v.loaded || v.id.ToString() != id) continue;
                FlightGlobals.ForceSetActiveVessel(v);
                return null;
            }
            throw new CommandException("That vessel is no longer in range");
        }

        /// <summary>Scenes from which the game itself lets you pick a vessel to fly.</summary>
        public static bool CanFlyVessels
        {
            get
            {
                return HighLogic.CurrentGame != null &&
                       (HighLogic.LoadedScene == GameScenes.SPACECENTER ||
                        HighLogic.LoadedScene == GameScenes.TRACKSTATION);
            }
        }

        /// <summary>Goes and flies a vessel, from flight, space center or tracking station.</summary>
        static object VesselFly(Args a)
        {
            bool flying = HighLogic.LoadedSceneIsFlight && FlightGlobals.ready;
            if (!flying && !CanFlyVessels)
                throw new CommandException("Not possible from this scene");
            string id = a.String("id");
            List<Vessel> vessels = FlightGlobals.Vessels;
            for (int i = 0; i < vessels.Count; i++)
            {
                if (vessels[i] == null || vessels[i].id.ToString() != id) continue;
                if (flying)
                {
                    // The game checks that the current vessel can be left, says why
                    // not on screen, and loads the other one if it is far away.
                    if (vessels[i] != FlightGlobals.ActiveVessel &&
                        !FlightGlobals.SetActiveVessel(vessels[i]))
                        throw new CommandException(
                            "The game did not allow the switch right now");
                    return null;
                }
                // The same steps as the game's own "Fly" buttons.
                GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                FlightDriver.StartAndFocusVessel("persistent", i);
                return null;
            }
            throw new CommandException("That vessel no longer exists");
        }

        // ----------------------------------------------------------------- map view

        // A body to focus on once the map is up: opening the map view takes a few
        // frames, and going to the tracking station is a scene change.
        const string VesselFocus = "\n vessel"; // no body has this name
        static string pendingFocus;
        static float pendingUntil;
        static float pendingReadySince = -1;

        /// <summary>
        /// Shows a body in the map: opens the map view when flying, or the tracking
        /// station from the space center.
        /// </summary>
        static object MapShow(Args a)
        {
            // kind 'vessel' shows the vessel being flown instead of a body.
            bool vessel = a.Has("kind") && a.String("kind") == "vessel";
            string name = vessel ? VesselFocus : a.String("name");
            if (vessel) ActiveVessel();
            else if (FindBody(name) == null) throw new CommandException("Unknown body " + name);
            float wait = 10;
            if (HighLogic.LoadedScene == GameScenes.SPACECENTER && HighLogic.CurrentGame != null)
            {
                GamePersistence.SaveGame("persistent", HighLogic.SaveFolder, SaveMode.OVERWRITE);
                HighLogic.LoadScene(GameScenes.TRACKSTATION);
                wait = 120;
            }
            else if (HighLogic.LoadedScene == GameScenes.FLIGHT)
            {
                ActiveVessel();
                if (!MapView.MapIsEnabled) MapView.EnterMapView();
            }
            else if (HighLogic.LoadedScene != GameScenes.TRACKSTATION)
            {
                throw new CommandException("There is no map in this scene");
            }
            pendingFocus = name;
            pendingUntil = Time.realtimeSinceStartup + wait;
            pendingReadySince = -1;
            return null;
        }

        /// <summary>Called every frame, also while the game is paused.</summary>
        public static void Tick()
        {
            PauseTick();
            FocusTick();
            Executor.Tick();
        }

        // ------------------------------------------------------ pause before node

        const double PauseLead = 60; // seconds before the node
        // Warp is taken down so that the last stretch at each rate lasts about
        // this long in real time; the pause then lands within a frame of its mark.
        const double WarpDownSeconds = 1;

        static Guid pauseVessel = Guid.Empty;

        /// <summary>Whether the game will be paused ahead of the active vessel's next node.</summary>
        public static bool PauseBeforeNodeArmed
        {
            get
            {
                return pauseVessel != Guid.Empty && FlightGlobals.ActiveVessel != null &&
                       FlightGlobals.ActiveVessel.id == pauseVessel;
            }
        }

        static object PauseBeforeNode(Args a)
        {
            if (!a.Bool("on")) { pauseVessel = Guid.Empty; return null; }
            PatchedConicSolver solver = Solver();
            if (solver.maneuverNodes.Count == 0) throw new CommandException("No maneuver node");
            if (solver.maneuverNodes[0].UT - PauseLead <= Planetarium.GetUniversalTime())
                throw new CommandException("The node is less than a minute away");
            pauseVessel = ActiveVessel().id;
            return null;
        }

        static void PauseTick()
        {
            if (pauseVessel == Guid.Empty) return;
            if (!HighLogic.LoadedSceneIsFlight) { pauseVessel = Guid.Empty; return; }
            if (!FlightGlobals.ready || FlightDriver.Pause) return;
            Vessel v = FlightGlobals.ActiveVessel;
            // Given up when the vessel or its node is gone.
            if (v == null || v.id != pauseVessel || v.patchedConicSolver == null ||
                v.patchedConicSolver.maneuverNodes.Count == 0)
            {
                pauseVessel = Guid.Empty;
                return;
            }
            double remaining = v.patchedConicSolver.maneuverNodes[0].UT - PauseLead -
                               Planetarium.GetUniversalTime();
            TimeWarp warp = TimeWarp.fetch;
            if (remaining <= 0)
            {
                pauseVessel = Guid.Empty;
                if (warp != null)
                {
                    warp.CancelAutoWarp();
                    TimeWarp.SetRate(0, true);
                }
                FlightDriver.SetPause(true, true);
                return;
            }
            if (warp == null || TimeWarp.WarpMode != TimeWarp.Modes.HIGH) return;
            // The fastest rate that does not overshoot.
            int index = TimeWarp.CurrentRateIndex;
            int wanted = index;
            while (wanted > 0 && warp.warpRates[wanted] * WarpDownSeconds > remaining) wanted--;
            if (wanted < index)
            {
                warp.CancelAutoWarp();
                TimeWarp.SetRate(wanted, true);
            }
        }

        static void FocusTick()
        {
            if (pendingFocus == null) return;
            float now = Time.realtimeSinceStartup;
            if (now > pendingUntil) { pendingFocus = null; return; }
            bool ready = MapView.MapIsEnabled && PlanetariumCamera.fetch != null &&
                (HighLogic.LoadedScene == GameScenes.TRACKSTATION ||
                 (HighLogic.LoadedSceneIsFlight && FlightGlobals.ready));
            if (!ready) { pendingReadySince = -1; return; }
            // Let the map settle first; it picks its own focus when it opens.
            if (pendingReadySince < 0) pendingReadySince = now;
            if (now - pendingReadySince < 0.5f) return;
            string name = pendingFocus;
            pendingFocus = null;
            MapObject target = null;
            if (name == VesselFocus)
            {
                if (FlightGlobals.ActiveVessel != null) target = FlightGlobals.ActiveVessel.mapObject;
            }
            else
            {
                CelestialBody body = FindBody(name);
                if (body != null) target = body.MapObject;
            }
            if (target != null) PlanetariumCamera.fetch.SetTarget(target);
        }

        static CelestialBody FindBody(string name)
        {
            foreach (CelestialBody b in FlightGlobals.Bodies)
                if (b.bodyName == name) return b;
            return null;
        }

        /// <summary>The star(s) with planets and moons nested, each level by orbit size.</summary>
        static object BodyList()
        {
            // Asked for as soon as a panel connects, which can be while the game loads.
            if (FlightGlobals.fetch == null) throw new CommandException("The game is still loading");
            var roots = new List<object>();
            foreach (CelestialBody b in FlightGlobals.Bodies)
                if (b.referenceBody == null || b.referenceBody == b) roots.Add(BodyNode(b));
            return roots;
        }

        static Obj BodyNode(CelestialBody body)
        {
            var children = new List<CelestialBody>();
            foreach (CelestialBody b in FlightGlobals.Bodies)
                if (b != body && b.referenceBody == body) children.Add(b);
            children.Sort((x, y) => x.orbit.semiMajorAxis.CompareTo(y.orbit.semiMajorAxis));
            var list = new List<object>();
            foreach (CelestialBody b in children) list.Add(BodyNode(b));
            return new Obj { { "name", body.bodyName }, { "children", list } };
        }

        static object MapFocus(Args a)
        {
            if (!MapView.MapIsEnabled || PlanetariumCamera.fetch == null)
                throw new CommandException("Open the map view in the game first");
            MapObject target = null;
            if (a.String("kind") == "vessel")
            {
                target = ActiveVessel().mapObject;
            }
            else
            {
                string name = a.String("name");
                foreach (CelestialBody b in FlightGlobals.Bodies)
                    if (b.bodyName == name) target = b.MapObject;
            }
            if (target == null) throw new CommandException("Nothing to focus on");
            PlanetariumCamera.fetch.SetTarget(target);
            return null;
        }

        // ---------------------------------------------------------------------- warp

        static object WarpTo(double ut)
        {
            if (HighLogic.CurrentGame == null || TimeWarp.fetch == null)
                throw new CommandException("Time warp is not available here");
            if (ut <= Planetarium.GetUniversalTime())
                throw new CommandException("That time has already passed");
            TimeWarp.fetch.WarpTo(ut);
            return null;
        }

        static object WarpCancel()
        {
            TimeWarp.fetch.CancelAutoWarp();
            TimeWarp.SetRate(0, false);
            return null;
        }
    }
}
