using System.Collections.Generic;
using UnityEngine;
using Debug = LiftoffGhostLines.ModLog;
using static LiftoffGhostLines.GhostLinesPlugin;

namespace LiftoffGhostLines
{
    // Splits from the game's own timing. When the race counts a checkpoint
    // pass, the recorder writes a state on the spot, stamped with the game's
    // time for that frame, so each pilot's recording holds the exact time of
    // every pass the game counted, the same times its lap timer adds up. The
    // race's checkpoint order says which gate each pass was, so a split here
    // is whatever the game measured, whatever the checkpoint's shape or size.
    // The flown path is only used to place a pass the recording can't show.
    public partial class GhostLinePoller
    {
        private sealed class CoursePassage
        {
            public string checkpointId;
            public Collider[] colliders;
            // Sphere checkpoints count a pass near their middle, not on entry.
            public bool sphere;
        }

        // One lap of the race in the order the game expects the checkpoints:
        // the start passage, then each next passage up to the finish (or back
        // to the start). Null when there is no race, or when it branches and
        // pilots could take different routes.
        private static List<CoursePassage> BuildRaceCourse(RaceCheckpoint[] cps, out string why)
        {
            why = null;
            Race race = null;
            try
            {
                CurrentContentContainer ccc = CurrentContentContainer.use;
                race = ccc != null ? ccc.Race : null;
            }
            catch { }
            List<RaceCheckpointPassage> all = race != null ? race.checkPointPassages : null;
            if (all == null || all.Count == 0)
            {
                why = "no race";
                return null;
            }

            var byId = new Dictionary<string, RaceCheckpointPassage>();
            var referenced = new HashSet<string>();
            foreach (RaceCheckpointPassage ps in all)
            {
                if (ps == null || ps.passageId == null)
                    continue;
                byId[ps.passageId] = ps;
                if (ps.nextPassageIDs != null)
                    foreach (string nx in ps.nextPassageIDs)
                        if (nx != null)
                            referenced.Add(nx);
            }
            RaceCheckpointPassage start = null;
            foreach (RaceCheckpointPassage ps in all)
                if (ps != null && ps.passageId != null && ps.passageType == CheckpointPassageType.Start)
                {
                    start = ps;
                    break;
                }
            if (start == null)
                foreach (RaceCheckpointPassage ps in all)
                    if (ps != null && ps.passageId != null && !referenced.Contains(ps.passageId) &&
                        ps.nextPassageIDs != null && ps.nextPassageIDs.Count > 0)
                    {
                        start = ps;
                        break;
                    }
            if (start == null)
            {
                why = "no start passage";
                return null;
            }

            var chain = new List<RaceCheckpointPassage>();
            var seen = new HashSet<string>();
            RaceCheckpointPassage cur = start;
            while (cur != null && seen.Add(cur.passageId))
            {
                chain.Add(cur);
                if (cur != start && cur.passageType == CheckpointPassageType.Finish)
                    break;
                List<string> next = cur.nextPassageIDs;
                if (next == null || next.Count == 0)
                    break;
                if (next.Count > 1)
                {
                    why = "the race branches";
                    return null;
                }
                if (next[0] == start.passageId)
                {
                    chain.Add(start);
                    break;
                }
                byId.TryGetValue(next[0], out cur);
            }
            if (chain.Count < 2)
            {
                why = "course of " + chain.Count + " passage(s)";
                return null;
            }

            // A passage names a checkpoint by id (and sub id when set); the
            // game's raycast counts the colliders on the checkpoint's own object.
            var ids = new string[cps.Length];
            var subs = new string[cps.Length];
            for (int i = 0; i < cps.Length; i++)
            {
                if (cps[i] == null)
                    continue;
                try
                {
                    ids[i] = cps[i].CheckpointID;
                    subs[i] = cps[i].SubId;
                }
                catch { }
            }
            var course = new List<CoursePassage>(chain.Count);
            foreach (RaceCheckpointPassage ps in chain)
            {
                var cols = new List<Collider>();
                for (int i = 0; i < cps.Length; i++)
                {
                    if (cps[i] == null || ids[i] == null || ids[i] != ps.checkPointID)
                        continue;
                    if (!string.IsNullOrEmpty(ps.checkPointSubID) && subs[i] != ps.checkPointSubID)
                        continue;
                    int before = cols.Count;
                    foreach (Collider c in cps[i].GetComponents<Collider>())
                        if (c != null && c.enabled && c.gameObject.activeInHierarchy)
                            cols.Add(c);
                    if (cols.Count == before)
                        foreach (Collider c in cps[i].GetComponentsInChildren<Collider>(true))
                            if (c != null && c.isTrigger)
                                cols.Add(c);
                }
                bool sphere = cols.Count > 0;
                foreach (Collider c in cols)
                    sphere &= c is SphereCollider;
                course.Add(new CoursePassage { checkpointId = ps.checkPointID, colliders = cols.ToArray(), sphere = sphere });
            }
            return course;
        }

