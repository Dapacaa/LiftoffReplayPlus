using System.Collections.Generic;
using UnityEngine;
using static LiftoffGhostLines.GhostLinesPlugin;

namespace LiftoffGhostLines
{
    // Mouse-hover readouts: drone speed on a replay race line, and speed plus
    // stick position on a stick graph. Overlays only queue a tooltip while they
    // draw; DrawHoverTooltip paints it last so no other mod window covers it.
    public partial class GhostLinePoller
    {
        private const float RACE_LINE_HOVER_PX = 10f;
        private const int RACE_LINE_HOVER_MAX_RAYCASTS = 12;
        private const float RACE_LINE_TIP_SCALE = 2f;
        private const float STICK_GRAPH_TIP_SCALE = 1.25f;

        private bool hoverTipActive;
        private string hoverTipTitle;
        private Color hoverTipTitleColor;
        private string hoverTipBody;
        private float hoverTipAlpha;
        private float hoverTipScale = 1f;
        // Window the tooltip sits outside of (zero width: none).
        private Rect hoverTipAvoid;
        private GUIStyle hoverTipStyle;

        private int raceLineHoverFrame = -1;
        private bool raceLineHoverFound;
        private GhostLineEntry raceLineHoverEntry;
        private Vector2 raceLineHoverPoint;
        private float raceLineHoverSpeed;

        private struct RaceLineHoverCandidate
        {
            public float d2;
            public GhostLineEntry entry;
            public Vector2 screen;
            public Vector3 world;
            public float time;
        }

        private readonly List<RaceLineHoverCandidate> raceLineHoverCandidates = new List<RaceLineHoverCandidate>();

        private void QueueHoverTooltip(string title, Color titleColor, string body, float alpha, float scale)
        {
            QueueHoverTooltip(title, titleColor, body, alpha, scale, default(Rect));
        }

        private void QueueHoverTooltip(string title, Color titleColor, string body, float alpha, float scale, Rect avoid)
        {
            hoverTipAvoid = avoid;
            hoverTipActive = true;
            hoverTipTitle = title;
            hoverTipTitleColor = titleColor;
            hoverTipBody = body;
            hoverTipAlpha = alpha;
            hoverTipScale = scale;
        }

        internal static string FormatHoverSpeed(float speedMps)
        {
            return IsFinite(speedMps) ? (speedMps * 3.6f).ToString("0") + " km/h" : "-- km/h";
        }

        // Throttle has no spring: its full travel reads 0% (idle) to 100%.
        // Yaw, roll and pitch spring back to centre, so they read signed like the
        // graph's axis (-100% to +100%), with the side it is pushed to.
        internal static string FormatStickAxis(int channel, float v)
        {
            v = Mathf.Clamp(v, -1f, 1f);
            if (channel == 0)
                return "Throttle " + Mathf.RoundToInt((v + 1f) * 50f) + "%";
            string name = channel == 1 ? "Yaw" : channel == 2 ? "Roll" : "Pitch";
            int pct = Mathf.RoundToInt(v * 100f);
            if (pct == 0)
                return name + " 0% (center)";
            string side = channel == 3 ? (pct > 0 ? "fwd" : "back") : (pct > 0 ? "right" : "left");
            return name + " " + (pct > 0 ? "+" : "") + pct + "% (" + side + ")";
        }

