using System;
using System.Collections.Generic;

namespace KerK
{
    using Obj = Dictionary<string, object>;

    /// <summary>
    /// KerK's own maneuver planner: a few common maneuvers worked out from the
    /// stock orbit data, with no other mod. It talks to the panel the same way as
    /// the MechJeb planner (operations with parameters and a choice of burn time),
    /// so the panel shows both in one list.
    ///
    /// All vectors here are in the frame the game uses for maneuver nodes: an
    /// orbit's position and velocity with y and z swapped (".xzy").
    /// </summary>
    public static class Planner
    {
        const double MinLead = 10; // seconds from now to the earliest node

        /// <summary>A burn to make: when, and the change of velocity.</summary>
        class Burn
        {
            public double Ut;
            public Vector3d Dv;
            public string Warning;
            /// <summary>A second burn, worked out on the orbit this one leads to.</summary>
            public Func<Orbit, Burn> Then;
        }

        /// <summary>Where the vessel is on an orbit at one time, with the node's axes.</summary>
        struct Point
        {
            public Vector3d Pos, Vel, Up, Prograde, Normal, Radial, Horizontal;

            public Point(Orbit o, double ut)
            {
                Pos = o.getRelativePositionAtUT(ut).xzy;
                Vel = o.getOrbitalVelocityAtUT(ut).xzy;
                Up = Pos.normalized;
                Prograde = Vel.normalized;
                // The same axes the game gives a maneuver node.
                Normal = Vector3d.Cross(-Pos, Vel).normalized;
                Radial = Vector3d.Cross(Normal, Prograde);
                // Level with the ground, in the direction of travel.
                Horizontal = Vector3d.Cross(Up, Normal).normalized;
            }

            /// <summary>A change of velocity as (radial, normal, prograde).</summary>
            public Vector3d ToNode(Vector3d dv)
            {
                return new Vector3d(Vector3d.Dot(dv, Radial), Vector3d.Dot(dv, Normal),
                    Vector3d.Dot(dv, Prograde));
            }
        }

        class Operation
        {
            public string Id, Name;
            public object[] Params = new object[0];
            public string[][] Times; // { ref, label }
            public Func<Orbit, double, Args, string, double, Burn> Make;
        }

        static Obj Number(string key, string label, double value, string unit)
        {
            return new Obj
            {
                { "key", key }, { "label", label }, { "type", "number" },
                { "value", value }, { "unit", unit },
            };
        }

        static Obj Check(string key, string label, bool value)
        {
            return new Obj { { "key", key }, { "label", label }, { "type", "bool" }, { "value", value } };
        }

        static readonly Operation[] Operations =
        {
            new Operation
            {
                Id = "Circularize", Name = "Circularize",
                Times = new[]
                {
                    new[] { "APOAPSIS", "at the next apoapsis" },
                    new[] { "PERIAPSIS", "at the next periapsis" },
                    new[] { "X_FROM_NOW", "after a fixed time" },
                },
                Make = Circularize,
            },
            new Operation
            {
                Id = "Apoapsis", Name = "Change apoapsis",
                Params = new object[] { Number("NewApA", "New apoapsis", 100, "km") },
                Times = new[] { new[] { "PERIAPSIS", "at the next periapsis" } },
                Make = ChangeApoapsis,
            },
            new Operation
            {
                Id = "Periapsis", Name = "Change periapsis",
                Params = new object[] { Number("NewPeA", "New periapsis", 100, "km") },
                Times = new[] { new[] { "APOAPSIS", "at the next apoapsis" } },
                Make = ChangePeriapsis,
            },
            new Operation
            {
                Id = "Inclination", Name = "Change inclination",
                Params = new object[] { Number("NewInc", "New inclination", 0, "°") },
                Times = new[]
                {
                    new[] { "CHEAPEST", "at the cheaper equator crossing" },
                    new[] { "NEXT", "at the next equator crossing" },
                },
                Make = ChangeInclination,
            },
            new Operation
            {
                Id = "Hohmann", Name = "Hohmann transfer to target",
                Params = new object[]
                {
                    Check("Capture", "Match velocity on arrival (vessel targets)", true),
                },
                Make = Hohmann,
            },
            new Operation
            {
                Id = "Planes", Name = "Match planes with target",
                Times = new[]
                {
                    new[] { "CHEAPEST", "at the cheaper of the two nodes" },
                    new[] { "NEXT", "at the next node" },
                    new[] { "ASCENDING", "at the ascending node" },
                    new[] { "DESCENDING", "at the descending node" },
                },
                Make = MatchPlanes,
            },
            new Operation
            {
                Id = "Velocities", Name = "Match velocities with target",
                Times = new[]
                {
                    new[] { "CLOSEST", "at closest approach" },
                    new[] { "X_FROM_NOW", "after a fixed time" },
                },
                Make = MatchVelocities,
            },
        };

