using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Reflection;
using UnityEngine;

// The automatic build/revision numbers record when this build was compiled.
[assembly: AssemblyTitle("KerK.Core")]
[assembly: AssemblyVersion("0.1.*")]

namespace KerK
{
    /// <summary>
    /// Entry point of the reloadable part, created by KerKLoader. Owns the web
    /// server and, on the Unity main thread, executes incoming commands and
    /// broadcasts telemetry. Stop() must release everything, because a newer copy
    /// of this class is started right after it.
    /// </summary>
    public class Core
    {
        const int MaxCommandsPerFrame = 20;

        /// <summary>Local time this core was compiled, shown in the panel.</summary>
        public static readonly string BuildTime = ReadBuildTime();

        WebServer server;
        BodyImages bodyImages;
        LinkWindow link;
        IPAddress bind;
        string webRoot;
        string cfgPath;
        int port;
        float interval = 0.2f;
        float nextSend;
        readonly HashSet<string> loggedErrors = new HashSet<string>();

        public static void Log(string msg)
        {
            Debug.Log("[KerK] " + msg);
        }

        static string ReadBuildTime()
        {
            // "0.1.*" encodes days since 2000-01-01 and half the seconds since midnight.
            Version v = Assembly.GetExecutingAssembly().GetName().Version;
            return new DateTime(2000, 1, 1).AddDays(v.Build).AddSeconds(v.Revision * 2)
                .ToString("yyyy-MM-dd HH:mm:ss");
        }

        public Core(string modDir)
        {
            string webRoot = Path.Combine(modDir, "Web");
            string cfgPath = Path.Combine(Path.Combine(modDir, "PluginData"), "settings.cfg");

            int port = 8090;
            string bindText = "127.0.0.1";
            double rate = 5;
            try
            {
                ConfigNode cfg = File.Exists(cfgPath) ? ConfigNode.Load(cfgPath) : null;
                if (cfg != null)
                {
                    cfg.TryGetValue("port", ref port);
                    cfg.TryGetValue("bind", ref bindText);
                    cfg.TryGetValue("rate", ref rate);
                }
                else
                {
                    cfg = new ConfigNode();
                    cfg.AddValue("port", port, "TCP port of the panel");
                    cfg.AddValue("bind", bindText,
                        "127.0.0.1 = this computer only, 0.0.0.0 = whole network");
                    cfg.AddValue("rate", rate, "telemetry updates per second");
                    Directory.CreateDirectory(Path.GetDirectoryName(cfgPath));
                    cfg.Save(cfgPath);
                }
            }
            catch (Exception e)
            {
                Log("Could not read settings, using defaults: " + e.Message);
            }
            interval = (float)(1.0 / Math.Max(1, Math.Min(50, rate)));

            if (!IPAddress.TryParse(bindText.Trim(), out bind)) bind = IPAddress.Loopback;
            this.webRoot = webRoot;
            this.cfgPath = cfgPath;
            this.port = port;
            MechJebLink.Load(modDir, Log);
            string error = StartServer(port);
            link = LinkWindow.Create(ChangePort);
            ShowLink(error);
        }

        /// <summary>Starts a server on the port; returns what went wrong, or null.</summary>
        string StartServer(int onPort)
        {
            try
            {
                var started = new WebServer(bind, onPort, webRoot, Log);
                started.Start();
                // Only now is the old one given up, so a port that cannot be used
                // leaves the panel where it was.
                if (server != null) server.Stop();
                server = started;
                port = onPort;
                bodyImages = new BodyImages(server, Log);
                Log("Panel at http://" + (bind.Equals(IPAddress.Any) ? "localhost" : bind.ToString()) +
                    ":" + port + "/  (files: " + webRoot + ", core built " + BuildTime + ")");
                return null;
            }
            catch (Exception e)
            {
                Log("Could not start server on " + bind + ":" + onPort + ": " + e.Message);
                return "Could not listen on port " + onPort + " (" + e.Message + ").";
            }
        }

        void ShowLink(string error)
        {
            const string cfg = "GameData/KerK/PluginData/settings.cfg";
            if (server == null)
                link.Show(new string[0], port, "The panel is not running. " + error +
                    " Try another port.");
            else
                link.Show(LinkWindow.Urls(bind, port), port, bind.Equals(IPAddress.Any) ? "" :
                    "Only this computer can open it. For other devices, set bind = 0.0.0.0 in " +
                    cfg + " and restart the game.");
        }

        /// <summary>
        /// Moves the panel to another port, from the window in the game, and keeps
        /// the choice in the settings file. Returns what went wrong, or null.
        /// </summary>
        string ChangePort(int newPort)
        {
            if (newPort < 1024 || newPort > 65535) return "The port must be 1024 to 65535.";
            if (server != null && newPort == port) return null;
            string error = StartServer(newPort);
            if (error != null) return error;
            ShowLink(null);
            try
            {
                ConfigNode cfg = File.Exists(cfgPath) ? ConfigNode.Load(cfgPath) : null;
                if (cfg == null) cfg = new ConfigNode();
                cfg.SetValue("port", newPort.ToString(), true);
                cfg.Save(cfgPath);
            }
            catch (Exception e)
            {
                Log("Could not save the port: " + e.Message);
                return "Now on port " + newPort + ", but the setting could not be saved.";
            }
            return null;
        }

        public void Stop()
        {
            if (server != null) server.Stop();
            server = null;
            if (link != null) link.Close();
            link = null;
        }

        public void Update()
        {
            if (server == null) return;

            Incoming msg;
            for (int n = 0; n < MaxCommandsPerFrame && server.Inbox.TryDequeue(out msg); n++)
                HandleMessage(msg);

            Commands.Tick();
            bodyImages.Update();
            if (Time.unscaledTime < nextSend) return;
            nextSend = Time.unscaledTime + interval;
            if (server.ClientCount == 0) return;
            try
            {
                server.Broadcast(Json.Write(Telemetry.Build(LogOnce)));
            }
            catch (Exception e)
            {
                LogOnce("telemetry", e);
            }
        }

        void HandleMessage(Incoming msg)
        {
            var reply = new Dictionary<string, object> { { "type", "reply" } };
            try
            {
                var req = Json.Parse(msg.Text) as Dictionary<string, object>;
                if (req == null) throw new ArgumentException("Request must be a JSON object");
                object id;
                req.TryGetValue("id", out id);
                reply["id"] = id;
                object cmd, args;
                req.TryGetValue("cmd", out cmd);
                req.TryGetValue("args", out args);
                if (!(cmd is string)) throw new ArgumentException("Missing 'cmd'");
                reply["result"] = Commands.Execute((string)cmd,
                    new Args(args as Dictionary<string, object>), msg.Client);
                reply["ok"] = true;
            }
            catch (Exception e)
            {
                reply["ok"] = false;
                reply["error"] = e is CommandException || e is ArgumentException ||
                                 e is FormatException
                    ? e.Message
                    : e.GetType().Name + ": " + e.Message;
                if (!(e is CommandException)) Log("Command failed: " + e);
            }
            msg.Client.Send(Json.Write(reply));
        }

        void LogOnce(string where, Exception e)
        {
            if (loggedErrors.Add(where + e.GetType().Name))
                Log("Error in " + where + " (logged once): " + e);
        }
    }

    /// <summary>An expected failure whose message is meant for the panel user.</summary>
    public class CommandException : Exception
    {
        public CommandException(string message) : base(message) { }
    }
}