        private class RacePilotPasses
        {
            public SectorPilot sp;
            public bool[] isPass;
            public List<float> passes = new List<float>();
            public int laps = 1;
        }

        // Sectors from each pilot's recorded passes, gate k of the course to
        // gate k+1. False when the recordings don't fit this race (flown on an
        // older layout, say); the caller then falls back to path crossings.
        private bool BuildRaceSectors(List<CoursePassage> course)
        {
            int perLap = course.Count - 1;
            var pilots = new List<RacePilotPasses>();
            int maxLaps = 1, finished = 0, fitting = 0, withPasses = 0;
            foreach (GhostLineEntry entry in entries)
            {
                if (entry == null || !entry.built || entry.stateTimes == null || entry.originalPositions == null ||
                    entry.stateTimes.Length < 2)
                    continue;
                float[] t = entry.stateTimes;
                var rp = new RacePilotPasses { sp = new SectorPilot { entry = entry, lapStart = GetGateTimestamp(entry) } };
                IList<int> lapIdx = null;
                bool crashed = false;
                try { ReadRecordingLaps(entry, out lapIdx, out crashed); }
                catch { }
                int startIdx = RaceStartIndex(lapIdx);
                rp.laps = RecordedLapCount(lapIdx);
                rp.isPass = RecordedPasses.Find(t);
                if (rp.isPass == null)
                {
                    // Not the usual physics clock: fall back to the cadence
                    // reading the line drawing uses.
                    rp.isPass = new bool[t.Length];
                    if (entry.positionTimes != null && entry.positionTimes.Length == t.Length)
                        for (int i = 0; i < t.Length; i++)
                            rp.isPass[i] = entry.positionTimes[i] != t[i];
                }
                if (startIdx >= 0)
                    for (int i = startIdx + 1; i < t.Length; i++)
                        if (rp.isPass[i])
                            rp.passes.Add(t[i]);
                // A run that ends on a counted pass finished; a crash ends off one.
                bool endsOnPass = rp.isPass[t.Length - 1];
                if (entry.finishTime > 0f && (endsOnPass || !crashed))
                    rp.sp.lapTime = entry.finishTime;
                if (!float.IsNaN(rp.sp.lapTime))
                {
                    finished++;
                    if (Mathf.Abs(rp.passes.Count - perLap * rp.laps) <= 2)
                        fitting++;
                }
                if (rp.passes.Count > 0)
                    withPasses++;
                maxLaps = Mathf.Max(maxLaps, rp.laps);
                pilots.Add(rp);
            }
            if (pilots.Count == 0)
                return false;
            bool fits = finished > 0 ? fitting * 2 >= finished : withPasses > 0;
            if (!fits)
            {
                if (ModLog.DebugEnabled)
                    Debug.Log("[GhostLines] sectors: recorded passes don't fit the race (" + fitting + "/" + finished +
                        " finished laps match " + perLap + " passages); using checkpoint crossings");
                return false;
            }

            sectorCount = perLap * maxLaps;
            sectorGateCount = perLap;
            foreach (RacePilotPasses rp in pilots)
            {
                SectorPilot sp = rp.sp;
                GhostLineEntry entry = sp.entry;
                int need = perLap * rp.laps;
                bool lapDone = !float.IsNaN(sp.lapTime);
                float[] estimate = null;
                int[] pair;
                if (rp.passes.Count == need)
                {
                    pair = new int[need];
                    for (int k = 0; k < need; k++)
                        pair[k] = k;
                }
                else
                {
                    estimate = EstimatePassages(entry, course, need, sp.lapStart);
                    pair = GateSequenceMatch.PairPasses(rp.passes, estimate);
                }

                sp.bounds = new float[sectorCount + 1];
                for (int k = 0; k <= sectorCount; k++)
                    sp.bounds[k] = float.NaN;
                sp.bounds[0] = sp.lapStart;
                int recorded = 0;
                for (int k = 0; k < need && k < sectorCount; k++)
                    if (pair[k] >= 0)
                    {
                        sp.bounds[k + 1] = rp.passes[pair[k]];
                        recorded++;
                    }
                if (lapDone && need <= sectorCount)
                    sp.bounds[need] = sp.lapStart + sp.lapTime;

                // A pass the recording doesn't show: one that landed on the
                // exact tick of a 0.1 s path state, so the two can't be told
                // apart. Place it where the path flies the gate, on that state,
                // when a later pass shows the pilot got past it.
                int placed = 0;
                for (int k = 1; k < need && k < sectorCount; k++)
                {
                    if (!float.IsNaN(sp.bounds[k]))
                        continue;
                    if (estimate == null)
                        estimate = EstimatePassages(entry, course, need, sp.lapStart);
                    float e = estimate[k - 1];
                    if (float.IsNaN(e))
                        continue;
                    if (rp.passes.Count * 2 >= need)
                        e = SnapToRecordedState(entry.stateTimes, rp.isPass, e, PASS_SNAP_WINDOW);
                    float lo = sp.bounds[0], hi = float.PositiveInfinity;
                    for (int m = k - 1; m >= 0; m--)
                        if (!float.IsNaN(sp.bounds[m])) { lo = sp.bounds[m]; break; }
                    for (int m = k + 1; m <= sectorCount; m++)
                        if (!float.IsNaN(sp.bounds[m])) { hi = sp.bounds[m]; break; }
                    if (e > lo && e < hi && !float.IsPositiveInfinity(hi))
                    {
                        sp.bounds[k] = e;
                        placed++;
                    }
                }

                sp.times = new float[sectorCount];
                for (int k = 0; k < sectorCount; k++)
                {
                    float a = sp.bounds[k], b = sp.bounds[k + 1];
                    sp.times[k] = float.IsNaN(a) || float.IsNaN(b) || b <= a ? float.NaN : b - a;
                }
                sectorPilots.Add(sp);
                if (ModLog.DebugEnabled)
                {
                    Debug.Log("[GhostLines] sectors: " + entry.pilotName + " passes=" + rp.passes.Count + "/" + need +
                        (estimate == null ? " in order" : " matched by path") + " recorded=" + recorded +
                        " placed=" + placed + " laps=" + rp.laps + (lapDone ? "" : " unfinished"));
                    LogPathEstimateCheck(entry, course, need, sp, estimate);
                }
            }
            if (ModLog.DebugEnabled)
                Debug.Log("[GhostLines] sectors: race course " + perLap + " passages x " + maxLaps + " lap(s), " +
                    pilots.Count + " pilots");
            return true;
        }

