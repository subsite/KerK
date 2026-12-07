using System;
using System.Collections.Generic;
using UnityEngine;

namespace KSPDashboard
{
    /// <summary>
    /// Small pictures of every celestial body, rendered once from the game's own
    /// map-view models (so planet packs and visual mods are reflected) and served by
    /// the web server as /body/&lt;name&gt;.png.
    /// </summary>
    public class BodyImages
    {
        const int Size = 128;
        // A layer nothing else uses. The body is moved to it for its picture, so that
        // only the body itself is drawn: no neighbours, and no cloud layers from
        // visual mods (those came out dark and hid the surface).
        const int PictureLayer = 31;

        readonly WebServer server;
        readonly Action<string> log;
        int next;
        bool failed;

        /// <summary>0 until every body has a picture; then changes when they are redone.</summary>
        public static int Version { get; private set; }

        public BodyImages(WebServer server, Action<string> log)
        {
            this.server = server;
            this.log = log;
            Version = 0;
        }

        /// <summary>Renders at most one body per call; call from Update.</summary>
        public void Update()
        {
            if (failed || Version != 0) return;
            // Any scene that has the map-view models will do, not only flight.
            GameScenes scene = HighLogic.LoadedScene;
            if (scene == GameScenes.FLIGHT ? !FlightGlobals.ready
                : scene != GameScenes.SPACECENTER && scene != GameScenes.TRACKSTATION)
                return;
            List<CelestialBody> bodies = FlightGlobals.Bodies;
            if (bodies == null || bodies.Count == 0 || Sun.Instance == null) return;
            Light sunLight = FindSunLight();
            if (sunLight == null) return; // an unlit picture would be black; try again later
            if (next >= bodies.Count)
            {
                Version = Environment.TickCount | 1;
                log("Rendered " + bodies.Count + " body pictures");
                return;
            }
            try
            {
                CelestialBody body = bodies[next];
                byte[] png = Render(body, sunLight);
                if (png != null) server.Extra["/body/" + body.bodyName + ".png"] = png;
            }
            catch (Exception e)
            {
                failed = true;
                log("Could not render body pictures: " + e);
            }
            next++;
        }

        /// <summary>
        /// The one directional light the game uses for all map-view bodies. It points
        /// from the sun towards whatever the view is focused on, so other bodies are
        /// normally lit from the wrong side; Render turns it for each picture.
        /// </summary>
        static Light FindSunLight()
        {
            Light best = null;
            foreach (Light light in UnityEngine.Object.FindObjectsOfType<Light>())
            {
                if (!light.isActiveAndEnabled || light.type != LightType.Directional ||
                    (light.cullingMask & (1 << 10)) == 0)
                    continue;
                if (best == null || light.intensity > best.intensity) best = light;
            }
            return best;
        }

        static byte[] Render(CelestialBody body, Light sunLight)
        {
            if (body.scaledBody == null) return null;
            Vector3 center = body.scaledBody.transform.position;
            float radius = (float)(body.Radius * ScaledSpace.InverseScaleFactor);

            // Look from the sun's side, along the real direction of sunlight at this body.
            Vector3 forward = sunLight != null ? sunLight.transform.forward : Vector3.forward;
            CelestialBody sun = Sun.Instance.sun;
            if (sun != null && sun != body && sun.scaledBody != null)
            {
                Vector3 fromSun = center - sun.scaledBody.transform.position;
                if (fromSun.sqrMagnitude > 0) forward = fromSun.normalized;
            }


            var go = new GameObject("KSPDashboard body camera");
            RenderTexture rt = RenderTexture.GetTemporary(Size, Size, 24);
            RenderTexture previous = RenderTexture.active;
            Texture2D tex = null;
            try
            {
                // Looking along the sunlight shows the fully lit side.
                Camera cam = go.AddComponent<Camera>();
                cam.enabled = false;
                cam.orthographic = true;
                cam.orthographicSize = radius * 1.02f;
                cam.nearClipPlane = radius * 0.5f;
                cam.farClipPlane = radius * 8f;
                cam.cullingMask = 1 << PictureLayer;
                cam.clearFlags = CameraClearFlags.SolidColor;
                cam.backgroundColor = Color.black;
                cam.allowHDR = false;
                cam.transform.position = center - forward * radius * 4f;
                cam.transform.rotation = Quaternion.LookRotation(forward,
                    body.scaledBody.transform.up);
                cam.targetTexture = rt;

                // The game (or a visual mod drawing the body itself) switches off the
                // renderer of bodies it is not showing; switch it on for this one render.
                Renderer renderer = body.scaledBody.GetComponent<Renderer>();
                bool wasEnabled = renderer == null || renderer.enabled;
                if (renderer != null) renderer.enabled = true;
                Quaternion lightRotation = sunLight != null
                    ? sunLight.transform.rotation
                    : Quaternion.identity;
                if (sunLight != null) sunLight.transform.rotation = cam.transform.rotation;
                int bodyLayer = body.scaledBody.layer;
                int lightMask = sunLight != null ? sunLight.cullingMask : 0;
                body.scaledBody.layer = PictureLayer;
                if (sunLight != null) sunLight.cullingMask = lightMask | (1 << PictureLayer);
                try
                {
                    cam.Render();
                }
                finally
                {
                    if (renderer != null) renderer.enabled = wasEnabled;
                    if (sunLight != null) sunLight.transform.rotation = lightRotation;
                    body.scaledBody.layer = bodyLayer;
                    if (sunLight != null) sunLight.cullingMask = lightMask;
                }

                RenderTexture.active = rt;
                tex = new Texture2D(Size, Size, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, Size, Size), 0, 0);
                tex.Apply();
                cam.targetTexture = null;
                return tex.EncodeToPNG();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(rt);
                if (tex != null) UnityEngine.Object.Destroy(tex);
                UnityEngine.Object.Destroy(go);
            }
        }
    }
}
