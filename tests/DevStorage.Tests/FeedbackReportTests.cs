using DevStorage.Core.Diagnostics;
using Xunit;

namespace DevStorage.Tests;

public class FeedbackReportTests
{
    [Fact]
    public void Keeps_only_recent_problems_with_paths_and_links_removed()
    {
        var log = string.Join("\n",
            "2026-10-09 10:00:00 INFO  Started version 0.3.38",
            "2026-10-09 10:00:01 WARN  Could not size 'C:\\Users\\someone\\Secret Project\\cache': access denied",
            "2026-10-09 10:00:02 ERROR Update failed: https://example.com/x?token=abc",
            "   at Some.Stack.Frame() in C:\\src\\file.cs:line 4",
            "2026-10-09 10:00:03 ERROR Share \\\\server\\home\\me failed");

        var problems = FeedbackReport.RecentProblems(log);

        Assert.Equal(3, problems.Count);
        Assert.DoesNotContain(problems, p => p.Contains("Secret Project") || p.Contains("someone"));
        Assert.DoesNotContain(problems, p => p.Contains("token") || p.Contains("server"));
        Assert.Contains("<path>", problems[0]);
        Assert.Contains("<link>", problems[1]);
        Assert.DoesNotContain(problems, p => p.Contains("Stack.Frame"));
    }

    [Fact]
    public void Keeps_at_most_the_last_few()
    {
        var log = string.Join("\n", Enumerable.Range(0, 20).Select(i => $"2026-10-09 10:00:{i:00} ERROR problem {i}"));
        var problems = FeedbackReport.RecentProblems(log);
        Assert.Equal(FeedbackReport.MaxProblems, problems.Count);
        Assert.EndsWith("problem 19", problems[^1]);
    }

    [Fact]
    public void Report_without_problems_has_only_versions()
    {
        var text = FeedbackReport.Build("1.0", "Windows 11", "2026-10-09 10:00:00 INFO  fine");
        Assert.DoesNotContain("Recent problems", text);
        Assert.Contains("App version: 1.0", text);
    }
}
