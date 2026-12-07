
using System;
using System.Collections.Generic;
using System.Reflection;
using MuMech;

namespace KSPDashboard
{
    using Obj = Dictionary<string, object>;

    /// <summary>
    /// MechJeb maneuver planner and node executor, driven from the panel.
    /// Operations and their parameters are discovered from MechJeb's own Operation
    /// classes, so the panel offers the same list as the in-game Maneuver Planner.
    /// </summary>
    public static partial class MechJebBridge
    {
        const BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Instance |
                                     BindingFlags.Static;

        // Identifies this mod as a "user" of MechJeb's node executor.
        static readonly object Controller = new object();
        static Operation[] operations;

        // Display names and units for parameters; unknown fields fall back to the field name.
        static readonly Dictionary<string, string[]> Labels = new Dictionary<string, string[]>
        {
            { "NewApA", new[] { "New apoapsis", null } },
            { "NewPeA", new[] { "New periapsis", null } },
            { "NewSma", new[] { "New semi-major axis", null } },
            { "NewInc", new[] { "New inclination", "°" } },
            { "NewEcc", new[] { "New eccentricity", "" } },
            { "CourseCorrectFinalPeA", new[] { "Approximate final periapsis", null } },
            { "InterceptDistance", new[] { "Closest approach distance", null } },
            { "MoonReturnAltitude", new[] { "Return periapsis altitude", null } },
            { "InterceptInterval", new[] { "Time after burn to intercept", "s" } },
            { "ResonanceNumerator", new[] { "Period ratio, numerator", "" } },
            { "ResonanceDenominator", new[] { "Period ratio, denominator", "" } },
            { "WaitForPhaseAngle", new[] { "Wait for the next transfer window", "" } },
            { "Capture", new[] { "Insertion burn at target", "" } },
            { "PlanCapture", new[] { "Create node for the insertion burn", "" } },
            { "Rendezvous", new[] { "Rendezvous with target", "" } },
            { "LagTime", new[] { "Rendezvous time offset", "s" } },
            { "Coplanar", new[] { "Coplanar maneuver", "" } },
        };

        // Fields MechJeb fills in itself and does not show in its own window.
        static readonly HashSet<string> HiddenFields =
            new HashSet<string> { "MinDepartureUT", "MaxDepartureUT" };

        static MechJebCore Core(Vessel v)
        {
            return v != null ? v.GetMasterMechJeb() : null;
        }

        static MechJebCore RequireCore(Vessel v)
        {
            MechJebCore core = Core(v);
            if (core == null) throw new CommandException("This vessel has no MechJeb");
            return core;
        }

        static Operation[] Operations()
        {
            if (operations != null) return operations;
            var list = new List<Operation>();
            foreach (Operation op in Operation.GetAvailableOperations())
            {
                // The advanced transfer runs a background search driven by its own window.
                if (op is OperationAdvancedTransfer) continue;
                list.Add(op);
            }
            operations = list.ToArray();
            return operations;
        }

        static Operation FindOperation(string id)
        {
            foreach (Operation op in Operations())
                if (op.GetType().Name == id) return op;
            throw new CommandException("Unknown operation: " + id);
        }

        // --------------------------------------------------------------- telemetry

        public static object Status(Vessel v)
        {
            MechJebCore core = Core(v);
            if (core == null)
                return new Obj
                {
                    { "available", false },
                    { "reason", "This vessel has no MechJeb" },
                };
            MechJebModuleNodeExecutor exec = core.Node;
            return new Obj
            {
                { "available", true },
                { "executing", exec != null && exec.Enabled },
                { "state", exec != null && exec.Enabled ? exec.State.ToString() : "IDLE" },
                { "autowarp", exec != null && exec.Autowarp },
            };
        }

        // ---------------------------------------------------------------- commands

        public static object Execute(string cmd, Args a, Vessel v, WsClient client)
        {
            MechJebCore core = RequireCore(v);
            switch (cmd)
            {
                case "mj.operations": return DescribeOperations(core);
                case "mj.plan": return Plan(core, v, a);
                case "mj.items": return ListItems(core);
                case "mj.watch": return Watch(client, a);
                case "mj.execute": return ExecuteNodes(core, v, a.Bool("all"));
                case "mj.abort":
                    if (core.Node != null) core.Node.Abort();
                    return null;
                case "mj.autowarp":
                    if (core.Node != null) core.Node.Autowarp = a.Bool("on");
                    return null;
            }
            throw new CommandException("Unknown command: " + cmd);
        }