        // Debug: how far the path estimate (only used for a pass the recording
        // can't show) lands from the game's recorded passes, gates and spheres
        // apart. Recorded minus estimate, in ms.
        private static void LogPathEstimateCheck(GhostLineEntry entry, List<CoursePassage> course, int need,
            SectorPilot sp, float[] estimate)
        {
            try
            {
                if (estimate == null)
                    estimate = EstimatePassages(entry, course, need, sp.lapStart);
                int perLap = course.Count - 1;
                var gate = new List<float>();
                var sphere = new List<float>();
                int missing = 0;
                for (int k = 1; k <= need && k < sp.bounds.Length; k++)
                {
                    float e = estimate[k - 1], b = sp.bounds[k];
                    if (float.IsNaN(b))
                        continue;
                    if (float.IsNaN(e))
                    {
                        missing++;
                        continue;
                    }
                    (course[1 + (k - 1) % perLap].sphere ? sphere : gate).Add((b - e) * 1000f);
                }
                Debug.Log("[GhostLines] sectors: " + entry.pilotName + " path check gates " + Spread(gate) +
                    " spheres " + Spread(sphere) + " notFound=" + missing);
            }
            catch (System.Exception ex)
            {
                Debug.Log("[GhostLines] sectors: path check EX " + ex.Message);
            }
        }

