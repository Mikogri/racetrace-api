using System.Text.Json.Nodes;
using RaceTrace.Api.Features.SeasonInsights;

namespace RaceTrace.Api.Tests;

public sealed class SeasonInsightsInputsTests
{
    [Fact]
    public void ReadPackageKeepsPerSystemPointsAndOnlyFirstValidSplit()
    {
        var field = JsonNode
            .Parse(
                """[[1,10,20,1,100021,"Finished",true,[[1,0],[1,17000],[1,17500],[2,45000]],[[100,12.5],[101,60]]],[2,10,20,null,null,"DNF",false,null,null]]"""
            )!
            .AsArray();
        var identities = JsonNode.Parse("""[[20,"Loic","Bruni","FRA"]]""")!.AsArray();
        var results = SeasonInsightsService.DecodeResults(field, identities);
        var finish = results[0];
        Assert.Equal(17000, finish.Splits[1]);
        Assert.Equal(45000, finish.Splits[2]);
        Assert.Equal([new InsightPoints(100, 12.5m), new InsightPoints(101, 60)], finish.Points);
        Assert.Equal(finish.Name, results[1].Name);
        Assert.Equal("FRA", results[1].CountryCode);
        Assert.Empty(results[1].Splits);
        Assert.Empty(results[1].Points);
        Assert.Null(results[1].Position);
        Assert.Equal("DNF", results[1].Status);
    }
}
