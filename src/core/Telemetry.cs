using System;
using System.Collections.Generic;
using UnityEngine;

namespace KerK
{
    using Obj = Dictionary<string, object>;

    /// <summary>Builds the telemetry message that is broadcast to every panel.</summary>
    public static class Telemetry
    {
        public static Obj Build(Action<string, Exception> logError)
        {
            var t = new Obj
            {
                { "type", "telemetry" },
                { "scene", HighLogic.LoadedScene.ToString() },
                { "kerbinTime", GameSettings.KERBIN_TIME },
                { "build", Core.BuildTime },
                { "version", Release.Version },
            };

            Vessel v = HighLogic.LoadedSceneIsFlight && FlightGlobals.ready
                ? FlightGlobals.ActiveVessel
                : null;
            t["flight"] = v != null;

            // What does not depend on a vessel: every scene of a loaded game has it.
            GameScenes scene = HighLogic.LoadedScene;
            bool inGame = HighLogic.CurrentGame != null && Planetarium.fetch != null &&
                (scene == GameScenes.FLIGHT ? v != null
                    : scene == GameScenes.SPACECENTER || scene == GameScenes.TRACKSTATION ||
                      scene == GameScenes.EDITOR);
            t["game"] = inGame;
            double ut = inGame ? Planetarium.GetUniversalTime() : 0;
            Section(t, "map", () => MapInfo(), logError);
            if (inGame)
            {
                t["ut"] = ut;
                t["warp"] = (double)TimeWarp.CurrentRate;
                Section(t, "program", () => Program.Info(), logError);
                Section(t, "contracts", () => Program.ActiveContracts(), logError);
                Section(t, "alarms", () => AlarmClock.Info(), logError);
                Section(t, "crew", () => AssignedCrew(), logError);
            }
            if (v == null)
            {
                if (Commands.CanFlyVessels) Section(t, "recent", () => Recent(), logError);
                return t;
            }

            Section(t, "vessel", () => VesselInfo(v), logError);
            Section(t, "nearby", () => Nearby(v), logError);
            Section(t, "recent", () => Recent(), logError);
            Section(t, "stages", () => Stages(v), logError);
            Section(t, "resources", () => Resources(v), logError);
            Section(t, "orbit", () => OrbitNow(v, ut), logError);
            Section(t, "surface", () => Surface(v), logError);
            Section(t, "target", () => Target(v), logError);
            Section(t, "nodes", () => Nodes(v, ut), logError);
            t["paused"] = FlightDriver.Pause;
            t["pauseBeforeNode"] = Commands.PauseBeforeNodeArmed;
            Section(t, "mj", () => MechJebLink.Status(v), logError);
            Section(t, "mjItems", () => MechJebLink.ItemValues(v), logError);
            Section(t, "exec", () => Commands.ExecStatus(v), logError);
            return t;
        }

        static void Section(Obj t, string name, Func<object> build,
            Action<string, Exception> logError)
        {
            try
            {
                t[name] = build();
            }
            catch (Exception e)
            {
                t[name] = null;
                logError(name, e);
            }
        }

        static object MapInfo()
        {
            var d = new Obj
            {
                { "enabled", MapView.MapIsEnabled },
                { "images", BodyImages.Version },
            };
            MapObject focus = MapView.MapIsEnabled && PlanetariumCamera.fetch != null
                ? PlanetariumCamera.fetch.target
                : null;
            if (focus != null)
            {
                if (focus.celestialBody != null) d["focusBody"] = focus.celestialBody.bodyName;
                else if (focus.vessel != null) d["focusVessel"] = focus.vessel.vesselName;
            }
            return d;
        }

        /// <summary>Other vessels close enough to be loaded, nearest first.</summary>
        static object Nearby(Vessel active)
        {
            var found = new List<KeyValuePair<double, Vessel>>();
            foreach (Vessel v in FlightGlobals.VesselsLoaded)
            {
                if (v == active || v == null || !v.loaded) continue;
                double distance = (v.GetWorldPos3D() - active.GetWorldPos3D()).magnitude;
                found.Add(new KeyValuePair<double, Vessel>(distance, v));
            }
            found.Sort((a, b) => a.Key.CompareTo(b.Key));
            var list = new List<object>();
            foreach (var item in found)
            {
                list.Add(new Obj
                {
                    { "id", item.Value.id.ToString() },
                    { "name", item.Value.vesselName },
                    { "type", item.Value.vesselType.ToString() },
                    { "distance", item.Key },
                });
            }
            return list;
        }

