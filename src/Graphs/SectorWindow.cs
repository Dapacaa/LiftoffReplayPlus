using System.Collections.Generic;
using UnityEngine;
using Debug = LiftoffGhostLines.ModLog;
using static LiftoffGhostLines.GhostLinesPlugin;

namespace LiftoffGhostLines
{
    // Replay sector heatmap: one bar per pilot, split into sectors (gate to
    // gate), each coloured by how far that pilot was off the best time for the
    // sector. With a race loaded the gate times are the game's own recorded
    // passes (RaceSplits.cs); without one, each pilot's recorded path is run
    // through the track's checkpoint trigger volumes instead.
    public partial class GhostLinePoller
    {
        private const float SECTOR_WINDOW_MIN_W = 320f;
        private const float SECTOR_WINDOW_MIN_H = 110f;
        // A crossing this close to lap start or finish is the start/finish gate.
        private const float SECTOR_EDGE_SKIP = 0.25f;
        private const float SECTOR_REENTRY_GAP = 0.5f;
        private const float SECTOR_SAME_GATE_GAP = 0.05f;
        // Percent over the sector's best time where the colour reaches yellow, then red.
        private const float SECTOR_YELLOW_PCT = 0.04f;
        private const float SECTOR_RED_PCT = 0.10f;

        private bool sectorWindowOpen;
        private Rect sectorRect = new Rect(-1f, -1f, SECTOR_DEFAULT_W, 165f);
        // Default spot: bottom-left, beside the playback bar.
        private const float SECTOR_DEFAULT_W = 710f;
        private const float SECTOR_DEFAULT_X = 46f;
        private const float SECTOR_SCREEN_MARGIN = 12f;   // ClampGraphRect's edge margin
        private const float SECTOR_BAR_GAP = 24f;
        private float sectorFade = 1f;
        private bool sectorPinned;
        private bool sectorDragging;
        private Vector2 sectorDragOffset;
        private Rect sectorDragStartRect;
        private bool sectorResizing;
        private int sectorResizeEdge;
        private int sectorEdgeHover;
        private Vector2 sectorResizeStartMouse;
        private Rect sectorResizeStartRect;

        private class SectorPilot
        {
            public GhostLineEntry entry;
            public float lapStart;
            public float[] bounds;   // sector boundaries in state time; NaN = not found
            public float[] times;    // sector durations; NaN = unknown
            public float lapTime = float.NaN;
        }

        private readonly List<SectorPilot> sectorPilots = new List<SectorPilot>();
        private float[] sectorBest = new float[0];
        // Sum of the best time in every split; NaN unless each has one.
        private float sectorBestLap = float.NaN;
        private SectorPilot[] sectorBestBy = new SectorPilot[0];
        private float[] sectorRefWidths = new float[0];
        private int sectorCount;
        private int sectorGateCount;
        private long sectorSignature = long.MinValue;
        // Colour against the delta reference pilot (settings panel target) when
        // one is set, else against the best time anyone set in each sector.
        private bool sectorVsRef = true;
        private SectorPilot sectorRefPilot;
        private float[] sectorCompare = new float[0];
        private bool sectorFitHeight = true;
        private int sectorFitRows = -1;
        private GUIStyle sectorNameStyle;
        private GUIStyle sectorTitleStyle;
        // Fitted row height: tall rows for a few pilots, shrinking toward the
        // minimum so a full lobby doesn't make the window huge.
        private const float SECTOR_ROW_H = 28f;
        private const float SECTOR_FIT_ROW_H = 53f;
        private const float SECTOR_FIT_BARS_H = 212f;

        // Right-click menu on a sector cell.
        private bool sectorMenuOpen;
        private Rect sectorMenuRect;
        private SectorPilot sectorMenuPilot;
        private int sectorMenuIndex = -1;
        private string sectorMenuLabel = "";

        private void ToggleSectorWindow()
        {
            sectorWindowOpen = !sectorWindowOpen;
            if (sectorWindowOpen)
            {
                sectorFade = 1f;
                sectorSignature = long.MinValue;
                sectorFitHeight = true;
                EnsureSectorRect(true);
                uiFrontLayer = UI_LAYER_STICKGRAPH;
            }
        }

        private bool SectorWindowVisible => replayReady && sectorWindowOpen && sectorFade > 0.01f;

        private void EnsureSectorRect(bool initPosition)
        {
            if (initPosition && sectorRect.x < 0f && !RestoreSectorWindowRect())
                PlaceSectorWindowDefault();
            sectorRect.width = Mathf.Max(sectorRect.width, SECTOR_WINDOW_MIN_W);
            sectorRect.height = Mathf.Max(sectorRect.height, SECTOR_WINDOW_MIN_H);
            sectorRect = ClampGraphRect(sectorRect);
        }

        // Where the user last moved or resized the window, if they have.
        private bool RestoreSectorWindowRect()
        {
            if (Prefs.splitsWindowCustomizedConfig == null || !Prefs.splitsWindowCustomizedConfig.Value)
                return false;
            float x = Prefs.splitsWindowXConfig.Value, y = Prefs.splitsWindowYConfig.Value;
            float w = Prefs.splitsWindowWidthConfig.Value, h = Prefs.splitsWindowHeightConfig.Value;
            if (!IsFinite(x) || !IsFinite(y) || !IsFinite(w) || !IsFinite(h))
                return false;
            sectorRect = new Rect(Mathf.Clamp01(x) * Screen.width, Mathf.Clamp01(y) * Screen.height,
                Mathf.Clamp(w, SECTOR_WINDOW_MIN_W, Mathf.Max(SECTOR_WINDOW_MIN_W, Screen.width - 24f)),
                Mathf.Clamp(h, SECTOR_WINDOW_MIN_H, Mathf.Max(SECTOR_WINDOW_MIN_H, Screen.height - 24f)));
            return true;
        }

        private void SaveSectorWindowRect()
        {
            if (Prefs.splitsWindowCustomizedConfig == null)
                return;
            Prefs.splitsWindowCustomizedConfig.Value = true;
            Prefs.splitsWindowXConfig.Value = Mathf.Clamp01(sectorRect.x / Mathf.Max(1f, Screen.width));
            Prefs.splitsWindowYConfig.Value = Mathf.Clamp01(sectorRect.y / Mathf.Max(1f, Screen.height));
            Prefs.splitsWindowWidthConfig.Value = sectorRect.width;
            Prefs.splitsWindowHeightConfig.Value = sectorRect.height;
            Prefs.RequestSave();
        }

        // Bottom-left corner, left of the playback bar. Narrower when the bar
        // leaves less room; above the bar when even the minimum width won't fit.
        private void PlaceSectorWindowDefault()
        {
            float w = SECTOR_DEFAULT_W;
            float h = sectorRect.height;
            float x = SECTOR_DEFAULT_X;
            float bottom = Screen.height - SECTOR_SCREEN_MARGIN;
            ComputePlaybackBar(out float barX, out float barY, out float barW, out float barH,
                out Rect _, out float _, out float _, out float _);
            bool barBeside = barY < bottom && barY + barH > bottom - h;
            if (barBeside && barX < x + w + SECTOR_BAR_GAP && barX + barW > x)
            {
                float room = barX - SECTOR_BAR_GAP - x;
                if (room >= SECTOR_WINDOW_MIN_W)
                    w = room;
                else
                    bottom = barY - SECTOR_SCREEN_MARGIN;
            }
            sectorRect = new Rect(x, bottom - h, w, h);
        }

        // ---- data -------------------------------------------------------------