        private static string Spread(List<float> ms)
        {
            if (ms.Count == 0)
                return "-";
            ms.Sort();
            return "n=" + ms.Count + " min=" + ms[0].ToString("0") + " med=" + ms[ms.Count / 2].ToString("0") +
                " max=" + ms[ms.Count - 1].ToString("0") + "ms";
        }

        private static void ReadRecordingLaps(GhostLineEntry entry, out IList<int> lapIdx, out bool crashed)
        {
            lapIdx = null;
            crashed = false;
            LocalGhostStatesRecording rec = entry.GetRecording();
            if (rec == null)
                return;
            lapIdx = rec.lapStartIndices;
            crashed = rec.isCrashed;
        }

        // Laps in the recording: one per lap start, not counting the leading
        // pre-roll entry older recordings and leaderboard laps carry.
        private static int RecordedLapCount(IList<int> lapIdx)
        {
            if (lapIdx == null || lapIdx.Count == 0)
                return 1;
            int n = lapIdx[0] == 0 && lapIdx.Count > 1 ? lapIdx.Count - 1 : lapIdx.Count;
            return Mathf.Max(1, n);
        }

        private const float PASS_SCAN_STEP = 0.005f;
        private const float PASS_SNAP_WINDOW = 0.04f;
        private const float SPHERE_SCAN_SPAN = 1.5f;

        // When the path flies each of the first `need` passages (lap after lap),
        // each searched from the previous one on, as the game only counts the
        // next checkpoint. NaN where the path never reaches it.
        private static float[] EstimatePassages(GhostLineEntry entry, List<CoursePassage> course, int need, float lapStart)
        {
            int perLap = course.Count - 1;
            var est = new float[need];
            float cursor = lapStart;
            float end = entry.stateTimes[entry.stateTimes.Length - 1];
            for (int k = 0; k < need; k++)
            {
                float enter, at;
                if (EstimatePassage(entry, course[1 + k % perLap], cursor, end, out enter, out at))
                {
                    est[k] = at;
                    cursor = enter + 0.001f;
                }
                else
                    est[k] = float.NaN;
            }
            return est;
        }

