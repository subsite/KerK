using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using KSP.UI.Screens;
using UnityEngine;

namespace KerK
{
    /// <summary>
    /// The mod's only presence in the game: a button in the toolbar that opens a
    /// small window with the panel's address, to open in a browser or to copy.
    /// Close() must remove all of it, because a reloaded core makes its own.
    /// </summary>
    public class LinkWindow : MonoBehaviour
    {
        const string Title = "KerK - Kerbal Kneeboard";
        const int IconSize = 38;

        string[] urls = new string[0];
        string note = "";
        string portText = "";
        string portError = "";
        Func<int, string> changePort;
        ApplicationLauncherButton button;
        Texture2D icon;
        bool open;
        bool uiHidden;
        Rect rect = new Rect(Screen.width - 420, 60, 360, 10);
        int windowId;

        /// <summary>
        /// changePort moves the panel to the port typed in the window; it returns
        /// what went wrong, or null.
        /// </summary>
        public static LinkWindow Create(Func<int, string> changePort)
        {
            var go = new GameObject("KerK link window");
            DontDestroyOnLoad(go);
            var window = go.AddComponent<LinkWindow>();
            window.changePort = changePort;
            return window;
        }

        /// <summary>
        /// Sets the addresses the server answers on (none when it is not running),
        /// its port, and a note to show under them.
        /// </summary>
        public void Show(string[] urls, int port, string note)
        {
            this.urls = urls;
            this.note = note;
            portText = port.ToString();
        }

        public void Close()
        {
            Destroy(gameObject);
        }

        /// <summary>
        /// The panel's addresses: the one it is bound to, or, bound to every
        /// interface, this computer's name for itself and each of its network
        /// addresses, which are the ones other devices can use.
        /// </summary>
        public static string[] Urls(IPAddress bind, int port)
        {
            var hosts = new List<string>();
            if (!bind.Equals(IPAddress.Any))
            {
                hosts.Add(IPAddress.IsLoopback(bind) ? "localhost" : bind.ToString());
            }
            else
            {
                hosts.Add("localhost");
                try
                {
                    foreach (NetworkInterface nic in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        if (nic.OperationalStatus != OperationalStatus.Up) continue;
                        if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                        foreach (UnicastIPAddressInformation a in nic.GetIPProperties().UnicastAddresses)
                        {
                            if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                            if (IPAddress.IsLoopback(a.Address)) continue;
                            string host = a.Address.ToString();
                            if (!hosts.Contains(host)) hosts.Add(host);
                        }
                    }
                }
                catch (Exception)
                {
                    // The local address is still right; the others are only missing.
                }
            }
            var list = new string[hosts.Count];
            for (int i = 0; i < list.Length; i++) list[i] = "http://" + hosts[i] + ":" + port + "/";
            return list;
        }

        void Awake()
        {
            windowId = GetInstanceID();
            icon = DrawIcon();
            GameEvents.onGUIApplicationLauncherReady.Add(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(ForgetButton);
            GameEvents.onHideUI.Add(HideUI);
            GameEvents.onShowUI.Add(ShowUI);
            AddButton();
        }

        void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(ForgetButton);
            GameEvents.onHideUI.Remove(HideUI);
            GameEvents.onShowUI.Remove(ShowUI);
            if (button != null && ApplicationLauncher.Instance != null)
                ApplicationLauncher.Instance.RemoveModApplication(button);
            button = null;
            if (icon != null) Destroy(icon);
        }

        void AddButton()
        {
            if (button != null || !ApplicationLauncher.Ready) return;
            button = ApplicationLauncher.Instance.AddModApplication(
                () => { open = true; }, () => { open = false; },
                null, null, null, null,
                ApplicationLauncher.AppScenes.ALWAYS, icon);
            if (open) button.SetTrue(false);
        }

        void ForgetButton() { button = null; }
        void HideUI() { uiHidden = true; }
        void ShowUI() { uiHidden = false; }

        void OnGUI()
        {
            if (!open || uiHidden) return;
            if (HighLogic.Skin != null) GUI.skin = HighLogic.Skin;
            rect = GUILayout.Window(windowId, rect, DrawWindow, Title, GUILayout.Width(360));
        }

        void DrawWindow(int id)
        {
            GUILayout.BeginVertical();
            if (urls.Length > 0)
                GUILayout.Label(urls.Length == 1 ? "Open the panel in a browser:" :
                    "Open the panel in a browser. The first address is for this computer, " +
                    "the others for devices on your network:");
            foreach (string url in urls)
            {
                GUILayout.BeginHorizontal();
                // A text field, so that the address can also be selected by hand.
                GUILayout.TextField(url, GUILayout.ExpandWidth(true));
                if (GUILayout.Button("Open", GUILayout.Width(56))) Application.OpenURL(url);
                if (GUILayout.Button("Copy", GUILayout.Width(56))) GUIUtility.systemCopyBuffer = url;
                GUILayout.EndHorizontal();
            }
            if (note.Length > 0) GUILayout.Label(note);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Port", GUILayout.Width(40));
            portText = GUILayout.TextField(portText, 5, GUILayout.Width(70));
            if (GUILayout.Button("Apply", GUILayout.Width(70)))
            {
                int port;
                portError = int.TryParse(portText.Trim(), out port)
                    ? changePort(port) ?? ""
                    : "The port must be a number.";
            }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (portError.Length > 0) GUILayout.Label(portError);
            GUILayout.BeginHorizontal();
            GUILayout.Label("Version " + Release.Version);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("Close", GUILayout.Width(70)))
            {
                open = false;
                if (button != null) button.SetFalse(false);
            }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
            GUI.DragWindow();
        }

        /// <summary>
        /// The toolbar picture, drawn here so that the mod ships no image file: a
        /// kneeboard, which is a clipboard with a few lines of writing.
        /// </summary>
        static Texture2D DrawIcon()
        {
            var clear = new Color(0f, 0f, 0f, 0f);
            var board = new Color(0.82f, 0.86f, 0.91f, 1f);
            var edge = new Color(0.08f, 0.10f, 0.13f, 1f);
            var clip = new Color(0.48f, 0.53f, 0.60f, 1f);
            var ink = new Color(0.16f, 0.20f, 0.25f, 1f);
            var accent = new Color(0.25f, 0.62f, 0.95f, 1f);

            var pixels = new Color[IconSize * IconSize];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = clear;
            // Rows count from the bottom of the picture.
            Fill(pixels, 6, 2, 31, 33, edge);
            Fill(pixels, 7, 3, 30, 32, board);
            Fill(pixels, 13, 30, 24, 36, edge);
            Fill(pixels, 14, 31, 23, 35, clip);
            Fill(pixels, 11, 24, 26, 25, accent);
            Fill(pixels, 11, 19, 26, 20, ink);
            Fill(pixels, 11, 14, 22, 15, ink);
            Fill(pixels, 11, 9, 26, 10, ink);

            var tex = new Texture2D(IconSize, IconSize, TextureFormat.ARGB32, false);
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        static void Fill(Color[] pixels, int x0, int y0, int x1, int y1, Color color)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                    pixels[y * IconSize + x] = color;
        }
    }
}