        static object ExecuteNodes(MechJebCore core, Vessel v, bool all)
        {
            if (core.Node == null) throw new CommandException("MechJeb node executor not found");
            if (v.patchedConicSolver == null || v.patchedConicSolver.maneuverNodes.Count == 0)
                throw new CommandException("There is no maneuver node to execute");
            if (all) core.Node.ExecuteAllNodes(Controller);
            else core.Node.ExecuteOneNode(Controller);
            return null;
        }

        // ------------------------------------------------------ describing operations

        static object DescribeOperations(MechJebCore core)
        {
            var list = new List<object>();
            foreach (Operation op in Operations())
            {
                var d = new Obj
                {
                    { "id", op.GetType().Name },
                    { "name", op.GetName() },
                    { "params", DescribeParams(op, core) },
                };
                TimeSelector sel = Selector(op);
                if (sel != null) d["time"] = DescribeSelector(sel);
                list.Add(d);
            }
            return list;
        }

        static List<object> DescribeParams(Operation op, MechJebCore core)
        {
            var list = new List<object>();
            foreach (FieldInfo f in op.GetType().GetFields(
                         BindingFlags.Public | BindingFlags.Instance))
            {
                if (HiddenFields.Contains(f.Name)) continue;
                object value = f.GetValue(op);
                string[] label;
                Labels.TryGetValue(f.Name, out label);
                var p = new Obj { { "key", f.Name }, { "label", label != null ? label[0] : f.Name } };

                if (value is bool)
                {
                    p["type"] = "bool";
                    p["value"] = (bool)value;
                }
                else if (value is EditableInt)
                {
                    p["type"] = "int";
                    p["value"] = ((EditableInt)value).Val;
                    p["unit"] = "";
                }
                else if (value is EditableDoubleMult)
                {
                    var e = (EditableDoubleMult)value;
                    double mult = Multiplier(e);
                    p["type"] = "number";
                    p["value"] = e.Val / mult;
                    p["unit"] = label != null && label[1] != null ? label[1] : DistanceUnit(mult);
                }
                else
                {
                    continue;
                }
                list.Add(p);
            }

            // These two take their goal from MechJeb's target controller.
            if (op is OperationLan || op is OperationLongitude)
            {
                list.Add(new Obj
                {
                    { "key", "targetLongitude" },
                    { "label", op is OperationLan ? "New LAN" : "New longitude" },
                    { "type", "number" },
                    { "value", AngleValue(core.Target.targetLongitude) },
                    { "unit", "°" },
                });
            }
            return list;
        }

        static double Multiplier(EditableDoubleMult e)
        {
            FieldInfo f = typeof(EditableDoubleMult).GetField("_multiplier", Private);
            double m = f != null ? (double)f.GetValue(e) : 1;
            return m > 0 ? m : 1;
        }

        static string DistanceUnit(double mult)
        {
            if (mult == 1000) return "km";
            if (mult == 1000000) return "Mm";
            return mult == 1 ? "m" : "×" + mult + " m";
        }

        static double AngleValue(EditableAngle angle)
        {
            double d = angle.Degrees.Val + angle.Minutes.Val / 60.0 + angle.Seconds.Val / 3600.0;
            return angle.Negative ? -d : d;
        }

        static TimeSelector Selector(Operation op)
        {
            FieldInfo f = op.GetType().GetField("_timeSelector", Private);
            if (f == null) return null;
            return f.GetValue(f.IsStatic ? null : op) as TimeSelector;
        }

        static TimeReference[] AllowedRefs(TimeSelector sel)
        {
            FieldInfo f = typeof(TimeSelector).GetField("_allowedTimeRef", Private);
            return f != null ? f.GetValue(sel) as TimeReference[] : null;
        }

