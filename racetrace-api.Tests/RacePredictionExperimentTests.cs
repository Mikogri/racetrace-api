using RaceTrace.Api.PodiumBacktest;
using RaceTrace.Api.Services;

namespace RaceTrace.Api.Tests;

public sealed class RacePredictionExperimentTests
{
    private static readonly DateTimeOffset Cutoff = DateTimeOffset.Parse("2025-06-01");

    private static PredictionRun Run(
        string id,
        double? pace,
        bool incident = false,
        bool dnf = false,
        bool sameTrack = false,
        int age = 20
    ) =>
        new(
            id,
            Cutoff.AddDays(-age),
            sameTrack ? "target" : "other",
            false,
            null,
            pace,
            1,
            incident,
            dnf,
            false,
            1,
            false
        );

    [Fact]
    public void DamagedRunChangesRiskButNotPotentialWhenNoUsablePaceRemains()
    {
        var runs = new[] { Run("a", 90), Run("b", 94) };
        var clean = RacePredictionModel.Fit(
            "r",
            runs,
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.TrackRisk
        );
        var damaged = RacePredictionModel.Fit(
            "r",
            [.. runs, Run("c", null, true)],
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.TrackRisk
        );
        Assert.Equal(clean.Potential, damaged.Potential, 10);
        Assert.True(damaged.Risk > clean.Risk);
    }

    [Fact]
    public void DnfWithoutMeasuredSectorsStillCountsAsRisk()
    {
        PredictionRun[] runs = [Run("a", 89), Run("b", 92)];
        var clean = RacePredictionModel.Fit(
            "r",
            runs,
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.RecentRisk
        );
        var damaged = RacePredictionModel.Fit(
            "r",
            [.. runs, Run("c", null, dnf: true) with { Evidence = 0 }],
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.RecentRisk
        );
        Assert.True(damaged.DnfProbability > clean.DnfProbability);
        Assert.Equal(clean.Potential, damaged.Potential, 10);
    }

    [Fact]
    public void GoodLocalHistoryImprovesTrackPotential()
    {
        PredictionRun[] runs =
        [
            Run("a", 78),
            Run("b", 80),
            Run("c", 98, sameTrack: true, age: 360),
        ];
        var recent = RacePredictionModel.Fit(
            "r",
            runs,
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.RecentRisk
        );
        var track = RacePredictionModel.Fit(
            "r",
            runs,
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.TrackRisk
        );
        Assert.True(track.Potential > recent.Potential);
    }

    [Fact]
    public void FutureDataCannotAffectPrediction()
    {
        PredictionRun[] runs = [Run("a", 88), Run("b", 91)];
        var past = RacePredictionModel.Fit(
            "r",
            runs,
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.TrackRisk
        );
        var future = RacePredictionModel.Fit(
            "r",
            [.. runs, Run("c", 100, age: -1)],
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.TrackRisk
        );
        Assert.Equal(past, future);
    }

    [Fact]
    public void ChampionshipAndTitlePressureIncreaseRiskNotCleanPotential()
    {
        PredictionRun[] runs = [Run("a", 88), Run("b", 91)];
        var normal = RacePredictionModel.Fit(
            "r",
            runs,
            Cutoff,
            "target",
            null,
            false,
            0,
            RacePredictionVariant.ContextRisk
        );
        var pressure = RacePredictionModel.Fit(
            "r",
            runs,
            Cutoff,
            "target",
            null,
            true,
            0.9,
            RacePredictionVariant.ContextRisk
        );
        Assert.Equal(normal.Potential, pressure.Potential, 10);
        Assert.True(pressure.Risk > normal.Risk);
    }

    [Fact]
    public void HighPotentialRiderWithCertainDnfCannotWin()
    {
        PredictionDistribution[] riders = [new("a", 99, 2, 0, 1), new("b", 80, 2, 0, 0)];
        var result = RacePredictionModel.Simulate(riders, 1000, 123);
        Assert.Equal(0, result[0].WinProbability);
        Assert.Equal(1, result[1].WinProbability);
        Assert.Equal(1, result.Sum(p => p.WinProbability), 10);
    }

