using System.Diagnostics;

namespace AgentFleet.Tests;

public sealed class ModelLabProcessTests
{
    [Theory]
    [InlineData("powershell.exe")]
    [InlineData("powershell")]
    [InlineData("pwsh")]
    [InlineData("PowerShell.EXE")]
    public void A_powershell_child_does_not_inherit_PSModulePath(string file)
    {
        var info = new ProcessStartInfo(file);
        info.Environment["PSModulePath"] = @"C:\Program Files\PowerShell\Modules";

        SystemLabProcessLauncher.RemoveModulePathForPowerShell(info);

        Assert.False(info.Environment.ContainsKey("PSModulePath"));
    }

    [Fact]
    public void Other_programs_keep_PSModulePath()
    {
        var info = new ProcessStartInfo("wsl.exe");
        info.Environment["PSModulePath"] = "kept";

        SystemLabProcessLauncher.RemoveModulePathForPowerShell(info);

        Assert.Equal("kept", info.Environment["PSModulePath"]);
    }
}
