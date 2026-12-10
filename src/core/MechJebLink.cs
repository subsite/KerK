using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace KerK
{
    using Obj = Dictionary<string, object>;

    /// <summary>
    /// The core's side of MechJeb. MechJeb is optional: everything that uses its
    /// types is compiled into a separate assembly (PluginData/MechJeb.bin, class
    /// KerK.MechJebBridge), which is only loaded when the game has MechJeb. Without
    /// it the planner and readout panels say so, and the rest works as usual.
    /// </summary>
    public static class MechJebLink
    {
        const string Missing = "MechJeb is not installed";

        static Func<Vessel, object> status;
        static Func<Vessel, object> itemValues;
        static Func<string, Args, Vessel, WsClient, object> execute;
        static string reason = Missing;

        public static bool Installed
        {
            get { return execute != null; }
        }

        /// <summary>Loads the MechJeb part when the game has MechJeb.</summary>
        public static void Load(string modDir, Action<string> log)
        {
            try
            {
                Assembly mechJeb = Find("MechJeb2");
                if (mechJeb == null)
                {
                    log("MechJeb is not installed: its panels stay off");
                    return;
                }
                string path = Path.Combine(Path.Combine(modDir, "PluginData"), "MechJeb.bin");
                if (!File.Exists(path))
                {
                    reason = "KerK's MechJeb part is missing (PluginData/MechJeb.bin)";
                    log(reason);
                    return;
                }

                // The MechJeb part refers to this assembly by its name, which is new
                // in every build. The game has it loaded from memory only, so it is
                // handed over here in case the runtime does not find it by itself.
                Assembly self = Assembly.GetExecutingAssembly();
                ResolveEventHandler resolve = (sender, args) =>
                    new AssemblyName(args.Name).Name == self.GetName().Name ? self : null;
                AppDomain.CurrentDomain.AssemblyResolve += resolve;
                try
                {
                    Type bridge = Assembly.Load(File.ReadAllBytes(path))
                        .GetType("KerK.MechJebBridge", true);
                    var s = Bind<Func<Vessel, object>>(bridge, "Status");
                    var i = Bind<Func<Vessel, object>>(bridge, "ItemValues");
                    var e = Bind<Func<string, Args, Vessel, WsClient, object>>(bridge, "Execute");
                    // Touches MechJeb's types now, so that a MechJeb this build does
                    // not fit fails here and not in the middle of a flight.
                    s(null);
                    status = s;
                    itemValues = i;
                    execute = e;
                }
                finally
                {
                    AppDomain.CurrentDomain.AssemblyResolve -= resolve;
                }
                log("MechJeb " + mechJeb.GetName().Version + " found: planner and readouts are on");
            }
            catch (Exception e)
            {
                Exception inner = e is TargetInvocationException && e.InnerException != null
                    ? e.InnerException
                    : e;
                reason = "KerK could not use this MechJeb version (see KSP.log)";
                log("Could not load the MechJeb part: " + inner);
            }
        }

        static Assembly Find(string name)
        {
            foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
                if (a.GetName().Name == name) return a;
            return null;
        }

        static T Bind<T>(Type type, string method) where T : class
        {
            return (T)(object)Delegate.CreateDelegate(typeof(T), type, method);
        }

        /// <summary>Telemetry: "installed" is about the game, "available" the vessel.</summary>
        public static object Status(Vessel v)
        {
            if (status == null)
                return new Obj { { "installed", false }, { "available", false }, { "reason", reason } };
            var d = (Obj)status(v);
            d["installed"] = true;
            return d;
        }

        /// <summary>Whether this vessel has a MechJeb that can be used.</summary>
        public static bool AvailableFor(Vessel v)
        {
            if (status == null || v == null) return false;
            object available;
            return ((Obj)status(v)).TryGetValue("available", out available) && available is bool &&
                   (bool)available;
        }

        public static object ItemValues(Vessel v)
        {
            return itemValues != null ? itemValues(v) : null;
        }

        public static object Execute(string cmd, Args a, Vessel v, WsClient client)
        {
            if (execute == null) throw new CommandException(reason);
            return execute(cmd, a, v, client);
        }
    }
}