        static readonly HashSet<string> NotCraft = new HashSet<string>
        {
            "Debris", "Flag", "SpaceObject", "Unknown", "DroppedPart",
            "DeployedScienceController", "DeployedSciencePart", "DeployedGroundPart",
        };

        const int RecentCount = 10;

        /// <summary>The craft that were flown (or near the flown one) most recently.</summary>
        static object Recent()
        {
            var found = new List<Vessel>();
            foreach (Vessel v in FlightGlobals.Vessels)
                if (v != null && !NotCraft.Contains(v.vesselType.ToString())) found.Add(v);
            found.Sort((a, b) => LastFlown(b).CompareTo(LastFlown(a)));
            var list = new List<object>();
            foreach (Vessel v in found)
            {
                if (list.Count >= RecentCount) break;
                list.Add(new Obj
                {
                    { "id", v.id.ToString() },
                    { "name", v.vesselName },
                    { "type", v.vesselType.ToString() },
                    { "where", Where(v) },
                    { "body", v.mainBody != null ? v.mainBody.bodyName : "" },
                    { "active", v == FlightGlobals.ActiveVessel },
                    { "crew", v.GetCrewCount() },
                });
            }
            return list;
        }

        /// <summary>Every Kerbal aboard a vessel, most recently flown vessel first.</summary>
        static object AssignedCrew()
        {
            var vessels = new List<Vessel>();
            foreach (Vessel v in FlightGlobals.Vessels)
                if (v != null && v.GetCrewCount() > 0) vessels.Add(v);
            vessels.Sort((a, b) => LastFlown(b).CompareTo(LastFlown(a)));
            var list = new List<object>();
            foreach (Vessel v in vessels)
            {
                foreach (ProtoCrewMember k in v.GetVesselCrew())
                {
                    if (k == null) continue;
                    list.Add(new Obj
                    {
                        { "name", k.name },
                        { "trait", k.trait },
                        { "level", k.experienceLevel },
                        { "kind", k.type.ToString() },
                        { "vesselId", v.id.ToString() },
                        { "vessel", v.vesselName },
                        { "vesselType", v.vesselType.ToString() },
                        { "body", v.mainBody != null ? v.mainBody.bodyName : "" },
                        { "active", v == FlightGlobals.ActiveVessel },
                    });
                }
            }
            return list;
        }

        // The game stamps a vessel with the time whenever it is loaded.
        static double LastFlown(Vessel v)
        {
            double t = v.lastUT;
            if (v.protoVessel != null && v.protoVessel.lastUT > t) t = v.protoVessel.lastUT;
            return t;
        }

        static string Where(Vessel v)
        {
            switch (v.situation)
            {
                case Vessel.Situations.LANDED: return "landed";
                case Vessel.Situations.SPLASHED: return "splashed down";
                case Vessel.Situations.PRELAUNCH: return "ready to launch";
                case Vessel.Situations.FLYING: return "flying";
                case Vessel.Situations.SUB_ORBITAL: return "sub-orbital";
                case Vessel.Situations.ORBITING: return "orbiting";
                case Vessel.Situations.ESCAPING: return "escaping";
                case Vessel.Situations.DOCKED: return "docked";
            }
            return "";
        }

        static object VesselInfo(Vessel v)
        {
            return new Obj
            {
                { "name", v.vesselName },
                { "type", v.vesselType.ToString() },
                { "situation", v.situation.ToString() },
                { "body", v.mainBody.bodyName },
                { "met", v.missionTime },
                { "mass", v.GetTotalMass() * 1000.0 }, // kg
                { "parts", v.parts.Count },
                { "crew", v.GetCrewCount() },
                { "stage", v.currentStage },
                { "throttle", (double)FlightInputHandler.state.mainThrottle },
                { "gForce", v.geeForce },
                { "sas", v.ActionGroups[KSPActionGroup.SAS] },
                { "rcs", v.ActionGroups[KSPActionGroup.RCS] },
            };
        }