        // --------------------------------------------------------------- commands

        public static object Describe()
        {
            var list = new List<object>();
            foreach (Operation op in Operations)
            {
                var d = new Obj { { "id", op.Id }, { "name", op.Name }, { "params", op.Params } };
                if (op.Times != null)
                {
                    var options = new List<object>();
                    foreach (string[] t in op.Times)
                        options.Add(new Obj { { "ref", t[0] }, { "label", t[1] } });
                    d["time"] = new Obj
                    {
                        { "options", options }, { "current", 0 }, { "leadTime", 60.0 },
                        { "altitude", 0.0 }, { "altitudeUnit", "km" },
                    };
                }
                list.Add(d);
            }
            return list;
        }

        /// <summary>Creates the nodes of one operation; returns how many.</summary>
        public static object Plan(Vessel v, Args a)
        {
            PatchedConicSolver solver = v.patchedConicSolver;
            if (solver == null)
                throw new CommandException("Maneuver nodes are not available for this vessel");

            string id = a.String("op");
            Operation op = Array.Find(Operations, o => o.Id == id);
            if (op == null) throw new CommandException("Unknown operation: " + id);
            var values = new Args(a.Object("params"));
            var time = new Args(a.Object("time"));

            string when = null;
            if (op.Times != null)
            {
                int i = time.Has("ref") ? time.Int("ref") : 0;
                if (i < 0 || i >= op.Times.Length) throw new CommandException("Bad time choice");
                when = op.Times[i][0];
            }

            // Either plan after the last existing node, or replace all nodes.
            bool append = a.Bool("append") && solver.maneuverNodes.Count > 0;
            Orbit orbit = v.orbit;
            double from = Planetarium.GetUniversalTime();
            double after = from + MinLead;
            if (append)
            {
                ManeuverNode last = solver.maneuverNodes[solver.maneuverNodes.Count - 1];
                orbit = last.nextPatch;
                from = Math.Max(from, last.UT);
                after = Math.Max(after, last.UT + 1);
            }
            if (orbit == null) throw new CommandException("There is no orbit to plan on");
            // "After a fixed time" counts from now, or from the node planned after.
            double lead = time.Has("leadTime") ? time.Double("leadTime") : 60;
            double fixedUt = Math.Max(after, from + lead);

            // Worked out before anything is removed: a maneuver that cannot be
            // made leaves the existing nodes alone.
            Burn burn = Checked(op.Make(orbit, after, values, when, fixedUt), orbit);

            if (!append)
                for (int i = solver.maneuverNodes.Count - 1; i >= 0; i--)
                    solver.maneuverNodes[i].RemoveSelf();

            int count = 0;
            string warning = null;
            while (burn != null)
            {
                ManeuverNode node = solver.AddManeuverNode(burn.Ut);
                node.DeltaV = new Point(orbit, burn.Ut).ToNode(burn.Dv);
                solver.UpdateFlightPlan();
                count++;
                warning = warning ?? burn.Warning;
                if (burn.Then == null || node.nextPatch == null) break;
                orbit = node.nextPatch;
                try
                {
                    burn = burn.Then(orbit);
                    if (burn != null) burn = Checked(burn, orbit);
                }
                catch (CommandException e)
                {
                    // The first node stands; say why the second one is missing.
                    warning = warning ?? e.Message;
                    burn = null;
                }
            }
            return new Obj { { "nodes", count }, { "warning", warning } };
        }

        static Burn Checked(Burn b, Orbit o)
        {
            if (double.IsNaN(b.Ut) || double.IsInfinity(b.Ut) || double.IsNaN(b.Dv.x) ||
                double.IsNaN(b.Dv.y) || double.IsNaN(b.Dv.z))
                throw new CommandException("This maneuver cannot be worked out for this orbit");
            if (o.patchEndTransition != Orbit.PatchTransitionType.FINAL && b.Ut > o.EndUT)
                throw new CommandException("The burn would come after the vessel leaves this orbit");
            return b;
        }