        // Called inside the stick graph loop once the plot is drawn.
        private void DrawStickGraphHover(StickGraphState g, Rect plot, float lapStart, float lapDuration,
            float alpha, bool covered, Event e)
        {
            if (covered || g.dragging || g.dragCandidate || g.resizing || g.edgeHover != 0 ||
                g.channelDropdown || g.pilotDropdown || !plot.Contains(e.mousePosition))
                return;
            float f = Mathf.Clamp01((e.mousePosition.x - plot.x) / Mathf.Max(plot.width, 1f));
            float t = lapStart + f * lapDuration;
            float v = Mathf.Clamp(SampleStickChannel(g.pilot, t, g.channel), -1f, 1f);
            float x = Mathf.Round(e.mousePosition.x);
            float y = plot.y + (1f - (v + 1f) * 0.5f) * plot.height;

            GUI.color = darkMode
                ? new Color(1f, 1f, 1f, 0.45f * alpha)
                : new Color(0f, 0f, 0f, 0.45f * alpha);
            GUI.DrawTexture(new Rect(x, plot.y, 1f, plot.height), whiteTex);
            GUI.color = darkMode ? new Color(0f, 0f, 0f, alpha) : new Color(1f, 1f, 1f, alpha);
            GUI.DrawTexture(new Rect(x - 3f, y - 3f, 7f, 7f), whiteTex);
            Color dot = PilotTraceColor(g.pilot);
            dot.a = alpha;
            GUI.color = dot;
            GUI.DrawTexture(new Rect(x - 2f, y - 2f, 5f, 5f), whiteTex);

            float speed = SampleDroneSpeedAtTime(g.pilot, t);
            string body = (t - lapStart).ToString("0.00") + "s\n" +
                FormatHoverSpeed(speed) + "\n" +
                FormatStickAxis(g.channel, v);
            QueueHoverTooltip(g.pilot.pilotName, g.pilot.color, body, alpha, STICK_GRAPH_TIP_SCALE, g.rect);
        }

        // Nearest race line point under the mouse, worked out once per frame from
        // the exact points the line draws (smoothed or raw). With "lines through
        // objects" off, a point hidden behind geometry is skipped like the line is.
        private void UpdateRaceLineHover(Vector2 mouse)
        {
            if (raceLineHoverFrame == Time.frameCount)
                return;
            raceLineHoverFrame = Time.frameCount;
            raceLineHoverFound = false;
            raceLineHoverEntry = null;
            raceLineHoverCandidates.Clear();

            // Not while the right mouse button turns the camera. The cursor's
            // idle hide doesn't matter: the readout stays while the mouse rests.
            if (!replayReady || cameraLookDragActive || Input.GetMouseButton(1) ||
                IsDroneLabelInteractionBlocked(mouse) || IsUiBlockedFor(-1, mouse))
                return;
            Camera cam = MainCameraCached();
            if (cam == null)
                return;

            Matrix4x4 vp = cam.projectionMatrix * cam.worldToCameraMatrix;
            Rect px = cam.pixelRect;
            float screenH = Screen.height;
            float maxD2 = RACE_LINE_HOVER_PX * RACE_LINE_HOVER_PX;

            foreach (GhostLineEntry entry in entries)
            {
                if (entry == null || !entry.visible || entry.lineObject == null || !entry.lineObject.activeInHierarchy)
                    continue;
                Vector3[] pts = entry.drawnLinePositions;
                if (pts == null || pts.Length < 2 || entry.stateTimes == null || entry.originalPositions == null)
                    continue;
                if (entry.drawnLineTimes == null || entry.drawnLineTimes.Length != pts.Length)
                    entry.drawnLineTimes = ComputeLineVertexTimes(entry, pts);
                float[] times = entry.drawnLineTimes;

                // Best hit per stretch of line under the mouse, so a line passing
                // under it twice (behind a wall and in front of it) offers both
                // spots to the occlusion check.
                RaceLineHoverCandidate run = default(RaceLineHoverCandidate);
                bool inRun = false;
                Vector2 prev = Vector2.zero;
                bool prevOk = false;
                for (int i = 0; i < pts.Length; i++)
                {
                    Vector3 p = pts[i];
                    float cw = vp.m30 * p.x + vp.m31 * p.y + vp.m32 * p.z + vp.m33;
                    bool ok = cw > 0.05f;
                    Vector2 sp = Vector2.zero;
                    if (ok)
                    {
                        float cx = vp.m00 * p.x + vp.m01 * p.y + vp.m02 * p.z + vp.m03;
                        float cy = vp.m10 * p.x + vp.m11 * p.y + vp.m12 * p.z + vp.m13;
                        sp.x = px.x + (cx / cw * 0.5f + 0.5f) * px.width;
                        sp.y = screenH - (px.y + (cy / cw * 0.5f + 0.5f) * px.height);
                    }
                    bool hit = false;
                    if (ok && prevOk)
                    {
                        Vector2 ab = sp - prev;
                        float len2 = ab.sqrMagnitude;
                        float u = len2 > 0.0001f ? Mathf.Clamp01(Vector2.Dot(mouse - prev, ab) / len2) : 0f;
                        Vector2 c = prev + ab * u;
                        float d2 = (mouse - c).sqrMagnitude;
                        if (d2 < maxD2)
                        {
                            hit = true;
                            if (!inRun || d2 < run.d2)
                            {
                                run.d2 = d2;
                                run.entry = entry;
                                run.screen = c;
                                run.world = Vector3.Lerp(pts[i - 1], p, u);
                                run.time = Mathf.Lerp(times[i - 1], times[i], u);
                            }
                            inRun = true;
                        }
                    }
                    if (!hit && inRun)
                    {
                        raceLineHoverCandidates.Add(run);
                        inRun = false;
                    }
                    prev = sp;
                    prevOk = ok;
                }
                if (inRun)
                    raceLineHoverCandidates.Add(run);
            }
            if (raceLineHoverCandidates.Count == 0)
                return;
            raceLineHoverCandidates.Sort((x, y) => x.d2.CompareTo(y.d2));

            Vector3 camPos = cam.transform.position;
            int checks = Mathf.Min(raceLineHoverCandidates.Count, RACE_LINE_HOVER_MAX_RAYCASTS);
            for (int k = 0; k < checks; k++)
            {
                RaceLineHoverCandidate c = raceLineHoverCandidates[k];
                if (!linesThroughObjects && IsLinePointOccluded(camPos, c.world))
                    continue;
                raceLineHoverFound = true;
                raceLineHoverEntry = c.entry;
                raceLineHoverPoint = c.screen;
                raceLineHoverSpeed = SampleDroneSpeedAtTime(c.entry, c.time);
                return;
            }
        }

