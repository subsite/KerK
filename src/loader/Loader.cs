using System;
using System.IO;
using System.Reflection;
using UnityEngine;

[assembly: AssemblyTitle("KSPDashboard")]
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: KSPAssembly("KSPDashboard", 0, 1)]
// Makes KSP load MechJeb2 first, and refuse to load this plugin without it.
[assembly: KSPAssemblyDependency("MechJeb2", 2, 15)]

namespace KSPDashboard
{
    /// <summary>
    /// The only part KSP loads itself. All real code lives in PluginData/Core.bin, a
    /// normal .NET assembly with an extension KSP ignores. The loader loads it from
    /// memory and loads it again whenever the file changes, so a new build takes
    /// effect without restarting the game.
    ///
    /// Contract with the core: a public class KSPDashboard.Core with a constructor
    /// taking the mod folder, and public Update() and Stop() methods, all called on
    /// the Unity main thread.
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Instantly, true)]
    public class DashboardLoader : MonoBehaviour
    {
        string modDir;
        string corePath;
        DateTime loadedStamp;
        float nextCheck;
        Action update;
        Action stop;
        bool updateFailed;

        static void Log(string msg)
        {
            Debug.Log("[KSPDashboard] " + msg);
        }

        void Awake()
        {
            DontDestroyOnLoad(gameObject);
            string pluginDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            modDir = Path.GetDirectoryName(pluginDir);
            corePath = Path.Combine(Path.Combine(modDir, "PluginData"), "Core.bin");
            if (!File.Exists(corePath)) Log("Core not found: " + corePath);
        }

        void Update()
        {
            if (update != null)
            {
                try
                {
                    update();
                }
                catch (Exception e)
                {
                    if (!updateFailed) Log("Core update failed (logged once): " + e);
                    updateFailed = true;
                }
            }

            if (Time.unscaledTime < nextCheck) return;
            nextCheck = Time.unscaledTime + 1f;
            try
            {
                // The build replaces the file in one step (rename), so a changed
                // timestamp always means a complete new file.
                if (!File.Exists(corePath)) return;
                DateTime stamp = File.GetLastWriteTimeUtc(corePath);
                if (stamp != loadedStamp) Load(stamp);
            }
            catch (Exception e)
            {
                Log("Could not check for a new core: " + e.Message);
            }
        }

        void Load(DateTime stamp)
        {
            bool reload = update != null;
            Unload();
            loadedStamp = stamp;
            try
            {
                Assembly asm = Assembly.Load(File.ReadAllBytes(corePath));
                Type type = asm.GetType("KSPDashboard.Core", true);
                object core = Activator.CreateInstance(type, modDir);
                update = (Action)Delegate.CreateDelegate(typeof(Action), core, "Update");
                stop = (Action)Delegate.CreateDelegate(typeof(Action), core, "Stop");
                updateFailed = false;
                Log((reload ? "Reloaded" : "Loaded") + " core " + asm.GetName().Version);
            }
            catch (Exception e)
            {
                update = null;
                stop = null;
                Exception inner = e is TargetInvocationException && e.InnerException != null
                    ? e.InnerException
                    : e;
                Log("Could not load core: " + inner);
            }
        }

        void Unload()
        {
            if (stop != null)
            {
                try { stop(); }
                catch (Exception e) { Log("Core stop failed: " + e); }
            }
            update = null;
            stop = null;
        }

        void OnDestroy()
        {
            Unload();
        }
    }
}