        // ---------------------------------------------------------------- helpers

        /// <summary>The next time the vessel is at a true anomaly, at or after 'after'.</summary>
        static double TimeAt(Orbit o, double trueAnomaly, double after)
        {
            double ut = o.GetUTforTrueAnomaly(trueAnomaly, 0);
            if (double.IsNaN(ut)) throw new CommandException("The orbit never reaches that point");
            if (o.eccentricity < 1)
                ut += Math.Ceiling((after - ut) / o.period) * o.period;
            else if (ut < after)
                throw new CommandException("That point has already been passed");
            return ut;
        }

        /// <summary>The next time the vessel is in a direction from the body.</summary>
        static double TimeAt(Orbit o, Vector3d direction, double after)
        {
            return TimeAt(o, o.GetTrueAnomalyOfZupVector(direction.xzy), after);
        }

        static double Apoapsis(Orbit o, double after)
        {
            if (o.eccentricity >= 1) throw new CommandException("This orbit has no apoapsis");
            return TimeAt(o, Math.PI, after);
        }

        /// <summary>The burn that leaves the vessel flying level at a given speed.</summary>
        static Burn Level(Orbit o, double ut, double speed)
        {
            var p = new Point(o, ut);
            return new Burn { Ut = ut, Dv = speed * p.Horizontal - p.Vel };
        }

        /// <summary>Speed at radius r on an orbit with semi-major axis a.</summary>
        static double Speed(Orbit o, double r, double a)
        {
            return Math.Sqrt(o.referenceBody.gravParameter * (2 / r - 1 / a));
        }

        static ITargetable Target()
        {
            ITargetable target = FlightGlobals.fetch != null ? FlightGlobals.fetch.VesselTarget : null;
            if (target == null) throw new CommandException("Choose a target first");
            return target;
        }

        static Orbit TargetOrbit(Orbit o)
        {
            ITargetable target = Target();
            Orbit t = target.GetOrbit();
            if (t == null || t.referenceBody != o.referenceBody)
                throw new CommandException("The target must be in orbit around " +
                                           o.referenceBody.bodyName + ", like the vessel");
            return t;
        }

        static double Degrees(double radians)
        {
            return radians * 180 / Math.PI;
        }

        // ------------------------------------------------------------- operations

        static Burn Circularize(Orbit o, double after, Args values, string when, double fixedUt)
        {
            double ut = when == "APOAPSIS" ? Apoapsis(o, after)
                : when == "PERIAPSIS" ? TimeAt(o, 0.0, after)
                : fixedUt;
            double r = o.getRelativePositionAtUT(ut).magnitude;
            return Level(o, ut, Speed(o, r, r));
        }

        static Burn ChangeApoapsis(Orbit o, double after, Args values, string when, double fixedUt)
        {
            double ut = TimeAt(o, 0.0, after);
            double r = o.getRelativePositionAtUT(ut).magnitude;
            double other = o.referenceBody.Radius + values.Double("NewApA") * 1000;
            if (other < r)
                throw new CommandException("The new apoapsis must be above the periapsis (" +
                    Math.Ceiling((r - o.referenceBody.Radius) / 1000) + " km)");
            return Level(o, ut, Speed(o, r, (r + other) / 2));
        }

        static Burn ChangePeriapsis(Orbit o, double after, Args values, string when, double fixedUt)
        {
            double ut = Apoapsis(o, after);
            double r = o.getRelativePositionAtUT(ut).magnitude;
            double other = o.referenceBody.Radius + values.Double("NewPeA") * 1000;
            if (other > r)
                throw new CommandException("The new periapsis must be below the apoapsis (" +
                    Math.Floor((r - o.referenceBody.Radius) / 1000) + " km)");
            if (other <= 0) throw new CommandException("The new periapsis is below the body's centre");
            return Level(o, ut, Speed(o, r, (r + other) / 2));
        }

        /// <summary>
        /// The burn that, at a point where the orbit crosses another plane, turns
        /// the level part of the velocity into a new direction and keeps the rest.
        /// </summary>
        static Burn Turn(Orbit o, double ut, Func<Point, Vector3d> newHorizontal)
        {
            var p = new Point(o, ut);
            double vertical = Vector3d.Dot(p.Vel, p.Up);
            double level = (p.Vel - vertical * p.Up).magnitude;
            Vector3d wanted = vertical * p.Up + level * newHorizontal(p).normalized;
            return new Burn { Ut = ut, Dv = wanted - p.Vel };
        }