        private long ComputeSectorSignature()
        {
            long sig = GhostLineEntry.entriesEpoch * 1000003L + entries.Count;
            sig = sig * 31 + (sectorVsRef && referenceEntry != null ? referenceEntry.hash : 0);
            sig = sig * 31 + (sectorVsRef ? 1 : 0);
            foreach (GhostLineEntry entry in entries)
            {
                if (entry == null)
                    continue;
                sig = sig * 31 + entry.hash;
                sig = sig * 31 + (entry.stateTimes != null ? entry.stateTimes.Length : -1);
                sig = sig * 31 + (entry.built ? 1 : 0);
            }
            return sig;
        }

        private void RefreshSectorsIfNeeded()
        {
            long sig = ComputeSectorSignature();
            if (sig == sectorSignature)
                return;
            sectorSignature = sig;
            try { RebuildSectors(); }
            catch (System.Exception ex)
            {
                sectorPilots.Clear();
                sectorCount = 0;
                sectorBestLap = float.NaN;
                ModLog.LogFile("[GhostLines] sectors rebuild EX " + ex);
            }
        }

        private void RebuildSectors()
        {
            sectorPilots.Clear();
            sectorCount = 0;
            sectorBestLap = float.NaN;

            // Every checkpoint trigger volume on the track, grouped per checkpoint.
            var gates = new List<Collider[]>();
            RaceCheckpoint[] cps = Object.FindObjectsOfType<RaceCheckpoint>();
            for (int i = 0; i < cps.Length; i++)
            {
                if (cps[i] == null)
                    continue;
                Collider[] all = cps[i].GetComponentsInChildren<Collider>(true);
                var triggers = new List<Collider>();
                for (int k = 0; k < all.Length; k++)
                    if (all[k] != null && all[k].isTrigger)
                        triggers.Add(all[k]);
                if (triggers.Count == 0)
                    triggers.AddRange(all);
                if (triggers.Count > 0)
                    gates.Add(triggers.ToArray());
            }
            sectorGateCount = gates.Count;

            // The game's own pass times along the race's checkpoint order when
            // there is a race; path crossings of every checkpoint otherwise.
            sectorRefPilot = null;
            string noCourse = null;
            List<CoursePassage> course = null;
            // Own call so a game update that renames the race fields only
            // costs this path, not the window.
            try { course = BuildRaceCourse(cps, out noCourse); }
            catch (System.Exception ex) { noCourse = ex.GetType().Name; }
            if (course != null)
            {
                if (BuildRaceSectors(course))
                {
                    if (sectorVsRef && referenceEntry != null)
                        foreach (SectorPilot sp in sectorPilots)
                            if (sp.entry == referenceEntry)
                                sectorRefPilot = sp;
                    FinishSectors();
                    return;
                }
                sectorPilots.Clear();
                sectorCount = 0;
                sectorGateCount = gates.Count;
            }
            else if (ModLog.DebugEnabled)
                Debug.Log("[GhostLines] sectors: no race course (" + noCourse + "), using checkpoint crossings");

            var crossings = new Dictionary<SectorPilot, List<GateCrossing>>();
            foreach (GhostLineEntry entry in entries)
            {
                if (entry == null || !entry.built || entry.stateTimes == null || entry.originalPositions == null ||
                    entry.stateTimes.Length < 2)
                    continue;
                var sp = new SectorPilot { entry = entry, lapStart = GetGateTimestamp(entry) };
                if (entry.finishTime > 0f)
                    sp.lapTime = entry.finishTime;
                sectorPilots.Add(sp);
                crossings[sp] = FindGateCrossings(entry, sp.lapStart, gates);
            }
            if (sectorPilots.Count == 0)
                return;

            // The reference pilot (ref mode) or the fastest complete lap sets the
            // gate order; the others are matched to it.
            SectorPilot reference = null;
            sectorRefPilot = null;
            if (sectorVsRef && referenceEntry != null)
            {
                foreach (SectorPilot sp in sectorPilots)
                    if (sp.entry == referenceEntry)
                        sectorRefPilot = sp;
                if (sectorRefPilot != null && crossings[sectorRefPilot].Count > 0)
                    reference = sectorRefPilot;
            }
            foreach (SectorPilot sp in sectorPilots)
            {
                if (reference != null && reference == sectorRefPilot)
                    break;
                if (float.IsNaN(sp.lapTime))
                    continue;
                if (reference == null || sp.lapTime < reference.lapTime)
                    reference = sp;
            }
            if (reference == null)
                reference = sectorPilots[0];
            // The gate order comes from whoever registered the most gates (a path
            // can skim past a trigger), so the sectors don't change with the ref
            // pick; the reference/fastest pilot only breaks ties.
            foreach (SectorPilot sp in sectorPilots)
                if (crossings[sp].Count > crossings[reference].Count)
                    reference = sp;
            List<GateCrossing> refSeq = crossings[reference];
            sectorCount = refSeq.Count + 1;
            float refSpan = SectorRaceSpan(reference, float.NaN);

            foreach (SectorPilot sp in sectorPilots)
            {
                List<GateCrossing> seq = crossings[sp];
                sp.bounds = new float[sectorCount + 1];
                sp.bounds[0] = sp.lapStart;
                int[] pair = GateSequenceMatch.Align(refSeq, reference.lapStart, refSpan,
                    seq, sp.lapStart, SectorRaceSpan(sp, refSpan));
                int paired = 0, filled = 0;
                for (int k = 0; k < refSeq.Count; k++)
                {
                    sp.bounds[k + 1] = pair[k] >= 0 ? seq[pair[k]].time : float.NaN;
                    if (pair[k] >= 0)
                        paired++;
                }
                sp.bounds[sectorCount] = float.IsNaN(sp.lapTime) ? float.NaN : sp.lapStart + sp.lapTime;
                for (int k = 1; k < sectorCount; k++)
                {
                    if (!float.IsNaN(sp.bounds[k]) || float.IsNaN(sp.bounds[k - 1]))
                        continue;
                    float hi = float.NaN;
                    for (int m = k + 1; m <= sectorCount && float.IsNaN(hi); m++)
                        hi = sp.bounds[m];
                    if (float.IsNaN(hi))
                        hi = sp.entry.stateTimes[sp.entry.stateTimes.Length - 1];
                    Vector3 refPos = SamplePathPosition(reference.entry, refSeq[k - 1].time);
                    sp.bounds[k] = NearestPathTime(sp.entry, refPos, sp.bounds[k - 1], hi);
                    if (!float.IsNaN(sp.bounds[k]))
                        filled++;
                }
                sp.times = new float[sectorCount];
                for (int k = 0; k < sectorCount; k++)
                {
                    float a = sp.bounds[k], b = sp.bounds[k + 1];
                    sp.times[k] = float.IsNaN(a) || float.IsNaN(b) || b <= a ? float.NaN : b - a;
                }
                if (ModLog.DebugEnabled)
                {
                    Debug.Log("[GhostLines] sectors: " + sp.entry.pilotName + " crossings=" + seq.Count +
                        " paired=" + paired + "/" + refSeq.Count + " filled=" + filled +
                        " missing=" + (refSeq.Count - paired - filled));
                    if (paired < refSeq.Count && sp != reference)
                        Debug.Log("[GhostLines] sectors: " + sp.entry.pilotName + " gates " + DescribeCrossings(seq, sp.lapStart));
                }
            }
            if (ModLog.DebugEnabled)
            {
                Debug.Log("[GhostLines] sectors: ref " + reference.entry.pilotName + " gates " + DescribeCrossings(refSeq, reference.lapStart));
                Debug.Log("[GhostLines] sectors: gates=" + gates.Count + " refCrossings=" + refSeq.Count +
                    " pilots=" + sectorPilots.Count + " ref=" + reference.entry.pilotName);
            }
            FinishSectors();
        }

