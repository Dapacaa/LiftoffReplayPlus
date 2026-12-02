using System;
using UnityEngine;
using System.Collections.Generic;
using Debug = LiftoffGhostLines.ModLog;
using static LiftoffGhostLines.GhostLinesPlugin;

namespace LiftoffGhostLines
{
    // Live time delta of every pilot to the reference pilot.
    //
    // Each pilot's race is matched once against the reference's race: a
    // monotonic alignment of the two flown paths (dynamic time warping, then a
    // projection onto the reference's path right next to the match), computed on
    // a worker thread. It is then pinned at every gate both pilots passed, so the
    // delta there equals the split difference the sector window shows, and at the
    // finish to the official lap times. Per frame it is a lookup.
    //
    // Because the match can only move forward along both races, a stretch of the
    // reference's path flown at another moment (a cross-over, a stacked section,
    // the same gate on another lap) can never be picked up, however close it
    // passes, and the delta works at any gap between the pilots.
    public partial class GhostLinePoller
    {
        private readonly Dictionary<GhostLineEntry, DeltaAlignment> deltaAlignments =
            new Dictionary<GhostLineEntry, DeltaAlignment>();

        private void UpdateReferenceDeltaDisplay(float replayTime)
        {
            var refEntry = referenceEntry;
            if (refEntry == null || !HasPoseKnots(refEntry))
            {
                foreach (var entry in GhostLinesPlugin.entries)
                {
                    if (entry.deltaText != null)
                        SetDeltaText(entry, "", Color.white, false);
                }
                return;
            }
            float refRaceEnd = GetRaceEnd(refEntry);
            bool show = GhostLinesPlugin.showDeltaDisplay;

            foreach (var entry in GhostLinesPlugin.entries)
            {
                if (entry.deltaText == null) continue;
                bool visible = show && entry.deltaDisplayVisible;
                float ghostRaceEnd = GetRaceEnd(entry);

                if (entry == refEntry)
                {
                    float shown = Mathf.Max(0f, replayTime);
                    if (ghostRaceEnd > 0f && shown > ghostRaceEnd)
                        shown = ghostRaceEnd;
                    entry.deltaShownRef = refEntry;
                    ShowDelta(entry, shown, shown.ToString("F3"), Color.white, visible);
                    continue;
                }

                if (!HasPoseKnots(entry))
                {
                    if (entry.guiDeltaText != "")
                        SetDeltaText(entry, "", Color.white, false);
                    continue;
                }

                float matchTime = replayTime;
                if (ghostRaceEnd > 0f && matchTime > ghostRaceEnd) matchTime = ghostRaceEnd;

                DeltaAlignment alignment = GetDeltaAlignment(entry, refEntry);
                float delta;
                if (ghostRaceEnd > 0f && refRaceEnd > 0f && replayTime >= ghostRaceEnd - 0.02f)
                {
                    // Finished: the official lap time difference.
                    delta = ghostRaceEnd - refRaceEnd;
                }
                else if (matchTime <= 0f)
                {
                    delta = 0f;
                }
                else if (alignment != null)
                {
                    delta = matchTime - alignment.RefTimeAt(matchTime);
                }
                else
                {
                    // Still being matched (a few frames after a reference
                    // change): keep the text, unless it belongs to another ref.
                    if (entry.deltaShownRef != refEntry && entry.guiDeltaText != "")
                        SetDeltaText(entry, "", Color.white, false);
                    continue;
                }

                entry.deltaShownRef = refEntry;
                string text = (delta > 0f ? "+" : "") + delta.ToString("F3");
                Color deltaColor = delta > 0f
                    ? new Color(1f, 0.15f, 0.15f, 1f)
                    : new Color(0.2f, 1f, 0.25f, 1f);
                ShowDelta(entry, delta, text, deltaColor, visible);
            }
        }