        /// <summary>Of the two crossings of a plane, the one the time choice asks for.</summary>
        static Burn AtCrossing(Orbit o, double after, string when, Vector3d line,
            Vector3d planeNormal, Func<Point, Vector3d> newHorizontal)
        {
            Burn best = null;
            string problem = null;
            foreach (double sign in new[] { 1.0, -1.0 })
            {
                Burn b;
                try
                {
                    b = Turn(o, TimeAt(o, sign * line, after), newHorizontal);
                }
                catch (CommandException e)
                {
                    problem = e.Message;
                    continue;
                }
                bool ascending = Vector3d.Dot(new Point(o, b.Ut).Vel, planeNormal) > 0;
                if (when == "ASCENDING" && !ascending) continue;
                if (when == "DESCENDING" && ascending) continue;
                bool better = best == null ||
                    (when == "CHEAPEST" ? b.Dv.magnitude < best.Dv.magnitude : b.Ut < best.Ut);
                if (better) best = b;
            }
            if (best == null)
                throw new CommandException(problem ?? "The orbit does not reach that node");
            return best;
        }

        static Burn ChangeInclination(Orbit o, double after, Args values, string when, double fixedUt)
        {
            double inc = values.Double("NewInc") * Math.PI / 180;
            if (inc < 0 || inc > Math.PI)
                throw new CommandException("The inclination must be between 0 and 180°");
            Vector3d north = Vector3d.up;
            Vector3d normal = new Point(o, after).Normal;
            // The orbit crosses the equator along this line. An orbit along the
            // equator can turn anywhere, so the place it will be in is used.
            Vector3d line = Vector3d.Cross(normal, north);
            if (line.magnitude < 1e-6) line = new Point(o, after + 60).Up;
            return AtCrossing(o, after, when, line.normalized, north, p =>
            {
                Vector3d east = Vector3d.Cross(p.Up, north).normalized;
                double northward = Vector3d.Dot(p.Vel, north) >= 0 ? 1 : -1;
                return Math.Cos(inc) * east + northward * Math.Sin(inc) * north;
            });
        }

        static Burn MatchPlanes(Orbit o, double after, Args values, string when, double fixedUt)
        {
            return MatchPlanes(o, TargetOrbit(o), after, when);
        }

        static Burn MatchPlanes(Orbit o, Orbit t, double after, string when)
        {
            Vector3d mine = new Point(o, after).Normal;
            Vector3d theirs = new Point(t, after).Normal;
            Vector3d line = Vector3d.Cross(mine, theirs);
            if (line.magnitude < 1e-5)
                throw new CommandException("The orbits are already in the same plane");
            return AtCrossing(o, after, when, line.normalized, theirs,
                p => Vector3d.Cross(p.Up, theirs));
        }

        static Burn MatchVelocities(Orbit o, double after, Args values, string when, double fixedUt)
        {
            return MatchVelocities(o, TargetOrbit(o), after, when, fixedUt);
        }

        static Burn MatchVelocities(Orbit o, Orbit t, double after, string when, double fixedUt)
        {
            double ut = when == "CLOSEST" ? ClosestApproach(o, t, after) : fixedUt;
            return new Burn
            {
                Ut = ut,
                Dv = t.getOrbitalVelocityAtUT(ut).xzy - o.getOrbitalVelocityAtUT(ut).xzy,
            };
        }

        static double Distance(Orbit a, Orbit b, double ut)
        {
            return (a.getRelativePositionAtUT(ut) - b.getRelativePositionAtUT(ut)).magnitude;
        }

