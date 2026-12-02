using System;
using System.Collections.Generic;

namespace LiftoffGhostLines
{
    // One entry into a checkpoint's trigger volume. Gates entered within the
    // same instant (stacked or overlapping checkpoints) are one crossing, so
    // which of them the path touched first does not change its identity.
    internal struct GateCrossing
    {
        public int gate;
        public int[] alsoGates;   // other gates entered at the same instant; null when none
        public float time;

        public bool SharesGate(GateCrossing other)
        {
            if (gate == other.gate || Contains(other.alsoGates, gate))
                return true;
            if (alsoGates == null)
                return false;
            for (int i = 0; i < alsoGates.Length; i++)
                if (alsoGates[i] == other.gate || Contains(other.alsoGates, alsoGates[i]))
                    return true;
            return false;
        }

        public GateCrossing Absorb(GateCrossing other)
        {
            var ids = new List<int>();
            if (alsoGates != null)
                ids.AddRange(alsoGates);
            AddId(ids, other.gate);
            if (other.alsoGates != null)
                for (int i = 0; i < other.alsoGates.Length; i++)
                    AddId(ids, other.alsoGates[i]);
            return new GateCrossing { gate = gate, alsoGates = ids.Count > 0 ? ids.ToArray() : null, time = time };
        }

        private void AddId(List<int> ids, int id)
        {
            if (id != gate && !ids.Contains(id))
                ids.Add(id);
        }

        private static bool Contains(int[] ids, int id)
        {
            if (ids == null)
                return false;
            for (int i = 0; i < ids.Length; i++)
                if (ids[i] == id)
                    return true;
            return false;
        }
    }

    // Pairs a pilot's gate crossings with the reference pilot's: same gate,
    // same order. Keeps the most gates any in-order pairing can, and among
    // those the one whose lap fractions agree best. A crossing that is missed,
    // or recorded in a different order than the reference's, costs only that
    // gate; a first-match walk would jump to a later touch of the same gate
    // and lose every gate in between.
    internal static class GateSequenceMatch
    {
        // For each reference crossing, the index of the pilot crossing it pairs
        // with; -1 when none. Starts and spans are race start time and race
        // length, so the timing tiebreak works across different paces.
        public static int[] Align(IList<GateCrossing> refSeq, float refStart, float refSpan,
            IList<GateCrossing> seq, float start, float span)
        {
            int n = refSeq.Count, m = seq.Count;
            var pair = new int[n];
            for (int i = 0; i < n; i++)
                pair[i] = -1;
            if (n == 0 || m == 0)
                return pair;
            if (!(refSpan > 0f)) refSpan = 1f;
            if (!(span > 0f)) span = refSpan;

            // Each pair scores 1 minus a timing penalty below 1/(pairs+1), so
            // the penalties together never outweigh one more gate.
            double eps = 1.0 / (Math.Min(n, m) + 1);
            var score = new double[n + 1, m + 1];
            var step = new byte[n + 1, m + 1];   // 1 = pair, 2 = skip ref, 3 = skip pilot
            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    double best = score[i - 1, j];
                    byte how = 2;
                    if (score[i, j - 1] > best)
                    {
                        best = score[i, j - 1];
                        how = 3;
                    }
                    if (refSeq[i - 1].SharesGate(seq[j - 1]))
                    {
                        double f0 = (refSeq[i - 1].time - refStart) / (double)refSpan;
                        double f1 = (seq[j - 1].time - start) / (double)span;
                        double paired = score[i - 1, j - 1] + 1.0 - eps * Math.Min(1.0, Math.Abs(f0 - f1));
                        if (paired >= best)
                        {
                            best = paired;
                            how = 1;
                        }
                    }
                    score[i, j] = best;
                    step[i, j] = how;
                }
            }

            Backtrack(step, n, m, pair);
            return pair;
        }

        // Pairs the passes the game recorded (times, in order) with the
        // course's passages, in order, for a lap whose pass count doesn't match
        // the course. estimate is when the path flies each passage (NaN: not
        // found). Keeps as many pairs as any in-order pairing can, and among
        // those the closest in time. For each passage, the index of its
        // recorded pass; -1 when none.
        public static int[] PairPasses(IList<float> passes, IList<float> estimate)
        {
            int n = estimate.Count, m = passes.Count;
            var pair = new int[n];
            for (int i = 0; i < n; i++)
                pair[i] = -1;
            if (n == 0 || m == 0)
                return pair;

            // A pair costs under 1 and a skip costs 1, so pairing always beats
            // leaving a passage and a pass both unpaired.
            const double SKIP = 1.0;
            var cost = new double[n + 1, m + 1];
            var step = new byte[n + 1, m + 1];   // 1 = pair, 2 = skip passage, 3 = skip pass
            for (int i = 1; i <= n; i++)
            {
                cost[i, 0] = i * SKIP;
                step[i, 0] = 2;
            }
            for (int j = 1; j <= m; j++)
            {
                cost[0, j] = j * SKIP;
                step[0, j] = 3;
            }
            for (int i = 1; i <= n; i++)
            {
                for (int j = 1; j <= m; j++)
                {
                    double best = cost[i - 1, j] + SKIP;
                    byte how = 2;
                    if (cost[i, j - 1] + SKIP < best)
                    {
                        best = cost[i, j - 1] + SKIP;
                        how = 3;
                    }
                    float e = estimate[i - 1];
                    double pc = float.IsNaN(e) ? 0.5 : 0.9 * Math.Min(1.0, Math.Abs(passes[j - 1] - e) / 0.5);
                    if (cost[i - 1, j - 1] + pc <= best)
                    {
                        best = cost[i - 1, j - 1] + pc;
                        how = 1;
                    }
                    cost[i, j] = best;
                    step[i, j] = how;
                }
            }
            Backtrack(step, n, m, pair);
            return pair;
        }

        private static void Backtrack(byte[,] step, int n, int m, int[] pair)
        {
            int a = n, b = m;
            while (a > 0 && b > 0)
            {
                byte how = step[a, b];
                if (how == 1)
                {
                    pair[a - 1] = b - 1;
                    a--;
                    b--;
                }
                else if (how == 2)
                    a--;
                else
                    b--;
            }
        }
    }
}