        private static void ShowDelta(GhostLineEntry entry, float value, string text, Color color, bool visible)
        {
            if (Mathf.Abs(value - entry.lastDeltaShownValue) < 0.0005f && entry.lastShownDeltaText == text
                && entry.deltaText.gameObject.activeSelf == visible && entry.deltaText.text == text)
                return;
            entry.lastDeltaShownValue = value;
            entry.lastShownDeltaText = text;
            SetDeltaText(entry, text, color, visible);
        }

        private static void SetDeltaText(GhostLineEntry entry, string text, Color color, bool visible)
        {
            if (entry == null || entry.deltaText == null)
                return;

            if (entry.deltaText.text != text)
                entry.deltaText.text = text;
            entry.guiDeltaText = text;
            if (entry.deltaText.color != color)
                entry.deltaText.color = color;
            if (entry.deltaText.gameObject.activeSelf != visible)
                entry.deltaText.gameObject.SetActive(visible);
        }

        private static bool HasPoseKnots(GhostLineEntry entry)
        {
            return entry != null && entry.built && entry.stateTimes != null && entry.stateTimes.Length >= 2 &&
                entry.poseTimes != null && entry.posePositions != null && entry.poseTimes.Length >= 2 &&
                entry.poseTimes.Length == entry.posePositions.Length;
        }

        // Race length on the mod clock: the official finish, or the end of the
        // recording when it has no lap data.
        private static float GetRaceEnd(GhostLineEntry entry)
        {
            if (entry.finishTime > 0f)
                return entry.finishTime;
            return entry.stateTimes != null && entry.stateTimes.Length > 0
                ? entry.stateTimes[entry.stateTimes.Length - 1] - GetGateTimestamp(entry)
                : -1f;
        }

        // The finished alignment for this pilot against refEntry, or null while
        // it is being computed (started here when missing or out of date).
        private DeltaAlignment GetDeltaAlignment(GhostLineEntry entry, GhostLineEntry refEntry)
        {
            DeltaAlignment alignment;
            deltaAlignments.TryGetValue(entry, out alignment);
            if (alignment != null && alignment.IsFor(entry, refEntry))
            {
                if (alignment.State == DeltaAlignment.READY)
                {
                    PinDeltaAlignment(alignment);
                    return alignment;
                }
                if (alignment.State == DeltaAlignment.FAILED && !alignment.failureLogged)
                {
                    alignment.failureLogged = true;
                    ModLog.LogFile("[GhostLines] delta alignment failed for " + entry.pilotName + ": " + alignment.failure);
                }
                return null;
            }
            // A job for an older reference is still running: let it finish
            // rather than stacking work when the reference is switched quickly.
            if (alignment != null && alignment.State == DeltaAlignment.RUNNING)
                return null;
            deltaAlignments[entry] = DeltaAlignment.Start(entry, refEntry);
            return null;
        }

        // Pins the alignment at the gates both pilots passed, from the sector
        // data (gates identified by the course, not by where the paths are).
        private void PinDeltaAlignment(DeltaAlignment alignment)
        {
            RefreshSectorsIfNeeded();
            if (alignment.pinnedSignature == sectorSignature)
                return;
            alignment.pinnedSignature = sectorSignature;
            alignment.Pin(GetSectorGateRaceTimes(alignment.entry), GetSectorGateRaceTimes(alignment.refEntry));
            if (ModLog.DebugEnabled) ModLog.LogFile("[GhostLines] delta alignment " + alignment.entry.pilotName + " vs " +
                alignment.refEntry.pilotName + ": " + alignment.Summary);
        }

        // Race time (s after the start gate) at each interior gate; NaN where
        // the gate was not found. Null without sector data for this pilot.
        private float[] GetSectorGateRaceTimes(GhostLineEntry entry)
        {
            foreach (SectorPilot sp in sectorPilots)
            {
                if (sp.entry != entry || sp.bounds == null || sp.bounds.Length < 3)
                    continue;
                var gates = new float[sp.bounds.Length - 2];
                for (int k = 0; k < gates.Length; k++)
                    gates[k] = sp.bounds[k + 1] - sp.lapStart;
                return gates;
            }
            return null;
        }

        private void ForgetDeltaAlignment(GhostLineEntry entry)
        {
            deltaAlignments.Remove(entry);
        }

