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
        // The probe: B solar panel, O body, W boom and antenna.
        static readonly string[] Probe =
        {
            "....W....", "BB..W..BB", "BB.OOO.BB", "BBWOOOWBB", "BB.OOO.BB", "BB.....BB",
        };

        /// <summary>
        /// The toolbar picture, drawn here so that the mod ships no image file: the
        /// name KerK over two orbits, with a probe at the end of a transfer from the
        /// inner one to the outer one.
        /// </summary>
        static Texture2D DrawIcon()
        {
            const float inner = 10f, outer = 15.5f, line = 1.2f, arc = 2f;
            const float tilt = 62f * Mathf.Deg2Rad;
            const int textY = 13;
            var grey = new Color(0.67f, 0.71f, 0.75f, 1f);
            var blue = new Color(0.49f, 0.75f, 1f, 1f);
            var halo = new Color(0.07f, 0.09f, 0.11f, 0.9f);
            float cos = Mathf.Cos(tilt), sin = Mathf.Sin(tilt);
            // The transfer is half an ellipse that touches both orbits: half its
            // long axis, half its short one, and where its middle is.
            float a = (inner + outer) / 2, b = Mathf.Sqrt(inner * outer), shift = -(outer - inner) / 2;

            // Rows count from the bottom of the picture.
            var pixels = new Color[IconSize * IconSize];
            Paint(pixels, grey, (dx, dy) => Ring(dx, dy, inner, inner, line));
            Paint(pixels, grey, (dx, dy) => Ring(dx, dy, outer, outer, line));
            Paint(pixels, blue, (dx, dy) =>
            {
                float u = dx * cos + dy * sin, w = -dx * sin + dy * cos;
                return w >= 0 && Ring(u - shift, w, a, b, arc);
            });

            // K e r K: 7 + 6 + 5 + 7 pixels wide with one between, 28 in all. The
            // probe sits where the transfer meets the outer orbit.
            var marks = new Color[IconSize * IconSize];
            var ink = new Dictionary<char, Color> { { 'X', Color.white } };
            Sprite(marks, 5, textY, GlyphK, ink);
            Sprite(marks, 13, textY, GlyphE, ink);
            Sprite(marks, 20, textY, GlyphR, ink);
            Sprite(marks, 26, textY, GlyphK, ink);
            Sprite(marks, Mathf.RoundToInt(IconSize / 2f - outer * cos - 4.5f),
                Mathf.RoundToInt(IconSize / 2f - outer * sin - 3f), Probe,
                new Dictionary<char, Color>
                {
                    { 'B', new Color(0.62f, 0.82f, 1f, 1f) },
                    { 'O', new Color(1f, 0.62f, 0.24f, 1f) },
                    { 'W', Color.white },
                });
            // A dark rim keeps them clear of the orbits and of the toolbar.
            for (int i = 0; i < marks.Length; i++)
            {
                if (marks[i].a == 0) continue;
                int x = i % IconSize, y = i / IconSize;
                for (int oy = -1; oy <= 1; oy++)
                    for (int ox = -1; ox <= 1; ox++)
                        if (x + ox >= 0 && x + ox < IconSize && y + oy >= 0 && y + oy < IconSize)
                            pixels[(y + oy) * IconSize + x + ox] = halo;
            }
            for (int i = 0; i < marks.Length; i++)
                if (marks[i].a > 0) pixels[i] = marks[i];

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

        /// <summary>Whether a point is on the line of an ellipse around the middle.</summary>
        static bool Ring(float u, float w, float a, float b, float width)
        {
            return Sq(u / (a + width / 2)) + Sq(w / (b + width / 2)) <= 1 &&
                   Sq(u / (a - width / 2)) + Sq(w / (b - width / 2)) >= 1;
        }

        /// <summary>Paints a shape over what is there, with smooth edges.</summary>
        static void Paint(Color[] pixels, Color color, Func<float, float, bool> inside)
        {
            for (int y = 0; y < IconSize; y++)
            {
                for (int x = 0; x < IconSize; x++)
                {
                    float a = Coverage(x, y, inside);
                    if (a <= 0) continue;
                    Color old = pixels[y * IconSize + x];
                    float k = old.a * (1 - a), sum = a + k;
                    pixels[y * IconSize + x] = new Color(
                        (color.r * a + old.r * k) / sum, (color.g * a + old.g * k) / sum,
                        (color.b * a + old.b * k) / sum, sum);
                }
            }
        }

        /// <summary>
        /// Puts a small picture's pixels in place, its bottom left corner at x, y;
        /// each letter of its rows is a color, and any other character nothing.
        /// </summary>
        static void Sprite(Color[] marks, int x, int y, string[] rows, Dictionary<char, Color> colors)
        {
            for (int r = 0; r < rows.Length; r++)
            {
                for (int c = 0; c < rows[r].Length; c++)
                {
                    Color color;
                    if (colors.TryGetValue(rows[r][c], out color))
                        marks[(y + rows.Length - 1 - r) * IconSize + x + c] = color;
                }
            }
        }
    }
}
