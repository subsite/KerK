using System;
using System.Collections.Generic;

namespace KerK
{
    using Obj = Dictionary<string, object>;

    /// <summary>
    /// KerK's own node executor, for a game without MechJeb. It is a simple one:
    /// the stock SAS holds the maneuver direction, the burn is centred on the node
    /// and the throttle is eased off at the end. It does not stage: when the
    /// running engines stop, it stops and says so.
    /// </summary>
    public static class Executor
    {
        enum State { Idle, Align, Warp, Lead, Burn }

        const double AlignedDegrees = 3;    // close enough to start the burn
        const double OffCourseDegrees = 12; // too far off to keep burning
        const double WarpMargin = 12;       // seconds before the burn that warp ends
        const double DoneSpeed = 0.05;      // m/s left that counts as finished
        const double StandardGravity = 9.80665;
        const VesselAutopilot.AutopilotMode Maneuver = VesselAutopilot.AutopilotMode.Maneuver;

        /// <summary>Warp to just before the burn once the vessel points the right way.</summary>
        public static bool Autowarp = true;

        static State state = State.Idle;
        static Guid vesselId;
        static bool allNodes;
        static bool warpAsked;
        static Vector3d burnDirection;
        static double leastLeft;
        static string message;

        // Watching whether the vessel really turns towards the burn direction.
        const double StuckSeconds = 20;   // this long without getting closer
        const double ProgressDegrees = 2; // counts as getting closer
        static string warning;
        static double turnSince = -1;
        static double turnBest;

        public static bool Executing
        {
            get { return state != State.Idle; }
        }

        public static object Status()
        {
            return new Obj
            {
                { "by", "KerK" },
                { "executing", Executing },
                { "state", state.ToString().ToUpperInvariant() },
                { "autowarp", Autowarp },
                { "message", message },
                { "warning", Executing ? warning : null },
            };
        }

        public static void Start(Vessel v, bool all)
        {
            if (v.patchedConicSolver == null || v.patchedConicSolver.maneuverNodes.Count == 0)
                throw Refused("There is no maneuver node to execute");
            double exhaust;
            if (Thrust(v, out exhaust) <= 0)
                throw Refused("No engine is running: activate a stage first");
            if (!HoldManeuver(v))
                throw Refused("This vessel's SAS cannot hold a maneuver direction " +
                              "(it needs a better pilot or probe core)");
            vesselId = v.id;
            allNodes = all;
            warpAsked = false;
            message = null;
            Turned();
            state = State.Align;
        }

        /// <summary>Why execution cannot start, said in the game as well as in the panel.</summary>
        static CommandException Refused(string why)
        {
            OnScreen("Cannot execute the node. " + why);
            return new CommandException(why);
        }

        /// <summary>The vessel points the right way: nothing to warn about.</summary>
        static void Turned()
        {
            warning = null;
            turnSince = -1;
        }

        /// <summary>
        /// Called while waiting for the vessel to turn. A vessel with nothing to
        /// turn it (no reaction wheel, RCS off, engines not running) never gets
        /// there, and the panel should say so instead of just waiting.
        /// </summary>
        static void Turning(Vessel v, double offCourse, double now)
        {
            HoldManeuver(v);
            if (turnSince < 0 || offCourse < turnBest - ProgressDegrees)
            {
                turnSince = now;
                turnBest = offCourse;
                warning = null;
            }
            else if (now - turnSince > StuckSeconds)
            {
                bool first = warning == null;
                warning = "The vessel is not turning to the node (" + offCourse.ToString("F0") +
                          "° off). It may have no working reaction wheel or RCS: turn it by " +
                          "hand, or abort.";
                if (first) OnScreen(warning);
            }
        }

        public static void Abort()
        {
            if (state == State.Idle) return;
            Stop("Aborted", state == State.Burn, state == State.Warp);
        }

        static void Stop(string why, bool cutThrottle, bool cancelWarp)
        {
            state = State.Idle;
            message = why;
            if (cutThrottle) Throttle(0);
            if (cancelWarp) EndWarp();
            // A stop the player did not ask for is also said in the game.
            if (why != "Done" && why != "Aborted") OnScreen(why);
        }

        /// <summary>A warning in the game's own message area, top centre, in yellow.</summary>
        static void OnScreen(string text)
        {
            if (!HighLogic.LoadedSceneIsFlight) return;
            ScreenMessages.PostScreenMessage("KerK: " + text, 10f, ScreenMessageStyle.UPPER_CENTER,
                XKCDColors.Yellow);
        }

        static void Throttle(double value)
        {
            FlightInputHandler.state.mainThrottle = (float)Math.Max(0, Math.Min(1, value));
        }

        static void EndWarp()
        {
            if (TimeWarp.fetch == null) return;
            TimeWarp.fetch.CancelAutoWarp();
            TimeWarp.SetRate(0, false);
        }

        static bool HoldManeuver(Vessel v)
        {
            v.ActionGroups.SetGroup(KSPActionGroup.SAS, true);
            VesselAutopilot autopilot = v.Autopilot;
            if (autopilot == null || !autopilot.CanSetMode(Maneuver)) return false;
            if (autopilot.Mode != Maneuver) autopilot.SetMode(Maneuver);
            return true;
        }

