namespace DemonsWithin
{
    // Observes newly started attacks after a ground opener missed. No input or future frames.
    internal sealed class DuelMissReplies
    {
        internal enum Pattern { Unknown, Rush, Wait }
        internal const float StepInRange = 3.2f;
        private int first = -1, previousVersion;
        private const float MemorySeconds = 16f;
        private float age, elapsed, parryRemaining;
        private int recent, amount;
        internal bool Pending => first >= 0;
        internal int PendingStep => first;
        internal int PreviousMiss { get; private set; }
        internal int LastMiss { get; private set; }
        private bool changedReply;
        internal bool ParryLock { get; private set; }
        internal bool Rechecking => changedReply || ParryLock;
#if UNITY_EDITOR
        internal bool IgnoreContradiction;
#endif
        private bool testingRush;
        internal bool CanPredict => Read == Pattern.Rush && !Rechecking && !Pending;
        internal int Samples => amount;
        internal int ConsecutiveRush { get; private set; }
        internal int Revision { get; private set; }
        internal int AgeMs => (int)(age * 1000 + .5f);
        internal int LastStartMs { get; private set; }
        internal Pattern Read => amount < 2 ? Pattern.Unknown :
            (recent & 3) == 3 ? Pattern.Rush : (recent & 3) == 0 ? Pattern.Wait : Pattern.Unknown;

        internal void Clear()
        {
            first = -1;
            age = elapsed = parryRemaining = 0;
            ParryLock = false;
            Forget();
        }

        private void Forget()
        {
            PreviousMiss = LastMiss = 0;
            changedReply = testingRush = false;
            recent = amount = ConsecutiveRush = LastStartMs = 0;
            Revision++;
        }

        internal void CancelWindow() => first = -1;

        internal void Countered()
        {
#if UNITY_EDITOR
            if (IgnoreContradiction) return;
#endif
            // One parry may be incidental. Two within the memory horizon
            // suspend only this prediction, not the ordinary ground tree.
            if (parryRemaining > 0)
            {
                Clear();
                ParryLock = true;
            }
            parryRemaining = MemorySeconds;
        }

        // An old pair cannot authorize a second commitment without another observation.
        internal void SpendRead()
        {
            if (Read != Pattern.Rush) return;
            amount = ConsecutiveRush = 1;
            PreviousMiss = 0;
            Revision++;
        }

        internal void Begin(int step, int version, bool predicted = false)
        {
            first = step;
            testingRush = predicted || Read == Pattern.Rush;
            previousVersion = version;
            elapsed = 0;
        }

        internal void Tick(int step, int version, bool attacking, bool interrupted, float delta)
        {
            age += delta;
            if (parryRemaining > 0)
            {
                parryRemaining -= delta;
                if (ParryLock && parryRemaining <= 0)
                {
                    ParryLock = false;
                    Forget(); // A pair formed during suspension cannot activate later.
                }
            }
            if (age > MemorySeconds && amount > 0)
                Forget();
            if (!Pending || first == step) return;
            elapsed += delta;
            bool started = attacking && version != previousVersion;
            // A player hit before starting any answer had no clean opportunity to choose.
            if (!started && interrupted)
            {
                first = -1;
                return;
            }
            if (!started && elapsed < .16f - .0001f) return;
            bool rush = started && elapsed <= .16f + .0001f;
            ConsecutiveRush = rush ? ConsecutiveRush + 1 : 0;
            // Only a completed, actionable contradiction raises the bar. A cancelled
            // sample or a second proposal for an old observation carries no weight.
            if (!rush && testingRush) changedReply = true;
#if UNITY_EDITOR
            if (IgnoreContradiction) changedReply = false;
#endif
            if (ConsecutiveRush >= 3) changedReply = false;
            PreviousMiss = LastMiss;
            LastMiss = first;
            LastStartMs = rush ? (int)(elapsed * 1000 + .5f) : 0;
            Revision++;
            recent = ((recent << 1) | (rush ? 1 : 0)) & 3;
            amount = System.Math.Min(2, amount + 1);
            first = -1;
            age = 0;
        }
    }
}