        static object Stages(Vessel v)
        {
            VesselDeltaV dv = v.VesselDeltaV;
            if (dv == null || !dv.IsReady) return null;
            var list = new List<object>();
            foreach (DeltaVStageInfo s in dv.OperatingStageInfo)
            {
                list.Add(new Obj
                {
                    { "stage", s.stage },
                    { "dv", (double)s.deltaVActual },
                    { "dvVac", (double)s.deltaVinVac },
                    { "dvAsl", (double)s.deltaVatASL },
                    { "twr", (double)s.TWRActual },
                    { "twrVac", (double)s.TWRVac },
                    { "isp", (double)s.ispActual },
                    { "thrust", (double)s.thrustActual * 1000.0 }, // N
                    { "burnTime", s.stageBurnTime },
                    { "startMass", (double)s.startMass * 1000.0 },
                    { "endMass", (double)s.endMass * 1000.0 },
                });
            }
            return new Obj
            {
                { "totalDv", dv.TotalDeltaVActual },
                { "totalDvVac", dv.TotalDeltaVVac },
                { "totalBurnTime", dv.TotalBurnTime },
                { "list", list },
            };
        }

        static object Resources(Vessel v)
        {
            var totals = new Dictionary<string, double[]>();
            var order = new List<string>();
            foreach (Part p in v.parts)
            {
                foreach (PartResource r in p.Resources)
                {
                    double[] sum;
                    if (!totals.TryGetValue(r.resourceName, out sum))
                    {
                        sum = new double[2];
                        totals[r.resourceName] = sum;
                        order.Add(r.resourceName);
                    }
                    sum[0] += r.amount;
                    sum[1] += r.maxAmount;
                }
            }
            var list = new List<object>();
            foreach (string name in order)
                list.Add(new Obj
                {
                    { "name", name },
                    { "amount", totals[name][0] },
                    { "max", totals[name][1] },
                });
            return list;
        }

        public static Obj OrbitInfo(Orbit o, double ut)
        {
            var d = new Obj
            {
                { "body", o.referenceBody.bodyName },
                { "ap", o.ApA },
                { "pe", o.PeA },
                { "sma", o.semiMajorAxis },
                { "ecc", o.eccentricity },
                { "inc", o.inclination },
                { "lan", o.LAN },
                { "argPe", o.argumentOfPeriapsis },
                { "period", o.eccentricity < 1 ? o.period : double.NaN },
                { "transition", o.patchEndTransition.ToString() },
            };
            CelestialBody body = o.referenceBody;
            // Upper bound of the terrain: the highest the body's surface can reach.
            double terrain = body.pqsController != null
                ? Math.Max(0, body.pqsController.radiusMax - body.Radius)
                : 0;
            double atmosphere = body.atmosphere ? body.atmosphereDepth : 0;
            d["maxTerrain"] = terrain;
            if (body.atmosphere) d["atmHeight"] = atmosphere;
            d["safeAlt"] = Math.Max(terrain, atmosphere);
            if (o.patchEndTransition == Orbit.PatchTransitionType.ENCOUNTER ||
                o.patchEndTransition == Orbit.PatchTransitionType.ESCAPE)
            {
                d["transitionUt"] = o.EndUT;
                if (o.nextPatch != null && o.nextPatch.referenceBody != null)
                    d["nextBody"] = o.nextPatch.referenceBody.bodyName;
            }
            return d;
        }

        static object OrbitNow(Vessel v, double ut)
        {
            Orbit o = v.orbit;
            Obj d = OrbitInfo(o, ut);
            d["timeToAp"] = o.eccentricity < 1 ? o.timeToAp : double.NaN;
            d["timeToPe"] = o.timeToPe;
            d["trueAnomaly"] = o.trueAnomaly * 180.0 / Math.PI;
            d["speed"] = v.obt_speed;
            d["altitude"] = v.altitude;
            d["radius"] = o.radius;
            return d;
        }

        static object Surface(Vessel v)
        {
            CelestialBody body = v.mainBody;
            Vector3d com = v.CoMD;
            Vector3d up = (com - body.position).normalized;
            Vector3d north = Vector3d.Exclude(up,
                body.position + (Vector3d)body.transform.up * body.Radius - com).normalized;
            Quaternion surf = Quaternion.LookRotation(north, up);
            Quaternion rot = Quaternion.Inverse(Quaternion.Euler(90, 0, 0) *
                                                Quaternion.Inverse(v.GetTransform().rotation) *
                                                surf);
            Vector3 e = rot.eulerAngles;

            double lon = v.longitude % 360.0;
            if (lon > 180) lon -= 360;
            if (lon < -180) lon += 360;

            string biome = "";
            try { biome = ScienceUtil.GetExperimentBiomeLocalized(body, v.latitude, v.longitude); }
            catch (Exception) { }

