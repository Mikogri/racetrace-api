using RaceTrace.Api.Infrastructure.Telemetry;

namespace RaceTrace.Api.Services;

internal sealed record PredictionRun(
    string RoundId,
    DateTimeOffset Date,
    string TrackId,
    bool Wch,
    string? Condition,
    double? Pace,
    double Evidence,
    bool Incident,
    bool Dnf,
    bool Excluded,
    double? RankScore,
    bool Final,
    int SessionOrder = 0,
    long SessionId = 0
);

internal enum RacePredictionVariant
{
    RecentOnly,
    RecentRisk,
    TrackRisk,
    TrackHeavy,
    ContextRisk,
    ContextTrackHeavy,
    WeekendHeavy,
    MeanTrackRisk,
}

internal sealed record PredictionDistribution(
    string RiderId,
    double Potential,
    double Variation,
    double IncidentProbability,
    double DnfProbability
)
{
    public double Risk => IncidentProbability + DnfProbability;
    public double EvidenceConfidence { get; init; }
    public double TrackAdjustment { get; init; }
    public double ConditionsAdjustment { get; init; }
    public double RecentForm { get; init; }
    public double TitlePressure { get; init; }
    public double? TrackPace { get; init; }
}

internal sealed record WinPrediction(
    string RiderId,
    double WinProbability,
    double PodiumProbability,
    double Top5Probability = 0,
    double ExpectedPosition = 0
);

/// <summary>Shared production and backtest potential/risk model. No Rating or composite Consistency is an input.</summary>
internal static class RacePredictionModel
{
    public const string ModelVersion = "pace-risk-win-v1";
    public const int CandidateLimit = 30;

    public static RacePredictionVariant VariantForCategory(string category) =>
        string.Equals(category, "EM", StringComparison.OrdinalIgnoreCase)
            ? RacePredictionVariant.ContextTrackHeavy
            : RacePredictionVariant.RecentRisk;

