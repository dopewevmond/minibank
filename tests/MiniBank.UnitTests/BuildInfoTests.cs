using MiniBank.Api.Observability;

namespace MiniBank.UnitTests;

public sealed class BuildInfoTests
{
    [Theory]
    [InlineData("1.0.0+193bd4a0da847677fa8d93f76a0dab619e5e635b", "1.0.0", "193bd4a0da847677fa8d93f76a0dab619e5e635b")]
    [InlineData("2.3.4-beta.1+abc123", "2.3.4-beta.1", "abc123")]
    [InlineData("1.0.0", "1.0.0", BuildInfo.UnknownCommit)]
    [InlineData("1.0.0+", "1.0.0", BuildInfo.UnknownCommit)]
    [InlineData("", "unknown", BuildInfo.UnknownCommit)]
    [InlineData(null, "unknown", BuildInfo.UnknownCommit)]
    public void Parse_SplitsVersionAndCommit(string? informationalVersion, string expectedVersion, string expectedCommit)
    {
        var info = BuildInfo.Parse(informationalVersion);

        Assert.Equal(expectedVersion, info.Version);
        Assert.Equal(expectedCommit, info.Commit);
    }
}