        // First time after `from` the flown path enters the passage's trigger
        // volume, and when the game would count it: on entry for gates, at the
        // closest approach to the centre for spheres.
        private static bool EstimatePassage(GhostLineEntry e, CoursePassage p, float from, float to, out float enter, out float estimate)
        {
            enter = estimate = float.NaN;
            float[] T = e.poseTimes;
            Vector3[] P = e.posePositions;
            if (p.colliders.Length == 0 || T == null || P == null || T.Length < 2 || T.Length != P.Length)
                return false;
            from = Mathf.Max(from, T[0]);
            to = Mathf.Min(to, T[T.Length - 1]);
            if (to <= from)
                return false;
            int steps = Mathf.CeilToInt((to - from) / PASS_SCAN_STEP);
            Vector3 a = SampleInterpolatedPosition(T, P, from);
            float ta = from;
            for (int s = 1; s <= steps; s++)
            {
                float tb = Mathf.Min(to, from + s * PASS_SCAN_STEP);
                Vector3 b = SampleInterpolatedPosition(T, P, tb);
                float u;
                if (SegmentEntersPassage(p, a, b, out u))
                {
                    enter = Mathf.Lerp(ta, tb, u);
                    break;
                }
                a = b;
                ta = tb;
            }
            if (float.IsNaN(enter))
                return false;
            estimate = enter;
            if (p.sphere)
            {
                Vector3 c;
                float r;
                SphereWorld((SphereCollider)p.colliders[0], out c, out r);
                float bestD = float.PositiveInfinity;
                int span = Mathf.CeilToInt(SPHERE_SCAN_SPAN / PASS_SCAN_STEP);
                for (int s = 0; s <= span; s++)
                {
                    float t = enter + s * PASS_SCAN_STEP;
                    if (t > T[T.Length - 1])
                        break;
                    float d = (SampleInterpolatedPosition(T, P, t) - c).sqrMagnitude;
                    if (d < bestD)
                    {
                        bestD = d;
                        estimate = t;
                    }
                    else if (d > r * r * 1.05f)
                        break;
                }
            }
            return true;
        }

        // Segment a→b entering any of the passage's colliders; u is how far
        // along. Oriented boxes and spheres exactly (with their scale), other
        // shapes by their world bounds.
        private static bool SegmentEntersPassage(CoursePassage p, Vector3 a, Vector3 b, out float u)
        {
            u = float.NaN;
            Vector3 lo = Vector3.Min(a, b), hi = Vector3.Max(a, b);
            for (int i = 0; i < p.colliders.Length; i++)
            {
                Collider col = p.colliders[i];
                if (col == null)
                    continue;
                Bounds wb = col.bounds;
                if (hi.x < wb.min.x || lo.x > wb.max.x || hi.y < wb.min.y || lo.y > wb.max.y || hi.z < wb.min.z || lo.z > wb.max.z)
                    continue;
                float t;
                bool hit;
                BoxCollider box = col as BoxCollider;
                SphereCollider sph = col as SphereCollider;
                if (box != null)
                {
                    Transform tr = box.transform;
                    hit = SegmentHitsBox(tr.InverseTransformPoint(a) - box.center, tr.InverseTransformPoint(b) - box.center,
                        box.size * 0.5f, out t);
                }
                else if (sph != null)
                {
                    Vector3 c;
                    float r;
                    SphereWorld(sph, out c, out r);
                    hit = SegmentHitsSphere(a, b, c, r, out t);
                }
                else
                {
                    hit = wb.Contains(b);
                    t = 1f;
                }
                if (hit && (float.IsNaN(u) || t < u))
                    u = t;
            }
            return !float.IsNaN(u);
        }

        // A scaled SphereCollider stays a sphere in physics, sized by its
        // largest scale axis (a stretched one looks oval but isn't).
        private static void SphereWorld(SphereCollider s, out Vector3 center, out float radius)
        {
            Transform tr = s.transform;
            Vector3 ls = tr.lossyScale;
            center = tr.TransformPoint(s.center);
            radius = Mathf.Abs(s.radius) * Mathf.Max(Mathf.Abs(ls.x), Mathf.Max(Mathf.Abs(ls.y), Mathf.Abs(ls.z)));
        }

