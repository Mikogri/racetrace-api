using RaceTrace.Api.Services;

namespace RaceTrace.Api.PodiumBacktest;

internal sealed record RaceWinScore(
    bool Forecast,
    bool WinnerInField,
    bool WinnerHit,
    bool WinnerInTop3,
    int PodiumInTop3,
    double Brier,
    double LogLoss,
    double ActualWinProbability
);

internal static class RaceWinEvaluation
{
    public static RaceWinScore Score(
        IReadOnlyList<WinPrediction> predictions,
        IReadOnlyDictionary<string, int> actual
    )
    {
        var winner = actual.Single(pair => pair.Value == 1).Key;
        if (predictions.Count == 0)
            return new(false, false, false, false, 0, 1, -Math.Log(1e-6), 0);
        var ordered = predictions
            .OrderByDescending(row => row.WinProbability)
            .ThenBy(row => row.RiderId)
            .ToArray();
        var inField = ordered.Any(row => row.RiderId == winner);
        var probability = ordered.FirstOrDefault(row => row.RiderId == winner)?.WinProbability ?? 0;
        var brier =
            ordered.Sum(row => Math.Pow(row.WinProbability - (row.RiderId == winner ? 1 : 0), 2))
            + (inField ? 0 : 1);
        return new(
            true,
            inField,
            ordered[0].RiderId == winner,
            ordered.Take(3).Any(row => row.RiderId == winner),
            ordered.Take(3).Count(row => actual.GetValueOrDefault(row.RiderId, int.MaxValue) <= 3),
            brier,
            -Math.Log(Math.Clamp(probability, 1e-6, 1)),
            probability
        );
    }
}
