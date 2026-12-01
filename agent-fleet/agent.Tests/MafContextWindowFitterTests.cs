#pragma warning disable MAAI001

using Microsoft.Extensions.AI;
using Xunit.Abstractions;

namespace AgentFleet.Tests;

public sealed partial class MafContextWindowFitterTests
{
    private readonly ITestOutputHelper _output;

    public MafContextWindowFitterTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Fitter_name_is_correct(bool collapse)
    {
        var fitter = new MafContextWindowFitter(collapse);
        Assert.Equal(collapse ? "maf-collapse" : "maf-truncate", fitter.Name);
    }
}