        /// <summary>Thrust of the running engines in kN, and their exhaust speed in m/s.</summary>
        static double Thrust(Vessel v, out double exhaust)
        {
            double thrust = 0, flow = 0;
            foreach (ModuleEngines e in v.FindPartModulesImplementing<ModuleEngines>())
            {
                if (!e.isOperational) continue;
                double t = e.maxThrust * e.thrustPercentage / 100.0;
                double isp = e.realIsp > 0 ? e.realIsp : e.atmosphereCurve.Evaluate(0f);
                if (t <= 0 || isp <= 0) continue;
                thrust += t;
                flow += t / (isp * StandardGravity);
            }
            exhaust = flow > 0 ? thrust / flow : 0;
            return thrust;
        }

        /// <summary>Called every frame.</summary>
        public static void Tick()
        {
            if (state == State.Idle) return;
            try
            {
                Fly();
            }
            catch (Exception e)
            {
                // Never left burning by a fault in here.
                bool burning = state == State.Burn;
                state = State.Idle;
                message = "Stopped by an error: " + e.Message;
                Core.Log("Node execution failed: " + e);
                if (burning && FlightInputHandler.state != null) Throttle(0);
            }
        }

        static void Fly()
        {
            if (!HighLogic.LoadedSceneIsFlight || !FlightGlobals.ready)
            {
                Stop("Stopped: the flight was left", false, false);
                return;
            }
            Vessel v = FlightGlobals.ActiveVessel;
            if (v == null || v.id != vesselId)
            {
                Stop("Stopped: another vessel was taken", false, false);
                return;
            }
            if (FlightDriver.Pause) return;
            PatchedConicSolver solver = v.patchedConicSolver;
            if (solver == null || solver.maneuverNodes.Count == 0)
            {
                Stop("Stopped: the maneuver node is gone", state == State.Burn, state == State.Warp);
                return;
            }

            ManeuverNode node = solver.maneuverNodes[0];
            Vector3d burn = node.GetBurnVector(v.orbit);
            double left = burn.magnitude;
            double exhaust;
            double thrust = Thrust(v, out exhaust);
            double mass = v.GetTotalMass();
            double now = Planetarium.GetUniversalTime();
            bool onRails = TimeWarp.WarpMode == TimeWarp.Modes.HIGH && TimeWarp.CurrentRateIndex > 0;
            double offCourse = Vector3d.Angle(v.ReferenceTransform.up, burn);

            if (state == State.Burn)
            {
                if (onRails)
                {
                    Throttle(0);
                    EndWarp();
                    return;
                }
                if (thrust <= 0)
                {
                    Stop("Out of thrust with " + left.ToString("F1") +
                         " m/s to go: stage, then execute again", true, false);
                    return;
                }
                // What is left along the direction the burn started in: the node's
                // own direction swings round at the very end.
                double along = Vector3d.Dot(burn, burnDirection);
                if (along <= DoneSpeed || left > leastLeft + 1)
                {
                    Throttle(0);
                    node.RemoveSelf();
                    if (allNodes && solver.maneuverNodes.Count > 0)
                    {
                        warpAsked = false;
                        state = State.Align;
                        HoldManeuver(v);
                    }
                    else
                    {
                        v.Autopilot.SetMode(VesselAutopilot.AutopilotMode.StabilityAssist);
                        Stop("Done", false, false);
                    }
                    return;
                }
                leastLeft = Math.Min(leastLeft, left);
                if (left > 5 && offCourse > OffCourseDegrees)
                {
                    Throttle(0); // wait for the SAS to bring the nose back
                    Turning(v, offCourse, now);
                    return;
                }
                Turned();
                // Full throttle until the last second's worth, then eased off.
                Throttle(Math.Max(0.01, along / (thrust / mass)));
                return;
            }

            if (thrust <= 0)
            {
                Stop("No engine is running: activate a stage, then execute again", false,
                    state == State.Warp);
                return;
            }
            // Half the burn before the node, half after.
            double burnTime = mass * exhaust / thrust * (1 - Math.Exp(-left / exhaust));
            double start = node.UT - burnTime / 2;
            bool aligned = offCourse < AlignedDegrees;

            if (now >= start)
            {
                if (onRails)
                {
                    EndWarp();
                    return;
                }
                if (!aligned)
                {
                    state = State.Align; // a late burn beats one in the wrong direction
                    Turning(v, offCourse, now);
                    return;
                }
                Turned();
                burnDirection = burn.normalized;
                leastLeft = left;
                state = State.Burn;
                return;
            }
            if (onRails)
            {
                state = State.Warp;
                return;
            }
            if (!aligned)
            {
                state = State.Align;
                Turning(v, offCourse, now);
                return;
            }
            Turned();
            if (Autowarp && !warpAsked && start - now > WarpMargin + 20 && TimeWarp.fetch != null)
            {
                warpAsked = true;
                TimeWarp.fetch.WarpTo(start - WarpMargin);
                state = State.Warp;
                return;
            }
            state = State.Lead;
        }
    }
}