        private static bool SegmentHitsSphere(Vector3 a, Vector3 b, Vector3 c, float r, out float t)
        {
            t = 0f;
            Vector3 f = a - c;
            float cc = f.sqrMagnitude - r * r;
            if (cc <= 0f)
                return true;
            Vector3 d = b - a;
            float aa = d.sqrMagnitude;
            if (aa < 1e-12f)
                return false;
            float bb = 2f * Vector3.Dot(f, d);
            float disc = bb * bb - 4f * aa * cc;
            if (disc < 0f)
                return false;
            t = (-bb - Mathf.Sqrt(disc)) / (2f * aa);
            return t >= 0f && t <= 1f;
        }

        // The recorded state nearest e within `within` seconds that isn't a
        // pass, else e itself.
        private static float SnapToRecordedState(float[] t, bool[] isPass, float e, float within)
        {
            int lo = 0, hi = t.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) / 2;
                if (t[mid] <= e) lo = mid;
                else hi = mid;
            }
            float best = e, bestD = within;
            for (int i = Mathf.Max(0, lo - 1); i <= Mathf.Min(t.Length - 1, hi + 1); i++)
            {
                float d = Mathf.Abs(t[i] - e);
                if (!isPass[i] && d <= bestD)
                {
                    bestD = d;
                    best = t[i];
                }
            }
            return best;
        }
    }

    // Which recorded states are checkpoint passes. The recorder writes a state
    // on the physics tick every 0.1 s, plus one the moment the race counts a
    // checkpoint, stamped with that frame's time, and every state it writes
    // pushes the next 0.1 s state back by 0.1 s. Tick states carry the game's
    // fixed time exactly (n steps of 0.01f, as a float), so a pass is a state
    // that isn't on that clock, or one on it that came before the next 0.1 s
    // state was due. Only a pass that lands on the very tick that state was due
    // looks like it, and the caller places that one from the path.
    internal static class RecordedPasses
    {
        private const double GRID_STEP = 0.1;
        private const double TICK = 0.01;
        private static readonly double TickF = 0.01f;

        // Null when the timestamps don't follow the physics clock at all.
        public static bool[] Find(float[] t)
        {
            if (t == null || t.Length == 0)
                return null;
            int resyncs, grid;
            bool[] pass = Classify(t, 0, out resyncs, out grid);
            if (Consistent(resyncs, grid, t.Length))
                return pass;
            // A clock that rounds a step differently: allow one float step.
            pass = Classify(t, 1, out resyncs, out grid);
            return Consistent(resyncs, grid, t.Length) ? pass : null;
        }

        private static bool Consistent(int resyncs, int grid, int n)
        {
            return grid * 4 >= n && resyncs <= System.Math.Max(2, grid / 20);
        }

        private static bool[] Classify(float[] t, int ulps, out int resyncs, out int grid)
        {
            int n = t.Length;
            var pass = new bool[n];
            resyncs = 0;
            grid = 0;
            double last = double.NaN;
            int since = 0;
            for (int i = 0; i < n; i++)
            {
                bool isPass;
                if (!OnTick(t[i], ulps))
                    isPass = true;
                else if (double.IsNaN(last))
                    isPass = false;
                else
                {
                    double d = t[i] - (last + GRID_STEP * (1 + since));
                    isPass = d < -0.005;
                    if (!isPass && d > 0.005)
                        resyncs++;
                }
                if (isPass)
                {
                    pass[i] = true;
                    since++;
                }
                else
                {
                    last = t[i];
                    since = 0;
                    grid++;
                }
            }
            return pass;
        }

        private static bool OnTick(float t, int ulps)
        {
            double k = System.Math.Round(t / TICK);
            if (ulps == 0)
                return (float)(k * TickF) == t;
            float tick = (float)(k * TICK);
            double a = System.Math.Abs((double)tick);
            double step = a < 1e-30 ? 1e-45 : System.Math.Pow(2.0, System.Math.Floor(System.Math.Log(a, 2.0)) - 23.0);
            return System.Math.Abs((double)t - tick) <= ulps * step * 1.01;
        }
    }
}