        private void ClearDeltaAlignments()
        {
            deltaAlignments.Clear();
        }

        private sealed class DeltaAlignment
        {
            public const int RUNNING = 0;
            public const int READY = 1;
            public const int FAILED = 2;

            // Coarse sample spacing for the warping (race seconds), and how many
            // finer reference samples the projection uses per coarse step.
            private const float STEP = 0.1f;
            private const int FINE = 5;
            // Heading mismatch cost, in metres of distance per (1 - cos).
            private const float DIR_WEIGHT = 6f;
            // A gate is pinned only when the alignment already agrees with the
            // split difference to this much (guards a gate found at the wrong pass).
            private const float PIN_TOLERANCE = 0.12f;
            // The match may not lead or trail by more than this much race time
            // beyond the difference in race lengths.
            private const float BAND_SLACK = 30f;
            private const float BAND_MIN = 60f;
            private const long MAX_CELLS = 40000000L;

            public GhostLineEntry entry;
            public GhostLineEntry refEntry;
            private float[] entryKnots, refKnots;
            private float entryGate, refGate;
            private float entryEnd, refEnd;
            private bool entryFinished, refFinished;

            private Vector3[] ePos;
            private float[] eT;
            private Vector3[] rFine;
            private float[] rFineT;
            private int coarseRef;

            private float[] rawT, rawR;
            private float[] outT, outR;
            private volatile int state;
            public string failure;
            public bool failureLogged;
            public long pinnedSignature = long.MinValue;
            private int pinnedGates, offeredGates;

            public int State => state;
            public string Summary => "samples=" + (outT != null ? outT.Length : 0) + " gatesPinned=" + pinnedGates + "/" + offeredGates;

            public bool IsFor(GhostLineEntry e, GhostLineEntry r)
            {
                return refEntry == r && entry == e &&
                    ReferenceEquals(entryKnots, e.poseTimes) && ReferenceEquals(refKnots, r.poseTimes) &&
                    entryGate == GetGateTimestamp(e) && refGate == GetGateTimestamp(r) &&
                    entryEnd == GetRaceEnd(e) && refEnd == GetRaceEnd(r);
            }

            public static DeltaAlignment Start(GhostLineEntry e, GhostLineEntry r)
            {
                var a = new DeltaAlignment
                {
                    entry = e,
                    refEntry = r,
                    entryKnots = e.poseTimes,
                    refKnots = r.poseTimes,
                    entryGate = GetGateTimestamp(e),
                    refGate = GetGateTimestamp(r),
                    entryEnd = GetRaceEnd(e),
                    refEnd = GetRaceEnd(r),
                    entryFinished = e.finishTime > 0f,
                    refFinished = r.finishTime > 0f,
                };
                try
                {
                    if (a.entryEnd < 2f * STEP || a.refEnd < 2f * STEP)
                        throw new InvalidOperationException("race too short (" + a.entryEnd + " / " + a.refEnd + ")");
                    // Sampling reads the pose arrays, so it happens here on the
                    // main thread; the worker only does arithmetic on copies.
                    int n = Mathf.CeilToInt(a.entryEnd / STEP) + 1;
                    a.eT = new float[n];
                    a.ePos = new Vector3[n];
                    for (int i = 0; i < n; i++)
                    {
                        float t = Mathf.Min(i * STEP, a.entryEnd);
                        a.eT[i] = t;
                        a.ePos[i] = SampleInterpolatedPosition(e.poseTimes, e.posePositions, a.entryGate + t);
                    }
                    float fineStep = STEP / FINE;
                    int mf = Mathf.CeilToInt(a.refEnd / fineStep) + 1;
                    a.rFineT = new float[mf];
                    a.rFine = new Vector3[mf];
                    for (int j = 0; j < mf; j++)
                    {
                        float t = Mathf.Min(j * fineStep, a.refEnd);
                        a.rFineT[j] = t;
                        a.rFine[j] = SampleInterpolatedPosition(r.poseTimes, r.posePositions, a.refGate + t);
                    }
                    a.coarseRef = Mathf.CeilToInt(a.refEnd / STEP) + 1;
                    a.state = RUNNING;
                    System.Threading.ThreadPool.QueueUserWorkItem(_ => a.Run());
                }
                catch (Exception ex)
                {
                    a.failure = ex.Message;
                    a.state = FAILED;
                }
                return a;
            }

