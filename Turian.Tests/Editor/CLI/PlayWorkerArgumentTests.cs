namespace Turian.Tests;

/// <summary>The Play worker command line.</summary>
public sealed class PlayWorkerArgumentTests
{
    /// <summary>A worker without a session stops before it touches the project.</summary>
    [Fact]
    public async Task AnEmptySessionIsRejected()
    {
        var directory = Directory.CreateTempSubdirectory("turian-worker-args-").FullName;
        try
        {
            var project = await new ProjectBootstrapper().CreateAsync(Path.Combine(directory, "game"));
            var (exitCode, output) = await PrecastBrickFixture.RunCli(directory, "playworker", project!,
                "--pipe", "none", "--scene", "none", "--session", Guid.Empty.ToString(), "--generation", "0",
                "--revision", "0");

            Assert.NotEqual(0, exitCode);
            Assert.Contains("Invalid Play worker session", output, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
