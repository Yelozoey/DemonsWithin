namespace DemonsWithin
{
    // A completed, visible two-move sequence. Times are combat ticks, never input ticks.
    internal readonly struct DuelGroundPair
    {
        internal readonly DuelActionAsset From, To;
        internal readonly DuelAction Route;
        internal readonly StrikeResult Contact;
        internal readonly int Opener, Second, FirstExample, Previous, Examples;
        internal int Gap => Second - Opener;
        internal bool Learned => Examples >= 2;

        internal DuelGroundPair(DuelContinuationMemory.Link link, int opener, DuelGroundPair prior)
        {
            From = link.From;
            To = link.To;
            Route = link.Input;
            Contact = link.Result;
            Opener = opener;
            Second = link.Step;
            bool related = prior.From == From && prior.To == To && prior.Route == Route &&
                prior.Second > 0 && prior.Second < opener;
            FirstExample = related ? prior.FirstExample : Second;
            Previous = related ? prior.Second : 0;
            Examples = related ? prior.Examples + 1 : 1;
        }

        internal bool Current(DuelGroundPair latest, int step) =>
            Learned && Second < step && latest.Second >= Second &&
            latest.FirstExample == FirstExample && latest.From == From && latest.To == To && latest.Route == Route;
    }
}