        // Best time per sector, column widths, the best possible lap, and the
        // row order (fastest lap first).
        private void FinishSectors()
        {
            sectorBest = new float[sectorCount];
            sectorBestBy = new SectorPilot[sectorCount];
            sectorRefWidths = new float[sectorCount];
            sectorCompare = new float[sectorCount];
            float refTotal = 0f;
            for (int k = 0; k < sectorCount; k++)
            {
                sectorBest[k] = float.NaN;
                foreach (SectorPilot sp in sectorPilots)
                {
                    float t = sp.times[k];
                    if (!float.IsNaN(t) && (float.IsNaN(sectorBest[k]) || t < sectorBest[k]))
                    {
                        sectorBest[k] = t;
                        sectorBestBy[k] = sp;
                    }
                }
                sectorCompare[k] = sectorRefPilot != null ? sectorRefPilot.times[k] : sectorBest[k];
                // Column widths follow the best time so every pilot's sector k
                // lines up under the same column.
                float w = !float.IsNaN(sectorBest[k]) ? sectorBest[k] : 1f;
                sectorRefWidths[k] = w;
                refTotal += w;
            }
            for (int k = 0; k < sectorCount; k++)
                sectorRefWidths[k] = refTotal > 0f ? sectorRefWidths[k] / refTotal : 1f / sectorCount;

            // Every split's best time added up; only when each split has one.
            sectorBestLap = sectorCount > 1 ? 0f : float.NaN;
            for (int k = 0; k < sectorCount && !float.IsNaN(sectorBestLap); k++)
                sectorBestLap = float.IsNaN(sectorBest[k]) ? float.NaN : sectorBestLap + sectorBest[k];

            if (sectorPilots.Count != sectorFitRows)
                sectorFitHeight = true;
            sectorPilots.Sort((x, y) =>
            {
                bool xn = float.IsNaN(x.lapTime), yn = float.IsNaN(y.lapTime);
                if (xn != yn) return xn ? 1 : -1;
                return xn ? 0 : x.lapTime.CompareTo(y.lapTime);
            });
        }

        // Race length for the pairing's timing tiebreak: the lap time, else the
        // recorded part of the race, or the reference's when given (an
        // unfinished run is assumed to keep the reference's pace).
        private static float SectorRaceSpan(SectorPilot sp, float fallback)
        {
            if (!float.IsNaN(sp.lapTime))
                return sp.lapTime;
            if (!float.IsNaN(fallback))
                return fallback;
            return sp.entry.stateTimes[sp.entry.stateTimes.Length - 1] - sp.lapStart;
        }

        // "gate@raceTime" per crossing, "3+4@" for gates entered at once (debug log).
        private static string DescribeCrossings(List<GateCrossing> seq, float start)
        {
            var sb = new System.Text.StringBuilder();
            foreach (GateCrossing c in seq)
            {
                if (sb.Length > 0)
                    sb.Append(' ');
                sb.Append(c.gate);
                if (c.alsoGates != null)
                    foreach (int g in c.alsoGates)
                        sb.Append('+').Append(g);
                sb.Append('@').Append((c.time - start).ToString("0.000"));
            }
            return sb.ToString();
        }

        private const float SECTOR_FILL_MAX_DIST = 15f;

        private static Vector3 SamplePathPosition(GhostLineEntry entry, float t)
        {
            float[] times = entry.positionTimes ?? entry.stateTimes;
            Vector3[] pts = entry.originalPositions;
            int n = Mathf.Min(times.Length, pts.Length);
            if (t <= times[0])
                return pts[0];
            if (t >= times[n - 1])
                return pts[n - 1];
            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (times[mid] <= t) lo = mid;
                else hi = mid;
            }
            float span = times[hi] - times[lo];
            return span > 1e-5f ? Vector3.Lerp(pts[lo], pts[hi], (t - times[lo]) / span) : pts[lo];
        }

        // Time on the path nearest to p between t0 and t1; NaN when the path
        // never comes within SECTOR_FILL_MAX_DIST of it.
        private static float NearestPathTime(GhostLineEntry entry, Vector3 p, float t0, float t1)
        {
            float[] times = entry.positionTimes ?? entry.stateTimes;
            Vector3[] pts = entry.originalPositions;
            int n = Mathf.Min(times.Length, pts.Length);
            float bestD = SECTOR_FILL_MAX_DIST * SECTOR_FILL_MAX_DIST;
            float bestT = float.NaN;
            for (int i = 1; i < n; i++)
            {
                if (times[i] <= t0)
                    continue;
                if (times[i - 1] >= t1)
                    break;
                float u;
                float d = DistanceToSegmentSq(p, pts[i - 1], pts[i], out u);
                if (d < bestD)
                {
                    float t = Mathf.Lerp(times[i - 1], times[i], u);
                    if (t > t0 && t < t1)
                    {
                        bestD = d;
                        bestT = t;
                    }
                }
            }
            return bestT;
        }

        private static float DistanceToSegmentSq(Vector3 p, Vector3 a, Vector3 b, out float u)
        {
            Vector3 ab = b - a;
            float len2 = ab.sqrMagnitude;
            u = len2 > 1e-8f ? Mathf.Clamp01(Vector3.Dot(p - a, ab) / len2) : 0f;
            return (a + ab * u - p).sqrMagnitude;
        }

        // Times the path enters each gate volume during the lap, in time order.
        private static List<GateCrossing> FindGateCrossings(GhostLineEntry entry, float lapStart, List<Collider[]> gates)
        {
            var result = new List<GateCrossing>();
            Vector3[] pts = entry.originalPositions;
            float[] times = entry.positionTimes ?? entry.stateTimes;
            int n = Mathf.Min(pts.Length, times.Length);
            float lapEnd = entry.finishTime > 0f ? lapStart + entry.finishTime : times[n - 1];
            for (int g = 0; g < gates.Count; g++)
            {
                Collider[] cols = gates[g];
                Bounds[] wbs = new Bounds[cols.Length];
                for (int c = 0; c < cols.Length; c++)
                    wbs[c] = cols[c] != null ? cols[c].bounds : default(Bounds);
                bool wasInside = false;
                float lastHit = float.NegativeInfinity;
                for (int i = 1; i < n; i++)
                {
                    if (times[i] < lapStart)
                        continue;
                    if (times[i - 1] > lapEnd)
                        break;
                    Vector3 a = pts[i - 1], b = pts[i];
                    float enter = float.NaN;
                    for (int c = 0; c < cols.Length; c++)
                    {
                        float tc;
                        if (cols[c] != null && SegmentHitsCollider(cols[c], wbs[c], a, b, out tc) && (float.IsNaN(enter) || tc < enter))
                            enter = tc;
                    }
                    bool inside = !float.IsNaN(enter);
                    if (inside && !wasInside)
                    {
                        float t = Mathf.Lerp(times[i - 1], times[i], enter);
                        if (t - lastHit > SECTOR_REENTRY_GAP && t > lapStart + SECTOR_EDGE_SKIP && t < lapEnd - SECTOR_EDGE_SKIP)
                            result.Add(new GateCrossing { gate = g, time = t });
                        lastHit = t;
                    }
                    wasInside = inside;
                }
            }
            result.Sort((x, y) => x.time.CompareTo(y.time));
            // Gates entered within the same instant are one crossing that
            // keeps every gate's identity, so pilots who touched them in a
            // different order still pair up.
            for (int i = result.Count - 1; i > 0; i--)
            {
                if (result[i].time - result[i - 1].time < SECTOR_SAME_GATE_GAP)
                {
                    result[i - 1] = result[i - 1].Absorb(result[i]);
                    result.RemoveAt(i);
                }
            }
            return result;
        }

