using System.Text.RegularExpressions;

namespace MatDo.Tests;

/// <summary>
/// Who may write in the workflow that builds and publishes MatDo: installed versions take their update from its releases without asking, so no step that runs a
/// package, a build target or a test may hold a token that replaces them.
/// </summary>
public sealed class WorkflowTests
{
    private static readonly string Workflow = Read();

    /// <summary>What stands above the jobs holds for all of them.</summary>
    private static readonly string Top = Workflow[..Workflow.IndexOf("\njobs:\n", StringComparison.Ordinal)];

    [Fact]
    public void Only_the_job_that_publishes_may_write()
    {
        Assert.Matches(@"\npermissions:\n(  #[^\n]*\n)*  contents: read\b", Top);
        Assert.DoesNotMatch(@"_TOKEN:|secrets\.|github\.token", Top);
        var publish = Workflow.IndexOf("\n  publish:\n", StringComparison.Ordinal);
        var write = Assert.Single(Regex.Matches(Workflow, @":\s*write\b"));
        Assert.True(publish > 0 && write.Index > publish, "a job that builds may write");
        Assert.DoesNotContain("dotnet ", Workflow[publish..]); // it runs no code of the solution
    }

    [Fact]
    public void No_checkout_leaves_the_token_behind()
    {
        var checkouts = Regex.Split(Workflow, @"\n      - ").Where(step => step.StartsWith("uses: actions/checkout@", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(checkouts);
        Assert.All(checkouts, step => Assert.Contains("persist-credentials: false", step));
    }

    [Fact]
    public void The_token_of_the_packages_reaches_only_the_steps_that_restore()
    {
        var steps = Regex.Split(Workflow[Top.Length..], @"\n      - ").Skip(1).ToList();
        static bool Restores(string step) => step.Contains("dotnet restore", StringComparison.Ordinal) || step.Contains("dotnet publish", StringComparison.Ordinal);
        Assert.Contains(steps, Restores);
        Assert.All(steps, step => Assert.Equal(Restores(step), step.Contains("NUGET_AUTH_TOKEN:", StringComparison.Ordinal)));
    }

    /// <summary>The file in the repository above the test run, with LF line ends whatever git made of them.</summary>
    private static string Read()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "MatDo.slnx")))
            {
                return File.ReadAllText(Path.Combine(folder.FullName, ".github", "workflows", "desktop.yml")).Replace("\r\n", "\n", StringComparison.Ordinal);
            }
        }

        throw new DirectoryNotFoundException("MatDo.slnx was not found above " + AppContext.BaseDirectory);
    }
}
