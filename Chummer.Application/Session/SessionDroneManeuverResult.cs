namespace Chummer.Application.Session;

public static class SessionDroneManeuverResult
{
    public static string Describe(SessionDroneManeuverReview review, IReadOnlyList<int> dice)
    {
        if (!review.CanRoll || dice.Count != review.Basis.DicePool || dice.Any(d => d is < 1 or > 6))
            throw new InvalidOperationException("A current supported review and its exact d6 result are required.");
        var b = review.Basis;
        string running = review.RccConfiguration is { } rcc
            ? $"Saved RCC {rcc.Selection.ConsoleId:D} sharing Maneuvering; all local drone programs stopped. "
                + $"Sharing {rcc.Selection.Sharing}; noise reduction {rcc.Selection.NoiseReduction}; "
                + $"setup operation {rcc.OperationId}; event {rcc.EventId}; setup digest {rcc.Digest}; configuration review {rcc.QuoteDigest}. "
            : "Selected local program active alone; all other local programs stopped; no RCC sharing. ";
        int hits = dice.Count(d => d >= 5), counted = Math.Min(hits, b.Handling!.Value);
        bool glitch = dice.Count(d => d == 1) > dice.Count / 2;
        return $"Autonomous drone Maneuvering · Pilot {b.Pilot} + Maneuvering {b.Maneuvering} = {dice.Count} dice [Handling {b.Handling}]. "
            + $"GM threshold {b.Selection.BaseThreshold}; terrain {b.Selection.Terrain}; final threshold {b.Threshold}. "
            + $"Dice [{string.Join(", ", dice)}]; hits {hits}; limited hits {counted}; "
            + (counted >= b.Threshold ? "success" : "failure")
            + (glitch ? hits == 0 ? "; critical glitch" : "; glitch" : "")
            + ". Outside initiative; aware autonomous Pilot, understood command, uncontested control, clear conditions. "
            + running
            + $"Drone {b.Selection.DroneId:D}; Maneuvering {b.Selection.ProgramId:D}; source review {b.QuoteDigest}. "
            + "Unopposed test only; the GM resolves failure and glitch consequences. No crash, movement or damage is applied.";
    }
}