        // Segment a→b against the collider's volume (oriented box for a
        // BoxCollider, world bounds otherwise); t is where it first touches it.
        private static bool SegmentHitsCollider(Collider col, Bounds wb, Vector3 a, Vector3 b, out float t)
        {
            t = 0f;
            Vector3 lo = Vector3.Min(a, b), hi = Vector3.Max(a, b);
            if (hi.x < wb.min.x || lo.x > wb.max.x || hi.y < wb.min.y || lo.y > wb.max.y || hi.z < wb.min.z || lo.z > wb.max.z)
                return false;
            BoxCollider box = col as BoxCollider;
            if (box != null)
            {
                Transform tr = box.transform;
                Vector3 la = tr.InverseTransformPoint(a) - box.center;
                Vector3 lb = tr.InverseTransformPoint(b) - box.center;
                return SegmentHitsBox(la, lb, box.size * 0.5f, out t);
            }
            return SegmentHitsBox(a - wb.center, b - wb.center, wb.extents, out t);
        }

        private static bool SegmentHitsBox(Vector3 a, Vector3 b, Vector3 half, out float t)
        {
            float tMin = 0f, tMax = 1f;
            Vector3 d = b - a;
            for (int axis = 0; axis < 3; axis++)
            {
                float o = a[axis], dir = d[axis], h = Mathf.Abs(half[axis]);
                if (Mathf.Abs(dir) < 1e-7f)
                {
                    if (o < -h || o > h)
                    {
                        t = 0f;
                        return false;
                    }
                    continue;
                }
                float t1 = (-h - o) / dir, t2 = (h - o) / dir;
                if (t1 > t2) { float s = t1; t1 = t2; t2 = s; }
                tMin = Mathf.Max(tMin, t1);
                tMax = Mathf.Min(tMax, t2);
                if (tMin > tMax)
                {
                    t = 0f;
                    return false;
                }
            }
            t = tMin;
            return true;
        }

        // Greener is always faster.
        //   vs best: the best time is green, then yellow and red as it gets slower.
        //   vs ref:  even with the ref is light grey (so the ref's own row is
        //            grey); green when faster, yellow then red when slower. The
        //            ramps are square-rooted so small gaps still show.
        private static Color SectorColor(float time, float compare, bool compareIsBest)
        {
            if (float.IsNaN(time) || float.IsNaN(compare) || compare <= 0f)
                return new Color(0.4f, 0.4f, 0.42f, 1f);
            float over = time / compare - 1f;
            Color green = new Color(0.12f, 0.78f, 0.3f, 1f);
            Color yellow = new Color(0.95f, 0.82f, 0.1f, 1f);
            Color red = new Color(0.9f, 0.18f, 0.15f, 1f);
            if (over > SECTOR_YELLOW_PCT)
                return Color.Lerp(yellow, red, Mathf.Clamp01((over - SECTOR_YELLOW_PCT) / (SECTOR_RED_PCT - SECTOR_YELLOW_PCT)));
            if (compareIsBest)
                return Color.Lerp(green, yellow, Mathf.Clamp01(over / SECTOR_YELLOW_PCT));
            Color even = new Color(0.66f, 0.68f, 0.7f, 1f);
            if (over < 0f)
                return Color.Lerp(even, green, Mathf.Sqrt(Mathf.Clamp01(-over / SECTOR_YELLOW_PCT)));
            return Color.Lerp(even, yellow, Mathf.Sqrt(Mathf.Clamp01(over / SECTOR_YELLOW_PCT)));
        }

        // ---- window -----------------------------------------------------------

        // Hovered section, shown as a highlighted stretch of the pilot's path in
        // the world (whether or not that pilot's race line is turned on).
        private SectorPilot sectorHoverPilot;
        private int sectorHoverIndex = -1;
        private SectorPilot sectorShownPilot;
        private int sectorShownIndex = -1;
        private GameObject sectorHighlightObj;
        private LineRenderer sectorHighlightLine;
        private Material sectorHighlightMat;
        private readonly List<Vector3> sectorHighlightPts = new List<Vector3>();

        private void DrawSectorWindow()
        {
            sectorHoverPilot = null;
            sectorHoverIndex = -1;
            HandleSectorMenuInput();
            DrawSectorWindowImpl();
            DrawSectorMenu();
            if (Event.current.type == EventType.Repaint || !replayReady || !sectorWindowOpen)
                ApplySectorHighlight();
        }

        // Right-clicks on the sector window open its menu, not the camera look.
        private bool IsMouseOverSectorWindow()
        {
            if (!SectorWindowVisible)
                return false;
            Vector2 p = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            return sectorRect.Contains(p) || (sectorMenuOpen && sectorMenuRect.Contains(p));
        }

        private void OpenSectorMenu(SectorPilot sp, int k, Vector2 mouse)
        {
            sectorMenuPilot = sp;
            sectorMenuIndex = k;
            sectorMenuLabel = "Trim playback to split S" + (k + 1);
            float w = settingsSectionStyle.CalcSize(new GUIContent(sectorMenuLabel)).x + 20f;
            const float h = 26f;
            float x = Mathf.Clamp(mouse.x + 2f, 0f, Mathf.Max(0f, Screen.width - w));
            float y = Mathf.Clamp(mouse.y + 2f, 0f, Mathf.Max(0f, Screen.height - h));
            sectorMenuRect = new Rect(x, y, w, h);
            sectorMenuOpen = true;
        }