        // Stops a little short of the point so the ground or a gate the line
        // touches doesn't count as covering it.
        private static bool IsLinePointOccluded(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            float dist = d.magnitude;
            if (dist < 0.3f)
                return false;
            return Physics.Raycast(from, d / dist, dist - 0.25f, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore);
        }

        // Called last in OnGUI: queues the race line readout when no overlay
        // claimed the hover, then paints whichever tooltip is queued.
        private void DrawHoverTooltip()
        {
            Event e = Event.current;
            if (e.type != EventType.Repaint)
                return;
            if (!hoverTipActive)
            {
                UpdateRaceLineHover(e.mousePosition);
                if (raceLineHoverFound && raceLineHoverEntry != null)
                {
                    Vector2 c = raceLineHoverPoint;
                    GUI.color = new Color(0f, 0f, 0f, 0.85f);
                    GUI.DrawTexture(new Rect(c.x - 4f, c.y - 4f, 9f, 9f), whiteTex);
                    GUI.color = Color.white;
                    GUI.DrawTexture(new Rect(c.x - 3f, c.y - 3f, 7f, 7f), whiteTex);
                    Color pc = raceLineHoverEntry.color;
                    pc.a = 1f;
                    GUI.color = pc;
                    GUI.DrawTexture(new Rect(c.x - 2f, c.y - 2f, 5f, 5f), whiteTex);
                    QueueHoverTooltip(raceLineHoverEntry.pilotName, raceLineHoverEntry.color,
                        FormatHoverSpeed(raceLineHoverSpeed), 1f, RACE_LINE_TIP_SCALE);
                }
            }
            if (!hoverTipActive)
                return;
            hoverTipActive = false;

            EnsureSettingsStyles();
            if (hoverTipStyle == null)
                hoverTipStyle = new GUIStyle(settingsTooltipStyle);
            float scale = hoverTipScale;
            hoverTipStyle.fontSize = Mathf.RoundToInt(Mathf.Max(settingsTooltipStyle.fontSize, 10) * scale);
            hoverTipStyle.normal.textColor = settingsTooltipStyle.normal.textColor;

            float alpha = hoverTipAlpha;
            string title = string.IsNullOrEmpty(hoverTipTitle) ? null : hoverTipTitle;
            GUIContent bodyContent = new GUIContent(hoverTipBody ?? "");
            Vector2 bodySize = hoverTipStyle.CalcSize(bodyContent);
            Vector2 titleSize = title != null ? hoverTipStyle.CalcSize(new GUIContent(title)) : Vector2.zero;
            float pad = 6f * scale;
            float tipW = Mathf.Max(bodySize.x, titleSize.x) + pad * 2f;
            float tipH = bodySize.y + titleSize.y + 6f * scale;
            Vector2 mouse = e.mousePosition;
            float tipX = Mathf.Clamp(mouse.x - tipW * 0.5f, 4f, Screen.width - tipW - 4f);
            float tipY;
            if (hoverTipAvoid.width > 0f)
            {
                // Just outside the hovered window (above it, else below it) so
                // the tooltip never covers the trace being read.
                tipY = hoverTipAvoid.y - 6f - tipH;
                if (tipY < 4f)
                    tipY = hoverTipAvoid.yMax + 6f;
                if (tipY + tipH > Screen.height - 4f)
                    tipY = mouse.y - 14f - tipH;
            }
            else
            {
                // Centred above the cursor; drops below it only at the top edge.
                tipY = mouse.y - 14f - tipH;
                if (tipY < 4f)
                    tipY = mouse.y + 22f;
            }
            tipY = Mathf.Clamp(tipY, 4f, Screen.height - tipH - 4f);
            Rect tip = new Rect(tipX, tipY, tipW, tipH);

            if (darkMode)
            {
                // Same fill as the mod's dark windows (ThemePanelBg).
                GUI.color = new Color(0.12f, 0.12f, 0.13f, 0.96f * alpha);
                GUI.DrawTexture(tip, whiteTex);
                // Same border as the mod's dark windows (ThemePanelBorder).
                GUI.color = new Color(0.48f, 0.48f, 0.5f, 0.6f * alpha);
                GUI.DrawTexture(new Rect(tip.x, tip.y, tip.width, 1f), whiteTex);
                GUI.DrawTexture(new Rect(tip.x, tip.yMax - 1f, tip.width, 1f), whiteTex);
                GUI.DrawTexture(new Rect(tip.x, tip.y, 1f, tip.height), whiteTex);
                GUI.DrawTexture(new Rect(tip.xMax - 1f, tip.y, 1f, tip.height), whiteTex);
            }
            else
            {
                GUI.color = new Color(0f, 0f, 0f, alpha);
                GUI.DrawTexture(new Rect(tip.x - 1f, tip.y - 1f, tip.width + 2f, tip.height + 2f), whiteTex);
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.DrawTexture(tip, whiteTex);
            }

            float y = tip.y + 3f * scale;
            if (title != null)
            {
                // Pilot name in the pilot's colour, kept readable on the tooltip.
                Color tc = hoverTipTitleColor;
                tc = darkMode ? Color.Lerp(tc, Color.white, 0.2f) : Color.Lerp(tc, Color.black, 0.35f);
                tc.a = alpha;
                GUI.color = Color.white;
                Color oldText = hoverTipStyle.normal.textColor;
                hoverTipStyle.normal.textColor = tc;
                GUI.Label(new Rect(tip.x + pad, y, tip.width - pad * 2f, titleSize.y), title, hoverTipStyle);
                hoverTipStyle.normal.textColor = oldText;
                y += titleSize.y;
            }
            GUI.color = new Color(1f, 1f, 1f, alpha);
            GUI.Label(new Rect(tip.x + pad, y, tip.width - pad * 2f, bodySize.y), bodyContent, hoverTipStyle);
            GUI.color = Color.white;
        }
    }
}
