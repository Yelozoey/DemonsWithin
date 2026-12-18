using System;

namespace DemonsWithin
{
    // One entry per actual transition. A buffered input on its own never reaches this table.
    internal sealed class DuelContinuationMemory
    {
        internal readonly struct Link
        {
            internal readonly DuelActionAsset From, To;
            internal readonly DuelAction Input;
            internal readonly StrikeResult Result;
            internal readonly int Step, Votes;

            internal Link(DuelActionAsset from, DuelActionAsset to, DuelAction input, StrikeResult result, int step, int votes)
            {
                From = from;
                To = to;
                Input = input;
                Result = result;
                Step = step;
                Votes = votes;
            }
        }

        private readonly Link[] entries = new Link[16];
        internal int Count { get; private set; }
        internal int Demonstration { get; private set; }
        internal Link Latest => Demonstration > 0 && Count > 0 ? entries[(Count - 1) % entries.Length] : default;

        internal void Reset()
        {
            Count = Demonstration = 0;
            Array.Clear(entries, 0, entries.Length);
        }

        internal void EndDemonstration() => Demonstration = 0;

        // Reconstruct a way to perform the two visible moves from the shared move list.
        // Neither the opponent's button nor any buffered/canceled input enters this boundary.
        internal void Observe(DuelCombo chains, DuelActionAsset from, DuelActionAsset to, StrikeResult result, int step)
        {
            EndDemonstration();
            if (chains == null || from == null || to == null ||
                from.Space != ActionSpace.Ground || to.Space != ActionSpace.Ground) return;
            DuelAction route = DuelAction.None;
            bool alternative = false;
            foreach (var edge in chains.Links)
            {
                if (!edge.IsValid || edge.From != from || edge.To.Space != ActionSpace.Ground ||
                    !edge.MatchesResult(result) ||
                    edge.Input != DuelAction.Quick && !DuelCombo.IsBranchInput(edge.Input)) continue;
                if (edge.To != to) alternative = true;
                else if (route == DuelAction.None) route = edge.Input;
                else if (edge.Input != route) return; // Ambiguous gesture.
            }
            if (alternative && route != DuelAction.None)
                Add(from, to, route, result, step);
        }

        internal void Add(DuelActionAsset from, DuelActionAsset to, DuelAction input, StrikeResult result, int step)
        {
            entries[Count % entries.Length] = new Link(from, to, input, result, step, 1);
            Count++;
            Demonstration = step;
        }

        internal Link Preferred(DuelActionAsset from, StrikeResult result = StrikeResult.None)
        {
            if (from == null || Count < 2) return default;
            if (result != StrikeResult.None)
            {
                var exact = Majority(from, result, out int n);
                if (n >= 2) return exact;
            }
            return Majority(from, StrikeResult.None, out _);
        }

        private Link Majority(DuelActionAsset from, StrikeResult result, out int size)
        {
            size = 0;
            int length = Math.Min(Count, entries.Length);
            for (int i = 0; i < length && size < 6; i++)
            {
                Link candidate = entries[(Count - 1 - i) % entries.Length];
                if (candidate.From != from || result != StrikeResult.None && candidate.Result != result) continue;
                size++;
                int votes = 0, total = 0;
                for (int j = 0; j < length && total < 6; j++)
                {
                    Link other = entries[(Count - 1 - j) % entries.Length];
                    if (other.From != from || result != StrikeResult.None && other.Result != result) continue;
                    total++;
                    if (other.To == candidate.To && other.Input == candidate.Input) votes++;
                }
                if (votes >= 2 && votes * 2 > total)
                {
                    size = total;
                    return new Link(from, candidate.To, candidate.Input, candidate.Result, candidate.Step, votes);
                }
            }
            return default;
        }
    }
}