    [Fact]
    public void NonFinisherDoesNotReceiveTopFiveProbability()
    {
        PredictionDistribution[] riders = [new("a", 99, 2, 0, 1), new("b", 80, 2, 0, 0)];
        var result = RacePredictionModel.Simulate(riders, 1000, 123);
        Assert.Equal(0d, result[0].Top5Probability);
        Assert.Equal(1d, result[1].Top5Probability);
    }

    [Fact]
    public void RaceFieldExcludesResultsAfterTheWeekendStartedFromHistoricalEvidence()
    {
        var past = new Dictionary<string, PredictionRun[]> { ["r"] = [Run("old", 82)] };
        PredictionDistribution[] Predict(IReadOnlyDictionary<string, PredictionRun[]> history) =>
            RacePredictionModel.BuildField(
                "EM",
                history,
                new Dictionary<string, PredictionRun[]>(),
                Cutoff,
                Cutoff.AddDays(2),
                "target",
                null,
                false,
                new Dictionary<string, double>(),
                0,
                0
            );
        var before = Predict(past);
        past["r"] =
        [
            .. past["r"],
            Run("future", 100, age: -1) with
            {
                Final = true,
                Incident = true,
            },
        ];
        Assert.Equal(before, Predict(past));
    }

    [Fact]
    public void FinalRoundPressureUsesTheFinalRoundPointSchedule()
    {
        var system = System
            .Text.Json.Nodes.JsonNode.Parse(
                """
                {"competition_rank_id":1,"competition_levels":{"code":"world_cup"},"categories":{"code":"EM"},"valid_from_season":2025,"valid_to_season":2026,"point_system_stages":[{"awards_points":true,"awards_points_on_season_final_round":true,"point_rules":[{"position_from":1,"points":200,"season_final_points":250}]},{"awards_points":false,"awards_points_on_season_final_round":true,"point_rules":[{"position_from":1,"points":0,"season_final_points":50}]}]}
                """
            )!
            .AsObject();
        Assert.Equal(300, RacePredictionInputs.MaximumPoints([system], 2026, "EM", "1", true));
        Assert.Equal(200, RacePredictionInputs.MaximumPoints([system], 2026, "EM", "1", false));
    }

    [Fact]
    public void CategoryProfilesPrioritizeDifferentEvidence()
    {
        var history = new Dictionary<string, PredictionRun[]>
        {
            ["r"] = [Run("recent", 75), Run("track", 99, sameTrack: true, age: 400)],
        };
        PredictionDistribution Predict(string category) =>
            Assert.Single(
                RacePredictionModel.BuildField(
                    category,
                    history,
                    new Dictionary<string, PredictionRun[]>(),
                    Cutoff,
                    Cutoff,
                    "target",
                    null,
                    false,
                    new Dictionary<string, double>(),
                    0,
                    0
                )
            );
        Assert.True(Predict("EM").Potential > Predict("EW").Potential);
    }

    [Fact]
    public void SameDayQualifyingEvidenceIsIndependentOfDatabaseRowOrder()
    {
        var q1 = Run("target", 70) with { Date = Cutoff.AddHours(-1), SessionOrder = 2 };
        var q2 = Run("target", 98) with { Date = q1.Date, SessionOrder = 3 };
        PredictionDistribution Predict(PredictionRun[] weekend) =>
            RacePredictionModel.Fit(
                "r",
                [Run("old", 82)],
                Cutoff,
                "target",
                null,
                false,
                0,
                RacePredictionVariant.ContextTrackHeavy,
                weekend
            );
        Assert.Equal(Predict([q1, q2]), Predict([q2, q1]));
    }

    [Fact]
    public void ScoresAssignedToMissingWinnerAreNotCountedAsCorrect()
    {
        var scores = RaceWinEvaluation.Score(
            [new("a", 1, 1)],
            new Dictionary<string, int> { ["b"] = 1, ["a"] = 2 }
        );
        Assert.False(scores.WinnerHit);
        Assert.False(scores.WinnerInField);
        Assert.True(scores.LogLoss > 10);
    }
}