            private void Run()
            {
                try
                {
                    Compute();
                    state = READY;
                }
                catch (Exception ex)
                {
                    failure = ex.GetType().Name + ": " + ex.Message;
                    state = FAILED;
                }
            }

            private int FineIndex(int coarse)
            {
                return Math.Min(coarse * FINE, rFine.Length - 1);
            }

            private static Vector3[] Headings(Vector3[] p, int count, Func<int, int> index)
            {
                var dirs = new Vector3[count];
                for (int i = 0; i < count; i++)
                {
                    Vector3 v = p[index(Math.Min(count - 1, i + 1))] - p[index(Math.Max(0, i - 1))];
                    float mag = v.magnitude;
                    // Below ~1.5 m/s the heading is noise (hovering, a stop).
                    dirs[i] = mag > 0.3f ? v / mag : Vector3.zero;
                }
                return dirs;
            }

            private void Compute()
            {
                int n = ePos.Length;
                int m = coarseRef;
                var rPos = new Vector3[m];
                for (int j = 0; j < m; j++)
                    rPos[j] = rFine[FineIndex(j)];
                Vector3[] eDir = Headings(ePos, n, i => i);
                Vector3[] rDir = Headings(rPos, m, j => j);

                // Band: a sample may only match reference samples within this much
                // race time. It always contains the start and the end cell.
                float band = Mathf.Max(BAND_MIN, Mathf.Abs(entryEnd - refEnd) + BAND_SLACK);
                var jLo = new int[n];
                var jHi = new int[n];
                var rowOffset = new long[n + 1];
                for (int i = 0; i < n; i++)
                {
                    jLo[i] = Mathf.Clamp(Mathf.CeilToInt((eT[i] - band) / STEP), 0, m - 1);
                    jHi[i] = Mathf.Clamp(Mathf.FloorToInt((eT[i] + band) / STEP), 0, m - 1);
                    if (i == 0) jLo[i] = 0;
                    if (i == n - 1) jHi[i] = m - 1;
                    if (i > 0)
                    {
                        jLo[i] = Math.Max(jLo[i], jLo[i - 1]);
                        jHi[i] = Math.Max(jHi[i], jHi[i - 1]);
                    }
                    rowOffset[i + 1] = rowOffset[i] + (jHi[i] - jLo[i] + 1);
                }
                if (rowOffset[n] > MAX_CELLS)
                    throw new InvalidOperationException("recording too long to align (" + rowOffset[n] + " cells)");
                var back = new byte[rowOffset[n]];
                var prev = new float[m];
                var cur = new float[m];
                for (int j = 0; j < m; j++) { prev[j] = float.PositiveInfinity; cur[j] = float.PositiveInfinity; }
                var lastCol = new float[n];
                float[] lastRow = null;

                for (int i = 0; i < n; i++)
                {
                    int lo = jLo[i], hi = jHi[i];
                    long off = rowOffset[i] - lo;
                    Vector3 p = ePos[i], d = eDir[i];
                    bool hasDir = d.sqrMagnitude > 0.5f;
                    for (int j = lo; j <= hi; j++)
                    {
                        float c = Vector3.Distance(p, rPos[j]);
                        if (hasDir && rDir[j].sqrMagnitude > 0.5f)
                            c += DIR_WEIGHT * (1f - Vector3.Dot(d, rDir[j]));
                        if (i == 0 && j == 0)
                        {
                            cur[j] = c;
                            back[off + j] = 0;
                            continue;
                        }
                        float best = float.PositiveInfinity;
                        byte dir = 0;
                        if (i > 0 && j > 0 && prev[j - 1] < best) { best = prev[j - 1]; dir = 1; }
                        if (i > 0 && prev[j] < best) { best = prev[j]; dir = 2; }
                        if (j > lo && cur[j - 1] < best) { best = cur[j - 1]; dir = 3; }
                        cur[j] = best + c;
                        back[off + j] = dir;
                    }
                    lastCol[i] = hi == m - 1 ? cur[m - 1] : float.PositiveInfinity;
                    if (i == n - 1)
                    {
                        lastRow = new float[m];
                        for (int j = 0; j < m; j++)
                            lastRow[j] = j >= lo && j <= hi ? cur[j] : float.PositiveInfinity;
                    }
                    // Reset the row about to be reused so cells outside the next
                    // band read as unreachable.
                    if (i > 0)
                        for (int j = jLo[i - 1]; j <= jHi[i - 1]; j++)
                            prev[j] = float.PositiveInfinity;
                    var swap = prev; prev = cur; cur = swap;
                }

                // End cell: both finish lines when both finished; otherwise the
                // cheapest end on the open side (cost per step, so a longer path
                // is not penalised for its length).
                int endI = n - 1, endJ = m - 1;
                if (!(entryFinished && refFinished))
                {
                    float bestNorm = lastRow[m - 1] / (n + m - 1);
                    if (!entryFinished)
                        for (int j = 0; j < m; j++)
                        {
                            float v = lastRow[j] / (n + j);
                            if (v < bestNorm) { bestNorm = v; endI = n - 1; endJ = j; }
                        }
                    if (!refFinished)
                        for (int i = 0; i < n; i++)
                        {
                            float v = lastCol[i] / (i + m);
                            if (v < bestNorm) { bestNorm = v; endI = i; endJ = m - 1; }
                        }
                }

                // Walk back: for each entry sample, its closest reference sample
                // on the path.
                var match = new int[n];
                var matchCost = new float[n];
                for (int i = 0; i < n; i++) { match[i] = -1; matchCost[i] = float.PositiveInfinity; }
                {
                    int i = endI, j = endJ;
                    while (true)
                    {
                        float c = Vector3.Distance(ePos[i], rPos[j]);
                        if (c < matchCost[i]) { matchCost[i] = c; match[i] = j; }
                        if (i == 0 && j == 0)
                            break;
                        byte dir = back[rowOffset[i] - jLo[i] + j];
                        if (dir == 1) { i--; j--; }
                        else if (dir == 2) { i--; }
                        else if (dir == 3) { j--; }
                        else break;
                    }
                }

                // Refine each match on the fine reference samples next to it only.
                rawT = new float[n];
                rawR = new float[n];
                float last = 0f;
                int mf = rFine.Length;
                for (int i = 0; i < n; i++)
                {
                    float r;
                    if (i > endI || match[i] < 0)
                    {
                        r = i > endI ? refEnd : last;
                    }
                    else
                    {
                        int jf = FineIndex(match[i]);
                        int kLo = Math.Max(0, jf - 2 * FINE), kHi = Math.Min(mf - 2, jf + 2 * FINE);
                        float bestD = float.PositiveInfinity;
                        r = rFineT[jf];
                        for (int k = kLo; k <= kHi; k++)
                        {
                            Vector3 a = rFine[k], ab = rFine[k + 1] - a;
                            float len2 = ab.sqrMagnitude;
                            float u = len2 > 1e-8f ? Mathf.Clamp01(Vector3.Dot(ePos[i] - a, ab) / len2) : 0f;
                            float dd = (a + ab * u - ePos[i]).sqrMagnitude;
                            if (dd < bestD)
                            {
                                bestD = dd;
                                r = rFineT[k] + (rFineT[k + 1] - rFineT[k]) * u;
                            }
                        }
                    }
                    if (i == 0) r = 0f;
                    r = Mathf.Clamp(Mathf.Max(r, last), 0f, refEnd);
                    rawT[i] = eT[i];
                    rawR[i] = r;
                    last = r;
                }
                outT = rawT;
                outR = rawR;
            }