            return new Obj
            {
                { "body", body.bodyName },
                { "lat", v.latitude },
                { "lon", lon },
                { "altitude", v.altitude },
                { "radarAlt", v.heightFromTerrain >= 0 ? v.heightFromTerrain : v.radarAltitude },
                { "terrain", v.terrainAltitude },
                { "verticalSpeed", v.verticalSpeed },
                { "horizontalSpeed", v.horizontalSrfSpeed },
                { "speed", v.srfSpeed },
                { "heading", (double)e.y },
                { "pitch", (double)(e.x > 180 ? 360 - e.x : -e.x) },
                { "roll", (double)(e.z > 180 ? e.z - 360 : e.z) },
                { "biome", biome },
                { "mach", v.mach },
                { "dynPressure", v.dynamicPressurekPa * 1000.0 },   // Pa
                { "staticPressure", v.staticPressurekPa * 1000.0 }, // Pa
                { "atmDensity", v.atmDensity },
                { "extTemp", v.externalTemperature },
                { "gravity", body.gravParameter / Math.Pow(body.Radius + v.altitude, 2) },
                { "atmosphere", body.atmosphere },
                { "atmHeight", body.atmosphere ? body.atmosphereDepth : 0.0 },
            };
        }

        static object Target(Vessel v)
        {
            ITargetable tgt = FlightGlobals.fetch.VesselTarget;
            if (tgt == null) return null;
            var d = new Obj
            {
                { "name", tgt.GetDisplayName().LocalizeRemoveGender() },
                { "kind", tgt is CelestialBody ? "body" : "vessel" },
            };
            Transform tr = tgt.GetTransform();
            if (tr != null)
                d["distance"] = (double)(tr.position - v.GetTransform().position).magnitude;
            d["relSpeed"] = FlightGlobals.ship_tgtVelocity.magnitude;

            Orbit to = tgt.GetOrbit();
            if (to != null)
            {
                d["orbitBody"] = to.referenceBody.bodyName;
                d["ap"] = to.ApA;
                d["pe"] = to.PeA;
                d["inc"] = to.inclination;
                d["period"] = to.eccentricity < 1 ? to.period : double.NaN;
                if (to.referenceBody == v.orbit.referenceBody)
                    d["relInc"] = Vector3d.Angle(v.orbit.GetOrbitNormal(), to.GetOrbitNormal());
            }
            return d;
        }

        static object Nodes(Vessel v, double ut)
        {
            var list = new List<object>();
            PatchedConicSolver solver = v.patchedConicSolver;
            if (solver == null) return list;

            double remainingDv = 0;
            for (int i = 0; i < solver.maneuverNodes.Count; i++)
            {
                ManeuverNode n = solver.maneuverNodes[i];
                double dv = n.DeltaV.magnitude;
                var d = new Obj
                {
                    { "index", i },
                    { "ut", n.UT },
                    { "prograde", n.DeltaV.z },
                    { "normal", n.DeltaV.y },
                    { "radial", n.DeltaV.x },
                    { "dv", dv },
                    { "burnTime", BurnTime(v, dv) },
                };
                if (i == 0) remainingDv = n.GetBurnVector(v.orbit).magnitude;
                if (i == 0) d["remainingDv"] = remainingDv;
                if (n.patch != null)
                    d["patchPeriod"] = n.patch.eccentricity < 1 ? n.patch.period : double.NaN;
                if (n.nextPatch != null) d["after"] = OrbitInfo(n.nextPatch, n.UT);
                list.Add(d);
            }
            return list;
        }

        /// <summary>Burn time for a delta-v using the current stage (rocket equation).</summary>
        static double BurnTime(Vessel v, double dv)
        {
            VesselDeltaV info = v.VesselDeltaV;
            if (info == null || !info.IsReady) return double.NaN;
            double mass = v.GetTotalMass();
            double time = 0;
            List<DeltaVStageInfo> stages = info.OperatingStageInfo;
            // Stages are consumed from the current one (highest number) downwards.
            for (int i = 0; i < stages.Count && dv > 0; i++)
            {
                DeltaVStageInfo s = stages[i];
                if (s.thrustVac <= 0 || s.ispVac <= 0) continue;
                double ve = s.ispVac * 9.80665;
                double stageDv = Math.Min(dv, s.deltaVinVac);
                double m0 = i == 0 ? mass : s.startMass;
                time += m0 * ve / s.thrustVac * (1 - Math.Exp(-stageDv / ve));
                dv -= stageDv;
            }
            return dv > 0.05 ? double.NaN : time;
        }
    }
}