        private void HandleSectorMenuInput()
        {
            if (!sectorMenuOpen)
                return;
            if (!SectorWindowVisible || sectorMenuPilot == null || !sectorPilots.Contains(sectorMenuPilot))
            {
                sectorMenuOpen = false;
                return;
            }
            Event e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape)
            {
                sectorMenuOpen = false;
                e.Use();
                return;
            }
            if (e.type != EventType.MouseDown)
                return;
            if (sectorMenuRect.Contains(e.mousePosition))
            {
                if (e.button == 0)
                    TrimPlaybackToSector(sectorMenuPilot, sectorMenuIndex);
                sectorMenuOpen = false;
                uiFrontLayer = UI_LAYER_STICKGRAPH;
                e.Use();
            }
            else
                sectorMenuOpen = false;
        }

        private void DrawSectorMenu()
        {
            if (!sectorMenuOpen || Event.current.type != EventType.Repaint)
                return;
            Rect r = sectorMenuRect;
            bool hover = r.Contains(Event.current.mousePosition);
            Color saved = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.2f);
            GUI.DrawTexture(new Rect(r.x + 2f, r.y + 2f, r.width, r.height), whiteTex);
            GUI.color = ThemePanelBg(1f);
            GUI.DrawTexture(r, whiteTex);
            GUI.color = ThemeButtonBorder(1f);
            GUI.DrawTexture(new Rect(r.x, r.y, r.width, 1f), whiteTex);
            GUI.DrawTexture(new Rect(r.x, r.yMax - 1f, r.width, 1f), whiteTex);
            GUI.DrawTexture(new Rect(r.x, r.y, 1f, r.height), whiteTex);
            GUI.DrawTexture(new Rect(r.xMax - 1f, r.y, 1f, r.height), whiteTex);
            Rect item = new Rect(r.x + 2f, r.y + 2f, r.width - 4f, r.height - 4f);
            if (hover)
            {
                GUI.color = new Color(1f, 1f, 1f, 0.18f);
                GUI.DrawTexture(item, whiteTex);
            }
            GUI.color = ThemeLabel(1f);
            GUI.Label(new Rect(item.x + 6f, item.y, item.width - 8f, item.height), sectorMenuLabel, settingsSectionStyle);
            GUI.color = saved;
        }

        // Turns on playback trim and sets it to exactly this pilot's sector k
        // (gate to gate), then jumps to its start.
        private void TrimPlaybackToSector(SectorPilot sp, int k)
        {
            if (sp == null || sp.bounds == null || k < 0 || k + 1 >= sp.bounds.Length ||
                float.IsNaN(sp.bounds[k]) || float.IsNaN(sp.bounds[k + 1]))
                return;
            float start = Mathf.Max(0f, sp.bounds[k] - sp.lapStart);
            float end = sp.bounds[k + 1] - sp.lapStart;
            float nativeMax = GetNativeReplayMaximum(0f);
            if (nativeMax > 0f)
                end = Mathf.Min(end, nativeMax);
            if (end - start < 0.1f)
                return;
            trimEnabled = true;
            trimStart = start;
            trimEnd = end;
            resumePlaybackAfterSeek = overridePlayback ? isPlaying : IsNativeReplayPlaying();
            SeekReplayTimeKeepingPlayback(start);
            resumePlaybackAfterSeek = false;
            if (ModLog.DebugEnabled) Debug.Log("[GhostLines] trim to sector S" + (k + 1) + " of " + sp.entry.pilotName +
                ": " + start.ToString("F3") + " - " + end.ToString("F3"));
        }

        private void ApplySectorHighlight()
        {
            SectorPilot sp = sectorHoverPilot;
            int k = sectorHoverIndex;
            if (sp == null || k < 0 || sp.bounds == null || k + 1 >= sp.bounds.Length ||
                float.IsNaN(sp.bounds[k]) || float.IsNaN(sp.bounds[k + 1]))
            {
                if (sectorHighlightObj != null && sectorHighlightObj.activeSelf)
                    sectorHighlightObj.SetActive(false);
                sectorShownPilot = null;
                sectorShownIndex = -1;
                return;
            }
            if (sectorHighlightObj == null)
            {
                sectorHighlightObj = new GameObject("GhostLines_SectorHighlight");
                sectorHighlightLine = sectorHighlightObj.AddComponent<LineRenderer>();
                sectorHighlightLine.useWorldSpace = true;
                sectorHighlightLine.startWidth = 0.3f;
                sectorHighlightLine.endWidth = 0.3f;
                sectorHighlightLine.numCapVertices = 4;
                sectorHighlightLine.numCornerVertices = 2;
                sectorHighlightLine.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                sectorHighlightLine.receiveShadows = false;
                Shader shader = Shader.Find("Hidden/Internal-Colored");
                if (shader != null)
                {
                    sectorHighlightMat = new Material(shader);
                    sectorHighlightMat.SetInt("_SrcBlend", 5);
                    sectorHighlightMat.SetInt("_DstBlend", 10);
                    sectorHighlightMat.SetInt("_Cull", 0);
                    sectorHighlightMat.SetInt("_ZWrite", 0);
                    // Always on top: the point is to find the stretch on the track.
                    sectorHighlightMat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
                    sectorHighlightMat.SetColor("_Color", Color.white);
                    sectorHighlightMat.renderQueue = 4001;
                    sectorHighlightLine.sharedMaterial = sectorHighlightMat;
                }
                sectorShownPilot = null;
            }
            if (sp != sectorShownPilot || k != sectorShownIndex)
            {
                sectorShownPilot = sp;
                sectorShownIndex = k;
                BuildSectorHighlightPoints(sp.entry, sp.bounds[k], sp.bounds[k + 1]);
                sectorHighlightLine.positionCount = sectorHighlightPts.Count;
                for (int i = 0; i < sectorHighlightPts.Count; i++)
                    sectorHighlightLine.SetPosition(i, sectorHighlightPts[i]);
                Color c = Color.Lerp(sp.entry.color, Color.white, 0.35f);
                c.a = 1f;
                Gradient gr = new Gradient();
                gr.SetKeys(new[] { new GradientColorKey(c, 0f), new GradientColorKey(c, 1f) },
                    new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
                sectorHighlightLine.colorGradient = gr;
            }
            if (!sectorHighlightObj.activeSelf && sectorHighlightPts.Count >= 2)
                sectorHighlightObj.SetActive(true);
        }

        // The drawn line's points (smoothed when smoothing is on) between two
        // state times, falling back to the raw recording when no line was built.
        private void BuildSectorHighlightPoints(GhostLineEntry entry, float t0, float t1)
        {
            sectorHighlightPts.Clear();
            Vector3[] pts = entry.drawnLinePositions;
            float[] times = null;
            if (pts != null && pts.Length >= 2)
            {
                if (entry.drawnLineTimes == null || entry.drawnLineTimes.Length != pts.Length)
                    entry.drawnLineTimes = ComputeLineVertexTimes(entry, pts);
                times = entry.drawnLineTimes;
            }
            else
            {
                pts = entry.originalPositions;
                times = entry.positionTimes ?? entry.stateTimes;
            }
            if (pts == null || times == null)
                return;
            int n = Mathf.Min(pts.Length, times.Length);
            for (int i = 1; i < n; i++)
            {
                float a = times[i - 1], b = times[i];
                if (b < t0)
                    continue;
                if (a > t1)
                    break;
                if (sectorHighlightPts.Count == 0)
                {
                    float u = b > a ? Mathf.Clamp01((t0 - a) / (b - a)) : 0f;
                    sectorHighlightPts.Add(Vector3.Lerp(pts[i - 1], pts[i], u));
                }
                if (b <= t1)
                    sectorHighlightPts.Add(pts[i]);
                else
                {
                    float u = b > a ? Mathf.Clamp01((t1 - a) / (b - a)) : 1f;
                    sectorHighlightPts.Add(Vector3.Lerp(pts[i - 1], pts[i], u));
                    break;
                }
            }
        }

        private void DrawSectorWindowImpl()
        {
            if (!replayReady || !sectorWindowOpen)
                return;
            float alpha = sectorFade;
            if (alpha < 0.01f)
                return;
            EnsureSettingsStyles();
            EnsureSettingsTextures();
            EnsureIcons();
            EnsureSectorRect(true);
            RefreshSectorsIfNeeded();

            Event e = Event.current;
            Vector2 mouse = e.mousePosition;
            Rect panel = sectorRect;
            bool covered = false;
            for (int j = 0; j < stickGraphs.Count; j++)
            {
                if (stickGraphs[j].fadeAmount > 0.01f && !IsStickGraphDocked(stickGraphs[j]) && stickGraphs[j].rect.Contains(mouse))
                {
                    covered = true;
                    break;
                }
            }
            if (!covered && IsUiBlockedFor(UI_LAYER_STICKGRAPH, mouse))
                covered = true;

            Color old = GUI.color;
            GUI.color = new Color(0f, 0f, 0f, 0.12f * alpha);
            GUI.DrawTexture(new Rect(panel.x + 3f, panel.y + 3f, panel.width - 6f, panel.height), whiteTex);
            GUI.color = ThemePanelBg(alpha);
            GUI.DrawTexture(panel, whiteTex);
            GUI.color = ThemePanelBorder(alpha);
            GUI.DrawTexture(new Rect(panel.x, panel.y, panel.width, 1f), whiteTex);
            GUI.DrawTexture(new Rect(panel.x, panel.yMax - 1f, panel.width, 1f), whiteTex);
            GUI.DrawTexture(new Rect(panel.x, panel.y, 1f, panel.height), whiteTex);
            GUI.DrawTexture(new Rect(panel.xMax - 1f, panel.y, 1f, panel.height), whiteTex);

            float titleH = 30f;
            Rect close = new Rect(panel.xMax - 36f, panel.y + 4f, 28f, 22f);
            Rect pin = new Rect(panel.xMax - 64f, panel.y + 5f, 22f, 20f);
            Rect modeBtn = new Rect(pin.x - 76f, pin.y, 70f, pin.height);
            bool inTitleControls = close.Contains(mouse) || pin.Contains(mouse) || modeBtn.Contains(mouse);

            sectorEdgeHover = inTitleControls ? 0 : ComputeWindowResizeEdge(panel, mouse, false);
            DrawWindowResizeBars(panel, sectorResizing ? sectorResizeEdge : sectorEdgeHover, alpha);

            if (!covered && e.type == EventType.MouseDown && e.button == 0 && sectorEdgeHover != 0)
            {
                sectorResizing = true;
                sectorResizeEdge = sectorEdgeHover;
                sectorResizeStartMouse = mouse;
                sectorResizeStartRect = sectorRect;
                uiFrontLayer = UI_LAYER_STICKGRAPH;
                e.Use();
            }
            if (sectorResizing && e.type == EventType.MouseDrag && e.button == 0)
            {
                sectorRect = ApplyWindowResizeDrag(sectorResizeEdge, sectorResizeStartMouse, sectorResizeStartRect,
                    mouse, SECTOR_WINDOW_MIN_W, SECTOR_WINDOW_MIN_H);
                EnsureSectorRect(false);
                e.Use();
            }
            if (sectorResizing && e.type == EventType.MouseUp && e.button == 0)
            {
                sectorResizing = false;
                sectorResizeEdge = 0;
                if (sectorRect != sectorResizeStartRect)
                    SaveSectorWindowRect();
                e.Use();
            }
            if (!covered && e.type == EventType.MouseDown && e.button == 0 && panel.Contains(mouse) &&
                !inTitleControls && sectorEdgeHover == 0 && !sectorResizing && !SectorBarsHit(mouse))
            {
                sectorDragging = true;
                sectorDragOffset = mouse - new Vector2(panel.x, panel.y);
                sectorDragStartRect = sectorRect;
                uiFrontLayer = UI_LAYER_STICKGRAPH;
                e.Use();
            }
            if (sectorDragging && e.type == EventType.MouseDrag && e.button == 0)
            {
                sectorRect.x = mouse.x - sectorDragOffset.x;
                sectorRect.y = mouse.y - sectorDragOffset.y;
                EnsureSectorRect(false);
                e.Use();
            }
            if (sectorDragging && e.type == EventType.MouseUp && e.button == 0)
            {
                sectorDragging = false;
                if (sectorRect != sectorDragStartRect)
                    SaveSectorWindowRect();
                e.Use();
            }
            panel = sectorRect;

            if (sectorTitleStyle == null)
            {
                sectorTitleStyle = new GUIStyle(settingsSmallStyle);
                sectorTitleStyle.fontSize = 13;
                sectorTitleStyle.fontStyle = FontStyle.Bold;
                sectorTitleStyle.alignment = TextAnchor.MiddleLeft;
            }
            sectorTitleStyle.normal.textColor = darkMode ? Color.white : new Color(0.1f, 0.1f, 0.1f);
            GUI.color = new Color(1f, 1f, 1f, alpha * uiFadeAlpha);
            string title = "Splits" + (sectorCount > 1 ? "  (" + sectorCount + ")" : "");
            GUI.Label(new Rect(panel.x + 12f, panel.y + 4f, modeBtn.x - panel.x - 18f, 22f), title, sectorTitleStyle);
            float bestX = panel.x + 12f + sectorTitleStyle.CalcSize(new GUIContent(title)).x + 16f;
            DrawSectorBestLap(new Rect(bestX, panel.y + 4f, modeBtn.x - 10f - bestX, 22f), mouse, covered, alpha);

            bool modeHover = modeBtn.Contains(mouse);
            GUI.color = modeHover ? new Color(1f, 1f, 1f, 0.92f * alpha) : ThemeButtonBg(alpha);
            GUI.DrawTexture(modeBtn, whiteTex);
            GUI.color = ThemeButtonBorder(alpha);
            GUI.DrawTexture(new Rect(modeBtn.x, modeBtn.y, modeBtn.width, 1f), whiteTex);
            GUI.DrawTexture(new Rect(modeBtn.x, modeBtn.yMax - 1f, modeBtn.width, 1f), whiteTex);
            GUI.DrawTexture(new Rect(modeBtn.x, modeBtn.y, 1f, modeBtn.height), whiteTex);
            GUI.DrawTexture(new Rect(modeBtn.xMax - 1f, modeBtn.y, 1f, modeBtn.height), whiteTex);
            GUI.color = modeHover ? new Color(0.1f, 0.1f, 0.1f, alpha) : ThemeLabel(alpha);
            GUI.Label(modeBtn, sectorVsRef ? "vs Ref" : "vs Best", settingsSmallCenterStyle);
            if (!covered && e.type == EventType.MouseDown && e.button == 0 && modeHover)
            {
                sectorVsRef = !sectorVsRef;
                uiFrontLayer = UI_LAYER_STICKGRAPH;
                e.Use();
            }
            if (!covered && modeHover)
                QueueHoverTooltip(null, Color.white, sectorVsRef
                    ? (referenceEntry != null ? "Colours vs the reference pilot (" + referenceEntry.pilotName + ")"
                        : "Colours vs the reference pilot (none set: using best)")
                    : "Colours vs the best time in each split", alpha, STICK_GRAPH_TIP_SCALE, sectorRect);

            if (DrawStyledToggleButton(pin, iconPin, sectorPinned, alpha, !covered, UI_LAYER_STICKGRAPH))
            {
                sectorPinned = !sectorPinned;
                uiFrontLayer = UI_LAYER_STICKGRAPH;
            }
            GUI.color = ThemeCloseLabel(alpha);
            GUI.Label(new Rect(close.x, close.y - 3f, close.width, close.height),
                "x", settingsCloseBigStyle != null ? settingsCloseBigStyle : settingsCloseStyle);
            if (!covered && e.type == EventType.MouseUp && e.button == 0 && close.Contains(mouse))
            {
                sectorWindowOpen = false;
                e.Use();
                GUI.color = old;
                return;
            }

            Rect body = new Rect(panel.x + 10f, panel.y + titleH + 4f, panel.width - 20f, panel.height - titleH - 12f);
            if (sectorPilots.Count == 0 || sectorCount < 2)
            {
                GUI.color = ThemeDimLabel(alpha);
                string msg = sectorPilots.Count == 0 ? "No pilots loaded."
                    : sectorGateCount == 0 ? "No gates found on this track."
                    : "No gate crossings found for these laps.";
                GUI.Label(body, msg, settingsSmallStyle);
                GUI.color = old;
                return;
            }

            if (sectorNameStyle == null)
            {
                sectorNameStyle = new GUIStyle(settingsSmallStyle);
                sectorNameStyle.fontSize = 13;
                sectorNameStyle.fontStyle = FontStyle.Bold;
                sectorNameStyle.alignment = TextAnchor.MiddleLeft;
                sectorNameStyle.clipping = TextClipping.Clip;
            }
            float maxName = 30f, maxLap = 30f;
            for (int r = 0; r < sectorPilots.Count; r++)
            {
                SectorPilot sp = sectorPilots[r];
                maxName = Mathf.Max(maxName, sectorNameStyle.CalcSize(new GUIContent(sp.entry.pilotName ?? "Pilot")).x);
                maxLap = Mathf.Max(maxLap, sectorNameStyle.CalcSize(new GUIContent(SectorLapLabel(sp))).x);
            }
            float nameW = Mathf.Min(maxName + 4f, body.width * 0.35f);
            float lapW = maxLap + 2f;
            const float colGap = 8f;
            float barsW = body.width - nameW - lapW - colGap * 2f;

            const float headerH = 15f;

            int rows = sectorPilots.Count;
            if (sectorFitHeight && !sectorResizing)
            {
                // Window height snaps to the rows; resizing afterwards stretches them.
                sectorFitHeight = false;
                sectorFitRows = rows;
                float fitRowH = Mathf.Clamp(SECTOR_FIT_BARS_H / Mathf.Max(rows, 1), SECTOR_ROW_H, SECTOR_FIT_ROW_H);
                // In the lower half of the screen the window grows and shrinks
                // upward, so one sitting on the bottom edge stays there.
                bool keepBottom = sectorRect.center.y > Screen.height * 0.5f;
                float oldBottom = sectorRect.yMax;
                sectorRect.height = Mathf.Max(SECTOR_WINDOW_MIN_H, titleH + 4f + headerH + rows * fitRowH + 10f);
                if (keepBottom)
                    sectorRect.y = oldBottom - sectorRect.height;
                EnsureSectorRect(false);
                panel = sectorRect;
                body = new Rect(panel.x + 10f, panel.y + titleH + 4f, panel.width - 20f, panel.height - titleH - 12f);
            }

            Rect bars = new Rect(body.x + nameW + colGap, body.y + headerH, barsW, body.height - headerH);
            float rowH = bars.height / rows;
            sectorBarsRect = bars;
            float barH = Mathf.Max(4f, rowH * 0.72f);
            const float gap = 2f;

            DrawSectorLabels(bars, body.y - 1f, headerH, alpha);

            float replayTime;
            bool haveTime = TryGetFrameReplayTime(out replayTime);
            bool mouseInBody = !covered && !sectorDragging && !sectorResizing && sectorEdgeHover == 0 && bars.Contains(mouse);

            for (int r = 0; r < rows; r++)
            {
                SectorPilot sp = sectorPilots[r];
                float rowY = bars.y + r * rowH;
                float y = rowY + (rowH - barH) * 0.5f;
                Rect nameRect = new Rect(body.x, rowY, nameW, rowH);

                Color nameColor = sp.entry.color;
                nameColor = darkMode ? Color.Lerp(nameColor, Color.white, 0.4f) : Color.Lerp(nameColor, Color.black, 0.45f);
                nameColor.a = alpha;
                Color oldText = sectorNameStyle.normal.textColor;
                GUI.color = Color.white;
                sectorNameStyle.normal.textColor = darkMode ? new Color(0f, 0f, 0f, 0.8f * alpha) : new Color(1f, 1f, 1f, 0.8f * alpha);
                GUI.Label(new Rect(nameRect.x + 1f, nameRect.y + 1f, nameRect.width, nameRect.height), sp.entry.pilotName ?? "Pilot", sectorNameStyle);
                sectorNameStyle.normal.textColor = nameColor;
                GUI.Label(nameRect, sp.entry.pilotName ?? "Pilot", sectorNameStyle);

                float x = bars.x;
                float cum = 0f;
                float cellY = Mathf.Round(y);
                float cellH = Mathf.Round(barH);
                for (int k = 0; k < sectorCount; k++)
                {
                    float w = sectorRefWidths[k] * bars.width;
                    // Edges snapped to whole pixels from the running total, so
                    // every separator is exactly `gap` pixels wide.
                    float left = Mathf.Round(bars.x + cum * bars.width);
                    cum += sectorRefWidths[k];
                    float right = Mathf.Round(bars.x + cum * bars.width);
                    if (k > 0) left += gap * 0.5f;
                    if (k < sectorCount - 1) right -= gap * 0.5f;
                    Rect cell = new Rect(left, cellY, Mathf.Max(1f, right - left), cellH);
                    Color c = SectorColor(sp.times[k], sectorCompare[k], sectorRefPilot == null);
                    c.a = 0.9f * alpha;
                    GUI.color = c;
                    GUI.DrawTexture(cell, whiteTex);

                    if (mouseInBody && new Rect(x, rowY, w, rowH).Contains(mouse))
                    {
                        GUI.color = new Color(1f, 1f, 1f, alpha);
                        GUI.DrawTexture(new Rect(cell.x, cell.y, cell.width, 1f), whiteTex);
                        GUI.DrawTexture(new Rect(cell.x, cell.yMax - 1f, cell.width, 1f), whiteTex);
                        GUI.DrawTexture(new Rect(cell.x, cell.y, 1f, cell.height), whiteTex);
                        GUI.DrawTexture(new Rect(cell.xMax - 1f, cell.y, 1f, cell.height), whiteTex);
                        if (!sectorMenuOpen)
                            QueueHoverTooltip(sp.entry.pilotName, sp.entry.color, SectorTooltip(sp, k), alpha,
                                STICK_GRAPH_TIP_SCALE, sectorRect);
                        sectorHoverPilot = sp;
                        sectorHoverIndex = k;
                        // Click: jump the replay to where this pilot starts the sector.
                        if (e.type == EventType.MouseDown && e.button == 0 && !float.IsNaN(sp.bounds[k]))
                        {
                            resumePlaybackAfterSeek = overridePlayback ? isPlaying : IsNativeReplayPlaying();
                            SeekReplayTimeKeepingPlayback(Mathf.Max(0f, sp.bounds[k] - sp.lapStart));
                            resumePlaybackAfterSeek = false;
                            uiFrontLayer = UI_LAYER_STICKGRAPH;
                            e.Use();
                        }
                        // Right-click: menu with "Trim playback to split".
                        if (e.type == EventType.MouseDown && e.button == 1 &&
                            !float.IsNaN(sp.bounds[k]) && !float.IsNaN(sp.bounds[k + 1]))
                        {
                            OpenSectorMenu(sp, k, mouse);
                            uiFrontLayer = UI_LAYER_STICKGRAPH;
                            e.Use();
                        }
                    }
                    x += w;
                }

                // Where this pilot is in the replay right now.
                if (haveTime)
                {
                    float qt = GetGateQueryTimestamp(sp.entry, replayTime);
                    float mx = SectorPlayheadX(sp, qt, bars);
                    if (!float.IsNaN(mx))
                    {
                        GUI.color = darkMode ? new Color(1f, 1f, 1f, 0.9f * alpha) : new Color(0.1f, 0.1f, 0.1f, 0.9f * alpha);
                        GUI.DrawTexture(new Rect(Mathf.Round(mx), y - 2f, 2f, barH + 4f), whiteTex);
                    }
                }

                GUI.color = Color.white;
                sectorNameStyle.normal.textColor = sp == sectorRefPilot ? new Color(0.45f, 0.75f, 1f, alpha) : ThemeLabel(alpha);
                GUI.Label(new Rect(bars.xMax + colGap, rowY, lapW, rowH), SectorLapLabel(sp), sectorNameStyle);
                sectorNameStyle.normal.textColor = oldText;
            }

            GUI.color = old;
        }

        private static readonly int[] SectorLabelSteps = { 1, 2, 5, 10, 20, 50 };

        private void DrawSectorLabels(Rect bars, float y, float h, float alpha)
        {
            int count = sectorCount;
            var centers = new float[count];
            float x = bars.x;
            for (int k = 0; k < count; k++)
            {
                float w = sectorRefWidths[k] * bars.width;
                centers[k] = x + w * 0.5f;
                x += w;
            }
            GUIStyle st = settingsSmallCenterStyle;
            int step = SectorLabelSteps[SectorLabelSteps.Length - 1];
            for (int si = 0; si < SectorLabelSteps.Length; si++)
            {
                int candidate = SectorLabelSteps[si];
                float lastRight = float.NegativeInfinity;
                bool fits = true;
                for (int k = 0; k < count && fits; k++)
                {
                    if (!SectorLabelShown(k, candidate))
                        continue;
                    Rect r = SectorLabelRect(bars, centers[k], y, h, st, k);
                    fits = r.x >= lastRight + 4f;
                    lastRight = r.xMax;
                }
                if (fits)
                {
                    step = candidate;
                    break;
                }
            }
            GUI.color = ThemeDimLabel(alpha);
            float prevRight = float.NegativeInfinity;
            for (int k = 0; k < count; k++)
            {
                if (!SectorLabelShown(k, step))
                    continue;
                Rect r = SectorLabelRect(bars, centers[k], y, h, st, k);
                if (r.x < prevRight + 4f)
                    continue;
                GUI.Label(r, "S" + (k + 1), st);
                prevRight = r.xMax;
            }
        }

        // S1 always; then every step-th sector (S5, S10... for step 5).
        private static bool SectorLabelShown(int k, int step)
        {
            return k == 0 || (k + 1) % step == 0;
        }

        private static Rect SectorLabelRect(Rect bars, float center, float y, float h, GUIStyle st, int k)
        {
            float w = st.CalcSize(new GUIContent("S" + (k + 1))).x + 2f;
            float x = Mathf.Clamp(center - w * 0.5f, bars.x, bars.xMax - w);
            return new Rect(x, y, w, h);
        }

        private GUIStyle sectorBestLabelStyle;
        private GUIStyle sectorBestValueStyle;
        private static readonly string[] SectorBestPrefixes = { "Best possible lap", "Best possible", "Best" };

        // "Best possible lap 9.218" in the title bar, in whatever room the
        // title leaves; the longest wording that fits, nothing if none does.
        private void DrawSectorBestLap(Rect room, Vector2 mouse, bool covered, float alpha)
        {
            if (float.IsNaN(sectorBestLap) || sectorPilots.Count == 0 || room.width <= 0f)
                return;
            if (sectorBestLabelStyle == null)
            {
                sectorBestLabelStyle = new GUIStyle(settingsSmallStyle);
                sectorBestLabelStyle.fontSize = 12;
                sectorBestLabelStyle.alignment = TextAnchor.MiddleLeft;
                sectorBestLabelStyle.clipping = TextClipping.Overflow;
                sectorBestValueStyle = new GUIStyle(sectorBestLabelStyle);
                sectorBestValueStyle.fontSize = 13;
                sectorBestValueStyle.fontStyle = FontStyle.Bold;
            }
            string value = sectorBestLap.ToString("0.000");
            float valueW = sectorBestValueStyle.CalcSize(new GUIContent(value)).x;
            string prefix = null;
            float prefixW = 0f;
            foreach (string p in SectorBestPrefixes)
            {
                float w = sectorBestLabelStyle.CalcSize(new GUIContent(p)).x;
                if (w + 5f + valueW <= room.width)
                {
                    prefix = p;
                    prefixW = w;
                    break;
                }
            }
            if (prefix == null)
                return;

            Color green = darkMode ? new Color(0.45f, 0.9f, 0.55f) : new Color(0.05f, 0.5f, 0.15f);
            Color label = ThemeDimLabel(alpha);
            Color oldLabel = sectorBestLabelStyle.normal.textColor, oldValue = sectorBestValueStyle.normal.textColor;
            GUI.color = Color.white;
            sectorBestLabelStyle.normal.textColor = label;
            GUI.Label(new Rect(room.x, room.y, prefixW, room.height), prefix, sectorBestLabelStyle);
            Rect valueRect = new Rect(room.x + prefixW + 5f, room.y, valueW, room.height);
            sectorBestValueStyle.normal.textColor = new Color(green.r, green.g, green.b, alpha);
            GUI.Label(valueRect, value, sectorBestValueStyle);
            sectorBestLabelStyle.normal.textColor = oldLabel;
            sectorBestValueStyle.normal.textColor = oldValue;

            // Dotted underline: there is more on hover.
            GUI.color = new Color(label.r, label.g, label.b, 0.7f * label.a);
            float uy = Mathf.Round(valueRect.center.y + 8f);
            for (float x = valueRect.x; x < valueRect.xMax - 1f; x += 3f)
                GUI.DrawTexture(new Rect(Mathf.Round(x), uy, 1f, 1f), whiteTex);

            Rect hover = new Rect(room.x, room.y, valueRect.xMax - room.x, room.height);
            if (!covered && !sectorMenuOpen && hover.Contains(mouse))
                QueueHoverTooltip("Best possible lap  " + value, green, SectorBestLapTooltip(), alpha,
                    STICK_GRAPH_TIP_SCALE, sectorRect);
        }

        private string SectorBestLapTooltip()
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("Every split's best time added up.");
            SectorPilot fastest = null;
            foreach (SectorPilot sp in sectorPilots)
                if (!float.IsNaN(sp.lapTime) && (fastest == null || sp.lapTime < fastest.lapTime))
                    fastest = sp;
            if (fastest != null && fastest.lapTime > sectorBestLap)
                sb.Append('\n').Append((fastest.lapTime - sectorBestLap).ToString("0.000"))
                    .Append("s faster than the fastest lap (").Append(fastest.entry.pilotName ?? "pilot").Append(").");

            // Who set the best splits, most first.
            var counts = new Dictionary<SectorPilot, int>();
            for (int k = 0; k < sectorCount; k++)
                if (sectorBestBy[k] != null)
                    counts[sectorBestBy[k]] = (counts.TryGetValue(sectorBestBy[k], out int c) ? c : 0) + 1;
            var byCount = new List<KeyValuePair<SectorPilot, int>>(counts);
            byCount.Sort((a, b) => b.Value.CompareTo(a.Value));
            string line = "Best splits:";
            for (int i = 0; i < byCount.Count; i++)
            {
                string part = " " + (byCount[i].Key.entry.pilotName ?? "pilot") + " " + byCount[i].Value +
                    (i < byCount.Count - 1 ? "," : "");
                if (line.Length + part.Length > 46)
                {
                    sb.Append('\n').Append(line);
                    line = "";
                }
                line += part;
            }
            sb.Append('\n').Append(line);

            sb.Append("\n\nIt may not be flyable in one lap. Some splits")
              .Append("\nare fast because of the line a pilot set up in")
              .Append("\nthe split before, which cost time there, so the")
              .Append("\nbest splits don't always join into one real lap.");
            return sb.ToString();
        }

        private string SectorLapLabel(SectorPilot sp)
        {
            return float.IsNaN(sp.lapTime) ? "--" : sp.lapTime.ToString("0.000");
        }

        // Last laid-out bar area, for the drag check that runs before layout.
        private Rect sectorBarsRect;

        private bool SectorBarsHit(Vector2 p)
        {
            return sectorBarsRect.width > 0f && sectorBarsRect.Contains(p);
        }

        private float SectorPlayheadX(SectorPilot sp, float qt, Rect bars)
        {
            float x = bars.x;
            for (int k = 0; k < sectorCount; k++)
            {
                float w = sectorRefWidths[k] * bars.width;
                float a = sp.bounds[k], b = sp.bounds[k + 1];
                if (!float.IsNaN(a) && !float.IsNaN(b) && qt >= a && qt <= b)
                    return x + w * Mathf.Clamp01((qt - a) / Mathf.Max(b - a, 0.0001f));
                x += w;
            }
            return float.NaN;
        }

        private string SectorTooltip(SectorPilot sp, int k)
        {
            string head = "Split " + (k + 1) + (k == 0 ? "  (start → gate 1)" :
                k == sectorCount - 1 ? "  (gate " + k + " → finish)" : "  (gate " + k + " → " + (k + 1) + ")");
            float t = sp.times[k];
            if (float.IsNaN(t))
                return head + (float.IsNaN(sp.lapTime) && k == sectorCount - 1
                    ? "\nno time (lap not finished)" : "\nno time (gate not found on this pilot's path)");
            string vs;
            if (sectorRefPilot != null)
            {
                float rt = sectorRefPilot.times[k];
                if (sp == sectorRefPilot)
                    vs = "reference pilot";
                else if (float.IsNaN(rt))
                    vs = "no ref time for this split";
                else
                {
                    float d = t - rt;
                    vs = (d >= 0f ? "+" : "-") + Mathf.Abs(d).ToString("0.000") + "s vs " + (sectorRefPilot.entry.pilotName ?? "ref");
                }
                if (sectorBestBy[k] == sp)
                    vs += "\nbest split";
            }
            else
            {
                float best = sectorBest[k];
                if (sectorBestBy[k] == sp || float.IsNaN(best))
                    vs = "best split";
                else
                    vs = "+" + (t - best).ToString("0.000") + "s vs " + (sectorBestBy[k].entry.pilotName ?? "best") +
                        "  (+" + ((t / best - 1f) * 100f).ToString("0.0") + "%)";
            }
            return head + "\n" + t.ToString("0.000") + "s\n" + vs;
        }
    }
}