            private static float Interp(float[] xs, float[] ys, float x)
            {
                int n = xs.Length;
                if (x <= xs[0]) return ys[0];
                if (x >= xs[n - 1]) return ys[n - 1];
                int lo = 0, hi = n - 1;
                while (hi - lo > 1)
                {
                    int mid = (lo + hi) >> 1;
                    if (xs[mid] <= x) lo = mid; else hi = mid;
                }
                float span = xs[hi] - xs[lo];
                return span > 1e-6f ? ys[lo] + (ys[hi] - ys[lo]) * (x - xs[lo]) / span : ys[lo];
            }

            public float RefTimeAt(float raceTime)
            {
                return Interp(outT, outR, raceTime);
            }

            // Exact at the start, at every gate the alignment already agrees with
            // (within PIN_TOLERANCE) and at the finish when both finished; the
            // small correction is spread linearly between neighbouring anchors.
            public void Pin(float[] entryGates, float[] refGates)
            {
                var anchorT = new List<float> { 0f };
                var anchorR = new List<float> { 0f };
                pinnedGates = 0;
                offeredGates = 0;
                if (entryGates != null && refGates != null && entryGates.Length == refGates.Length)
                {
                    for (int k = 0; k < entryGates.Length; k++)
                    {
                        float a = entryGates[k], b = refGates[k];
                        if (float.IsNaN(a) || float.IsNaN(b) || a <= 0f || b <= 0f || a >= entryEnd || b >= refEnd)
                            continue;
                        offeredGates++;
                        if (Mathf.Abs(Interp(rawT, rawR, a) - b) > PIN_TOLERANCE)
                            continue;
                        if (a <= anchorT[anchorT.Count - 1] + 0.01f || b <= anchorR[anchorR.Count - 1])
                            continue;
                        anchorT.Add(a);
                        anchorR.Add(b);
                        pinnedGates++;
                    }
                }
                if (entryFinished && refFinished && entryEnd > anchorT[anchorT.Count - 1] && refEnd > anchorR[anchorR.Count - 1])
                {
                    anchorT.Add(entryEnd);
                    anchorR.Add(refEnd);
                }

                var corr = new float[anchorT.Count];
                for (int k = 0; k < corr.Length; k++)
                    corr[k] = anchorR[k] - Interp(rawT, rawR, anchorT[k]);

                var ts = new List<float>(rawT.Length + anchorT.Count);
                var rs = new List<float>(rawT.Length + anchorT.Count);
                int seg = 0;
                int nextAnchor = 0;
                for (int i = 0; i < rawT.Length; i++)
                {
                    float t = rawT[i];
                    while (nextAnchor < anchorT.Count && anchorT[nextAnchor] <= t)
                    {
                        if (anchorT[nextAnchor] < t || ts.Count == 0 || ts[ts.Count - 1] < anchorT[nextAnchor])
                        {
                            ts.Add(anchorT[nextAnchor]);
                            rs.Add(anchorR[nextAnchor]);
                        }
                        nextAnchor++;
                    }
                    while (seg + 1 < anchorT.Count && anchorT[seg + 1] <= t)
                        seg++;
                    float c;
                    if (seg + 1 < anchorT.Count)
                    {
                        float w = (t - anchorT[seg]) / Mathf.Max(1e-6f, anchorT[seg + 1] - anchorT[seg]);
                        c = Mathf.Lerp(corr[seg], corr[seg + 1], w);
                    }
                    else
                        c = corr[seg];
                    if (ts.Count > 0 && t <= ts[ts.Count - 1])
                        continue;
                    ts.Add(t);
                    rs.Add(rawR[i] + c);
                }
                while (nextAnchor < anchorT.Count)
                {
                    if (ts.Count == 0 || anchorT[nextAnchor] > ts[ts.Count - 1])
                    {
                        ts.Add(anchorT[nextAnchor]);
                        rs.Add(anchorR[nextAnchor]);
                    }
                    nextAnchor++;
                }
                for (int i = 1; i < rs.Count; i++)
                    if (rs[i] < rs[i - 1]) rs[i] = rs[i - 1];
                outT = ts.ToArray();
                outR = rs.ToArray();
            }
        }
    }
}