        static object DescribeSelector(TimeSelector sel)
        {
            TimeReference[] refs = AllowedRefs(sel) ?? new TimeReference[0];
            FieldInfo namesField = typeof(TimeSelector).GetField("_timeRefNames", Private);
            string[] names = namesField != null ? namesField.GetValue(sel) as string[] : null;
            var options = new List<object>();
            for (int i = 0; i < refs.Length; i++)
            {
                options.Add(new Obj
                {
                    { "ref", refs[i].ToString() },
                    { "label", names != null && i < names.Length ? names[i] : refs[i].ToString() },
                });
            }
            double altMult = Multiplier(sel.CircularizeAltitude);
            return new Obj
            {
                { "options", options },
                { "current", Math.Max(0, Math.Min(refs.Length - 1, sel._currentTimeRef)) },
                { "leadTime", sel.LeadTime.Val },
                { "altitude", sel.CircularizeAltitude.Val / altMult },
                { "altitudeUnit", DistanceUnit(altMult) },
            };
        }

        // ---------------------------------------------------------------- planning

        static void ApplyParams(Operation op, MechJebCore core, Args values)
        {
            foreach (FieldInfo f in op.GetType().GetFields(
                         BindingFlags.Public | BindingFlags.Instance))
            {
                if (HiddenFields.Contains(f.Name) || !values.Has(f.Name)) continue;
                object value = f.GetValue(op);
                if (value is bool)
                {
                    f.SetValue(op, values.Bool(f.Name));
                }
                else if (value is EditableInt)
                {
                    ((EditableInt)value).Val = values.Int(f.Name);
                }
                else if (value is EditableDoubleMult)
                {
                    var e = (EditableDoubleMult)value;
                    e.Val = values.Double(f.Name) * Multiplier(e);
                }
            }
            if ((op is OperationLan || op is OperationLongitude) && values.Has("targetLongitude"))
                core.Target.targetLongitude = new EditableAngle(values.Double("targetLongitude"));
        }

        static void ApplySelector(Operation op, Args time)
        {
            TimeSelector sel = Selector(op);
            if (sel == null) return;
            TimeReference[] refs = AllowedRefs(sel);
            if (time.Has("ref") && refs != null)
            {
                int i = time.Int("ref");
                if (i < 0 || i >= refs.Length) throw new CommandException("Bad time choice");
                sel._currentTimeRef = i;
            }
            if (time.Has("leadTime")) sel.LeadTime.Val = time.Double("leadTime");
            if (time.Has("altitude"))
                sel.CircularizeAltitude.Val =
                    time.Double("altitude") * Multiplier(sel.CircularizeAltitude);
        }

        static object Plan(MechJebCore core, Vessel v, Args a)
        {
            PatchedConicSolver solver = v.patchedConicSolver;
            if (solver == null)
                throw new CommandException("Maneuver nodes are not available for this vessel");

            Operation op = FindOperation(a.String("op"));
            ApplyParams(op, core, new Args(a.Object("params")));
            ApplySelector(op, new Args(a.Object("time")));

            // Same rule as MechJeb's window: either plan after the last existing node,
            // or replace all existing nodes.
            bool append = a.Bool("append");
            Orbit orbit = v.orbit;
            double ut = Planetarium.GetUniversalTime();
            if (append && solver.maneuverNodes.Count > 0)
            {
                ManeuverNode lastNode = solver.maneuverNodes[solver.maneuverNodes.Count - 1];
                orbit = lastNode.nextPatch;
                ut = lastNode.UT;
            }

            List<ManeuverParameters> nodes;
            try
            {
                nodes = op.MakeNodes(orbit, ut, core.Target);
            }
            catch (OperationException e)
            {
                throw new CommandException(e.Message);
            }
            if (nodes == null || nodes.Count == 0)
            {
                string error = op.GetErrorMessage();
                throw new CommandException(string.IsNullOrEmpty(error)
                    ? "MechJeb could not create a node for this maneuver"
                    : error);
            }

            if (!append) v.RemoveAllManeuverNodes();
            foreach (ManeuverParameters p in nodes) v.PlaceManeuverNode(orbit, p.dV, p.UT);

            if (a.Bool("execute")) ExecuteNodes(core, v, nodes.Count > 1);

            // A message here is a warning: the node was still created.
            string warning = op.GetErrorMessage();
            return new Obj
            {
                { "nodes", nodes.Count },
                { "warning", string.IsNullOrEmpty(warning) ? null : warning },
            };
        }
    }
}