        /// <summary>When the two come closest, within the vessel's next orbit.</summary>
        static double ClosestApproach(Orbit o, Orbit t, double after)
        {
            double end = o.eccentricity < 1 ? after + o.period : after + 100000;
            if (o.patchEndTransition != Orbit.PatchTransitionType.FINAL) end = Math.Min(end, o.EndUT);
            if (end <= after) throw new CommandException("The vessel leaves this orbit too soon");

            const int Samples = 720;
            double step = (end - after) / Samples;
            int bestIndex = 0;
            double bestDistance = double.MaxValue;
            for (int i = 0; i <= Samples; i++)
            {
                double d = Distance(o, t, after + i * step);
                if (d < bestDistance) { bestDistance = d; bestIndex = i; }
            }
            // Narrowed down between the neighbouring samples (golden section).
            double lo = after + Math.Max(0, bestIndex - 1) * step;
            double hi = after + Math.Min(Samples, bestIndex + 1) * step;
            const double Golden = 0.6180339887498949;
            for (int i = 0; i < 60 && hi - lo > 0.01; i++)
            {
                double a = hi - Golden * (hi - lo);
                double b = lo + Golden * (hi - lo);
                if (Distance(o, t, a) < Distance(o, t, b)) hi = b;
                else lo = a;
            }
            return (lo + hi) / 2;
        }

        /// <summary>
        /// How far the target is from the meeting point, as an angle along its
        /// orbit, when the vessel leaves at 'ut' on half an ellipse to the far side.
        /// </summary>
        static double Miss(Orbit o, Orbit t, double ut, out double flightTime, out double semiMajorAxis)
        {
            var p = new Point(o, ut);
            Vector3d meeting = -p.Up;
            Vector3d onward = Vector3d.Cross(meeting, p.Normal);
            double r1 = p.Pos.magnitude;
            double r2 = t.RadiusAtTrueAnomaly(t.GetTrueAnomalyOfZupVector(meeting.xzy));
            semiMajorAxis = (r1 + r2) / 2;
            flightTime = Math.PI * Math.Sqrt(semiMajorAxis * semiMajorAxis * semiMajorAxis /
                                             o.referenceBody.gravParameter);
            Vector3d there = t.getRelativePositionAtUT(ut + flightTime).xzy;
            return Math.Atan2(Vector3d.Dot(there, onward), Vector3d.Dot(there, meeting));
        }

        static Burn Hohmann(Orbit o, double after, Args values, string when, double fixedUt)
        {
            Orbit t = TargetOrbit(o);
            // Only a vessel is met at its own speed; a body catches the vessel itself.
            bool capture = values.Bool("Capture") && Target().GetVessel() != null;
            return Hohmann(o, t, after, capture);
        }

        static Burn Hohmann(Orbit o, Orbit t, double after, bool capture)
        {
            if (o.eccentricity >= 1 || t.eccentricity >= 1)
                throw new CommandException("Both the vessel and the target must be in a closed orbit");

            double tilt = Vector3d.Angle(new Point(o, after).Normal, new Point(t, after).Normal);
            if (tilt > 90)
                throw new CommandException("The target orbits the other way round");

            // The target gains this much angle on the vessel every second.
            double rate = 2 * Math.PI / t.period - 2 * Math.PI / o.period;
            if (Math.Abs(rate) < 1e-4 * 2 * Math.PI / o.period)
                throw new CommandException("The target's orbit takes as long as the vessel's, so " +
                                           "there is no transfer window. Change the orbit's height first.");
            double window = 2 * Math.PI / Math.Abs(rate);

            double flightTime, sma;
            double ut = after;
            double miss = Miss(o, t, ut, out flightTime, out sma);
            double wait = -miss / rate;
            ut += wait - Math.Floor(wait / window) * window; // the next window, not a past one
            for (int i = 0; i < 40; i++)
            {
                miss = Miss(o, t, ut, out flightTime, out sma);
                if (Math.Abs(miss) < 1e-6) break;
                ut -= miss / rate;
            }
            while (ut < after) ut += window;
            miss = Miss(o, t, ut, out flightTime, out sma);

            var p = new Point(o, ut);
            var burn = new Burn { Ut = ut, Dv = Speed(o, p.Pos.magnitude, sma) * p.Horizontal - p.Vel };
            if (tilt > 0.5)
                burn.Warning = "The target's orbit is tilted " + tilt.ToString("F1") +
                               "° from the vessel's: match planes first for a close arrival";
            else if (Math.Abs(miss) > 0.01)
                burn.Warning = "The orbits are not round enough for an exact transfer: expect to " +
                               "miss by about " + Degrees(Math.Abs(miss)).ToString("F1") + "°";

            if (capture)
            {
                double arrival = ut + flightTime;
                burn.Then = transfer => new Burn
                {
                    Ut = arrival,
                    Dv = t.getOrbitalVelocityAtUT(arrival).xzy - transfer.getOrbitalVelocityAtUT(arrival).xzy,
                };
            }
            return burn;
        }
    }
}