    /// <summary>Uses the shared experimental cohort and the selected category's calibrated variant.</summary>
    public static PredictionDistribution[] BuildField(
        string category,
        IReadOnlyDictionary<string, PredictionRun[]> history,
        IReadOnlyDictionary<string, PredictionRun[]> weekend,
        DateTimeOffset targetStart,
        DateTimeOffset cutoff,
        string track,
        string? condition,
        bool wch,
        IReadOnlyDictionary<string, double> standings,
        double remainingPoints,
        int roundsRemaining
    )
    {
        history = history.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Where(run => run.Date < targetStart && run.Date < cutoff).ToArray()
        );
        weekend = weekend.ToDictionary(
            pair => pair.Key,
            pair => pair.Value.Where(run => !run.Final && run.Date < cutoff).ToArray()
        );
        var (incidentPrior, dnfPrior) = RacePredictionInputs.RiskPriors(history);
        var ids = history
            .Where(pair =>
                pair.Value.Any(run =>
                    !run.Excluded
                    && run.Pace.HasValue
                    && run.Date < targetStart
                    && (targetStart - run.Date).TotalDays <= 550
                )
            )
            .Select(pair => pair.Key)
            .Concat(
                weekend
                    .Where(pair =>
                        pair.Value.Any(run =>
                            !run.Excluded && !run.Final && run.Date < cutoff && run.Pace.HasValue
                        )
                    )
                    .Select(pair => pair.Key)
            )
            .Distinct()
            .Order()
            .ToArray();
        PredictionDistribution FitRider(string id, RacePredictionVariant variant) =>
            Fit(
                id,
                history.GetValueOrDefault(id) ?? [],
                cutoff,
                track,
                condition,
                wch,
                wch
                    ? 0
                    : RacePredictionInputs.TitlePressure(
                        id,
                        standings,
                        remainingPoints,
                        roundsRemaining
                    ),
                variant,
                weekend.GetValueOrDefault(id) ?? [],
                incidentPrior,
                dnfPrior
            );
        return ids.Select(id => FitRider(id, RacePredictionVariant.TrackRisk))
            .OrderByDescending(row => row.Potential)
            .ThenBy(row => row.RiderId)
            .Take(CandidateLimit)
            .Select(row => FitRider(row.RiderId, VariantForCategory(category)))
            .ToArray();
    }

    private sealed record PaceSample(double Value, double Weight);

    private sealed record RoundPace(
        string Id,
        DateTimeOffset Date,
        string Track,
        double Pace,
        double Weight,
        double? RankScore,
        string? Condition
    );

    public static PredictionDistribution Fit(
        string riderId,
        IReadOnlyList<PredictionRun> runs,
        DateTimeOffset cutoff,
        string track,
        string? condition,
        bool wch,
        double titlePressure,
        RacePredictionVariant variant,
        IReadOnlyList<PredictionRun>? weekend = null,
        double incidentPrior = 0.08,
        double dnfPrior = 0.03
    )
    {
        var history = runs.Where(run => run.Date < cutoff && !run.Excluded).ToArray();
        var rounds = history
            .Where(run => run.Pace is not null && run.Evidence > 0)
            .GroupBy(run => run.RoundId)
            .Select(group =>
            {
                var observations = group.ToArray();
                var weight = observations.Sum(run => run.Evidence);
                var ranks = observations
                    .Where(run => run.Final && run.RankScore.HasValue && !run.Incident && !run.Dnf)
                    .ToArray();
                // One observation per weekend: more qualifying sessions do not artificially enlarge track evidence.
                return new RoundPace(
                    group.Key,
                    observations.Max(run => run.Date),
                    observations[0].TrackId,
                    observations.Sum(run => run.Pace!.Value * run.Evidence) / weight,
                    Math.Min(1, weight),
                    ranks.Length == 0 ? null : ranks.Average(run => run.RankScore!.Value),
                    observations
                        .OrderByDescending(run => run.Final)
                        .ThenByDescending(run => run.Date)
                        .ThenByDescending(run => run.SessionOrder)
                        .ThenByDescending(run => run.SessionId)
                        .First()
                        .Condition
                );
            })
            .OrderByDescending(round => round.Date)
            .ThenBy(round => round.Id)
            .ToArray();
        var recent = rounds
            .Where(round => (cutoff - round.Date).TotalDays <= 550)
            .Take(5)
            .ToArray();
        var recentSamples = recent
            .Select(
                (round, i) =>
                    new PaceSample(
                        round.Pace,
                        round.Weight * Math.Pow(0.78, i) * Decay(cutoff, round.Date, 240)
                    )
            )
            .ToArray();
        var recentWeight = recentSamples.Sum(sample => sample.Weight);
        var recentMean = Mean(recentSamples, 65);
        var recentUpper = Quantile(recentSamples, 0.75, recentMean);
        var positive = variant != RacePredictionVariant.MeanTrackRisk;
        var potential = recentMean + (positive ? 0.35 * Math.Max(0, recentUpper - recentMean) : 0);
        // Retain a mild population prior when there is very little evidence.
        potential = 65 + (potential - 65) * recentWeight / (recentWeight + 0.25);
        var recentForm = potential - 65;
        var trackAdjustment = 0.0;
        var conditionsAdjustment = 0.0;
        double? trackPace = null;

        var useTrack =
            variant is not (RacePredictionVariant.RecentOnly or RacePredictionVariant.RecentRisk);
        var heavyTrack =
            variant is RacePredictionVariant.TrackHeavy or RacePredictionVariant.ContextTrackHeavy;
        if (useTrack)
        {
            var local = rounds.Where(round => round.Track == track).ToArray();
            var localSamples = local
                .Select(round => new PaceSample(
                    round.Pace,
                    round.Weight * Decay(cutoff, round.Date, 730)
                ))
                .ToArray();
            var localWeight = localSamples.Sum(sample => sample.Weight);
            var mean = Mean(localSamples, potential);
            if (localWeight > 0)
                trackPace = mean;
            var localPotential =
                mean
                + (positive ? 0.35 * Math.Max(0, Quantile(localSamples, .75, mean) - mean) : 0);
            var blend =
                (heavyTrack ? .85 : .55) * localWeight / (localWeight + (heavyTrack ? .85 : 1.6));
            trackAdjustment = blend * (localPotential - potential);
            potential += trackAdjustment;

            // Clean historical final places at this track add a small delivery/track bonus;
            // bad places (including incidents) never reduce the clean speed estimate.
            var successes = local
                .Where(round => round.RankScore.HasValue)
                .Select(round =>
                    Math.Max(0, round.RankScore!.Value - 85) / 15 * Decay(cutoff, round.Date, 730)
                )
                .Sum();
            var bonus = (heavyTrack ? 2.5 : 1.5) * successes / (localWeight + 2);
            potential += bonus;
            trackAdjustment += bonus;
        }

        // Conditions evidence is only supplied when known before the predicted final.
        var context =
            variant
            is RacePredictionVariant.ContextRisk
                or RacePredictionVariant.ContextTrackHeavy
                or RacePredictionVariant.WeekendHeavy;
        if (context && !string.IsNullOrWhiteSpace(condition))
        {
            var matching = recent
                .Where(round =>
                    string.Equals(round.Condition, condition, StringComparison.OrdinalIgnoreCase)
                )
                .ToArray();
            if (matching.Length > 0)
                conditionsAdjustment =
                    Math.Clamp(matching.Average(round => round.Pace) - recentMean, -8, 8)
                    * .28
                    * matching.Length
                    / (matching.Length + 3.0);
            potential += conditionsAdjustment;
        }

        var prefinal = (weekend ?? [])
            .Where(run =>
                run.Date < cutoff
                && !run.Final
                && !run.Excluded
                && run.Pace.HasValue
                && run.Evidence > 0
            )
            .OrderByDescending(run => run.Date)
            .ThenByDescending(run => run.SessionOrder)
            .ThenByDescending(run => run.SessionId)
            .ToArray();
        var evidenceWeight = recentWeight;
        if (prefinal.Length > 0)
        {
            var samples = prefinal
                .Select((run, i) => new PaceSample(run.Pace!.Value, run.Evidence * Math.Pow(.7, i)))
                .ToArray();
            var boost = variant == RacePredictionVariant.WeekendHeavy ? .72 : .47;
            var weight = samples.Sum(sample => sample.Weight);
            evidenceWeight += weight;
            var blend = recentWeight < .1 ? .9 : boost * weight / (weight + .35);
            potential += blend * (Mean(samples, potential) - potential);
        }

        var variance =
            (
                recentSamples.Sum(sample => sample.Weight * Math.Pow(sample.Value - recentMean, 2))
                + 3 * 20
            ) / (recentWeight + 3);
        // Expected clean variation is not composite Consistency and cannot double-count crashes.
        var variation = Math.Clamp(Math.Sqrt(variance) + (recentWeight < 1 ? 1 : 0), 2.2, 12);
        var exposure = history
            .Concat((weekend ?? []).Where(run => run.Date < cutoff && !run.Final && !run.Excluded))
            .Select(run =>
                (Run: run, Weight: (run.Final ? 1.0 : .35) * Decay(cutoff, run.Date, 365))
            )
            .ToArray();
        var total = exposure.Sum(item => item.Weight);
        var incident =
            (
                exposure.Where(item => item.Run.Incident && !item.Run.Dnf).Sum(item => item.Weight)
                + 8 * incidentPrior
            ) / (total + 8);
        var dnf =
            (exposure.Where(item => item.Run.Dnf).Sum(item => item.Weight) + 8 * dnfPrior)
            / (total + 8);
        if (useTrack)
        {
            var local = exposure.Where(item => item.Run.TrackId == track).ToArray();
            var weight = local.Sum(item => item.Weight);
            incident =
                (
                    incident * 5
                    + local
                        .Where(item => item.Run.Incident && !item.Run.Dnf)
                        .Sum(item => item.Weight)
                ) / (5 + weight);
            dnf =
                (dnf * 5 + local.Where(item => item.Run.Dnf).Sum(item => item.Weight))
                / (5 + weight);
        }
        if (context)
        {
            var riskMultiplier = (wch ? 1.25 : 1) * (1 + .35 * Math.Clamp(titlePressure, 0, 1));
            incident *= riskMultiplier;
            dnf *= riskMultiplier;
            if (wch)
            {
                var titles = history
                    .Where(run => run.Wch && run.Final && run.RankScore == 100 && !run.Dnf)
                    .Sum(run => Decay(cutoff, run.Date, 730));
                potential += Math.Min(1.0, titles * .65);
            }
            variation *= wch ? 1.10 : 1;
        }
        if (variant == RacePredictionVariant.RecentOnly)
            incident = dnf = 0;
        var scale = incident + dnf > .85 ? .85 / (incident + dnf) : 1;
        return new(riderId, Math.Clamp(potential, 0, 100), variation, incident * scale, dnf * scale)
        {
            EvidenceConfidence = evidenceWeight / (evidenceWeight + 0.25),
            TrackAdjustment = trackAdjustment,
            ConditionsAdjustment = conditionsAdjustment,
            RecentForm = recentForm,
            TitlePressure = context ? titlePressure : 0,
            TrackPace = trackPace,
        };
    }

    private static double Decay(DateTimeOffset cutoff, DateTimeOffset at, double halfLife) =>
        Math.Pow(.5, Math.Max(0, (cutoff - at).TotalDays) / halfLife);

    private static double Mean(PaceSample[] samples, double fallback)
    {
        var weight = samples.Sum(sample => sample.Weight);
        return weight > 0 ? samples.Sum(sample => sample.Value * sample.Weight) / weight : fallback;
    }

    private static double Quantile(PaceSample[] samples, double quantile, double fallback)
    {
        var target = samples.Sum(sample => sample.Weight) * quantile;
        if (target <= 0)
            return fallback;
        foreach (var sample in samples.OrderBy(sample => sample.Value))
        {
            target -= sample.Weight;
            if (target <= 0)
                return sample.Value;
        }
        return fallback;
    }

    public static IReadOnlyList<WinPrediction> Simulate(
        IReadOnlyList<PredictionDistribution> riders,
        int iterations,
        int seed,
        CancellationToken cancellationToken = default
    )
    {
        using var measurement = ApiTelemetry.Measure("podium");
        if (riders.Count == 0)
            return [];
        var random = new Random(seed);
        var wins = new int[riders.Count];
        var podiums = new int[riders.Count];
        var top5 = new int[riders.Count];
        var positionSums = new long[riders.Count];
        var scores = new (int Index, double Score)[riders.Count];
        for (var trial = 0; trial < iterations; trial++)
        {
            if ((trial & 255) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            for (var i = 0; i < riders.Count; i++)
            {
                var rider = riders[i];
                var outcome = random.NextDouble();
                var noise = Normal(random);
                var tail = Math.Abs(Normal(random));
                var pace = rider.Potential + rider.Variation * noise;
                if (outcome < rider.DnfProbability)
                    pace = double.NegativeInfinity;
                else if (outcome < rider.Risk)
                    pace -= 12 + tail * 15;
                scores[i] = (i, pace);
            }
            Array.Sort(scores, (a, b) => b.Score.CompareTo(a.Score));
            if (scores.Length > 0 && double.IsFinite(scores[0].Score))
                wins[scores[0].Index]++;
            for (var i = 0; i < scores.Length; i++)
            {
                var (index, score) = scores[i];
                var finished = double.IsFinite(score);
                positionSums[index] += finished ? i + 1 : scores.Length + 1;
                if (!finished)
                    continue;
                if (i < 3)
                    podiums[index]++;
                if (i < 5)
                    top5[index]++;
            }
        }
        return riders
            .Select(
                (rider, i) =>
                    new WinPrediction(
                        rider.RiderId,
                        wins[i] / (double)iterations,
                        podiums[i] / (double)iterations,
                        top5[i] / (double)iterations,
                        positionSums[i] / (double)iterations
                    )
            )
            .ToArray();
    }

    private static double Normal(Random random) =>
        Math.Sqrt(-2 * Math.Log(Math.Max(double.Epsilon, random.NextDouble())))
        * Math.Cos(2 * Math.PI * random.NextDouble());
}
