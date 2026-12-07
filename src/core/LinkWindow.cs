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

        // The letters of the toolbar picture, drawn by hand for its 38 pixels.
        static readonly string[] GlyphK =
        {
            "XX...XX", "XX..XX.", "XX.XX..", "XXXX...", "XXX....", "XXX....",
            "XXXX...", "XX.XX..", "XX..XX.", "XX...XX", "XX...XX",
        };
        static readonly string[] GlyphE =
        {
            ".XXXX.", "XX..XX", "XX..XX", "XXXXXX", "XX....", "XX....", "XX..XX", ".XXXX.",
        };
        static readonly string[] GlyphR =
        {
            "XX.XX", "XXXXX", "XXX..", "XX...", "XX...", "XX...", "XX...", "XX...",
        };

        /// <summary>
        /// The toolbar picture, drawn here so that the mod ships no image file: the
        /// name KerK with an orbit passing behind it and a craft on the orbit.
        /// </summary>
        static Texture2D DrawIcon()
        {
            const float rx = 16.5f, ry = 11f, width = 1.8f, craft = 2.6f;
            const float tilt = 24f * Mathf.Deg2Rad, craftAt = 42f * Mathf.Deg2Rad;
            const int textY = 13;
            var ring = new Color(0.49f, 0.75f, 1f, 1f);
            var halo = new Color(0.07f, 0.09f, 0.11f, 0.9f);
            var dot = new Color(1f, 0.62f, 0.24f, 1f);
            float cos = Mathf.Cos(tilt), sin = Mathf.Sin(tilt);

            // Rows count from the bottom of the picture.
            var pixels = new Color[IconSize * IconSize];
            for (int y = 0; y < IconSize; y++)
            {
                for (int x = 0; x < IconSize; x++)
                {
                    float a = Coverage(x, y, (dx, dy) =>
                    {
                        float u = dx * cos + dy * sin, w = -dx * sin + dy * cos;
                        return Sq(u / (rx + width / 2)) + Sq(w / (ry + width / 2)) <= 1 &&
                               Sq(u / (rx - width / 2)) + Sq(w / (ry - width / 2)) >= 1;
                    });
                    pixels[y * IconSize + x] = new Color(ring.r, ring.g, ring.b, a);
                }
            }

            // K e r K: 7 + 6 + 5 + 7 pixels wide with one between, 28 in all. The
            // dark rim keeps the letters clear of the orbit and of the toolbar.
            var text = new bool[IconSize * IconSize];
            Glyph(text, 5, textY, GlyphK);
            Glyph(text, 13, textY, GlyphE);
            Glyph(text, 20, textY, GlyphR);
            Glyph(text, 26, textY, GlyphK);
            for (int i = 0; i < text.Length; i++)
            {
                if (!text[i]) continue;
                int x = i % IconSize, y = i / IconSize;
                for (int oy = -1; oy <= 1; oy++)
                    for (int ox = -1; ox <= 1; ox++)
                        if (x + ox >= 0 && x + ox < IconSize && y + oy >= 0 && y + oy < IconSize)
                            pixels[(y + oy) * IconSize + x + ox] = halo;
            }
            for (int i = 0; i < text.Length; i++)
                if (text[i]) pixels[i] = Color.white;

            float cx = rx * Mathf.Cos(craftAt) * cos - ry * Mathf.Sin(craftAt) * sin;
            float cy = rx * Mathf.Cos(craftAt) * sin + ry * Mathf.Sin(craftAt) * cos;
            for (int y = 0; y < IconSize; y++)
            {
                for (int x = 0; x < IconSize; x++)
                {
                    float a = Coverage(x, y, (dx, dy) => Sq(dx - cx) + Sq(dy - cy) <= craft * craft);
                    if (a <= 0) continue;
                    Color old = pixels[y * IconSize + x];
                    pixels[y * IconSize + x] = new Color(
                        dot.r * a + old.r * (1 - a), dot.g * a + old.g * (1 - a),
                        dot.b * a + old.b * (1 - a), Mathf.Max(a, old.a));
                }
            }

            var tex = new Texture2D(IconSize, IconSize, TextureFormat.ARGB32, false);
            tex.SetPixels(pixels);
            tex.Apply();
            return tex;
        }

        static float Sq(float v) { return v * v; }

        /// <summary>
        /// How much of a pixel a shape covers, for smooth edges: the share of 16
        /// points in it that are inside. The shape is asked about points measured
        /// from the middle of the picture.
        /// </summary>
        static float Coverage(int x, int y, Func<float, float, bool> inside)
        {
            int hits = 0;
            for (int i = 0; i < 4; i++)
                for (int j = 0; j < 4; j++)
                    if (inside(x + (i + 0.5f) / 4 - IconSize / 2f, y + (j + 0.5f) / 4 - IconSize / 2f))
                        hits++;
            return hits / 16f;
        }

        /// <summary>Marks a letter's pixels, its bottom left corner at x, y.</summary>
        static void Glyph(bool[] text, int x, int y, string[] rows)
        {
            for (int r = 0; r < rows.Length; r++)
                for (int c = 0; c < rows[r].Length; c++)
                    if (rows[r][c] == 'X')
                        text[(y + rows.Length - 1 - r) * IconSize + x + c] = true;
        }
    }
}
