// =============================================================================
// Tests for CycleTimeAnalyzer
// =============================================================================

using FluentAssertions;
using JiraAnalyticsCli.Models;
using JiraAnalyticsCli.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace JiraAnalyticsCli.Tests.Services;

/// <summary>
/// Covers weekly bucketing, cutoff filtering, percentile interpolation and negative-value
/// handling in <see cref="CycleTimeAnalyzer"/>.
/// </summary>
public class CycleTimeAnalyzerTests
{
    // GetWeeklyTrend's cutoff is relative to UtcNow, so fixtures dated 2025-2026 need a long lookback.
    private const int LongLookbackWeeks = 1000;

    private readonly Mock<IJiraApiService> _jiraServiceMock;
    private readonly Mock<ILogger<CycleTimeAnalyzer>> _loggerMock;
    private readonly CycleTimeAnalyzer _analyzer;

    public CycleTimeAnalyzerTests()
    {
        this._jiraServiceMock = new Mock<IJiraApiService>();
        this._loggerMock = new Mock<ILogger<CycleTimeAnalyzer>>();
        this._analyzer = new CycleTimeAnalyzer(this._jiraServiceMock.Object, this._loggerMock.Object);
    }

    private static DateTime Utc(int year, int month, int day) =>
        new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    private static JiraIssue CreateIssue(string key, DateTime created, DateTime? resolved) => new()
    {
        Key = key,
        IssueType = "Story",
        CreatedDate = created,
        ResolutionDate = resolved,
    };

    [Fact]
    public void GetWeeklyTrend_IssuesAcrossNewYear_InSameWeekShareBucket()
    {
        // 2025-12-31 (Wed) and 2026-01-02 (Fri) both belong to the week starting Monday 2025-12-29.
        var issues = new List<JiraIssue>
        {
            CreateIssue("A-1", Utc(2025, 12, 30), Utc(2025, 12, 31)),
            CreateIssue("A-2", Utc(2025, 12, 30), Utc(2026, 1, 2)),
        };

        var trend = this._analyzer.GetWeeklyTrend(issues, LongLookbackWeeks);

        trend.Should().HaveCount(1);
        trend[0].Timestamp.Should().Be(new DateTime(2025, 12, 29));
        trend[0].Value.Should().BeApproximately(2.0, 0.0001);
    }

    [Fact]
    public void GetWeeklyTrend_SundayAndFollowingMonday_FallInDifferentBuckets()
    {
        // 2026-01-04 is a Sunday (ends the week of 2025-12-29); 2026-01-05 is the Monday that starts the next.
        var issues = new List<JiraIssue>
        {
            CreateIssue("B-1", Utc(2025, 12, 30), Utc(2026, 1, 4)),
            CreateIssue("B-2", Utc(2026, 1, 4), Utc(2026, 1, 5)),
        };

        var trend = this._analyzer.GetWeeklyTrend(issues, LongLookbackWeeks);

        trend.Select(p => p.Timestamp).Should().Equal(
            new DateTime(2025, 12, 29),
            new DateTime(2026, 1, 5));
    }

    [Fact]
    public void GetWeeklyTrend_ReturnsBucketsOldestFirst()
    {
        var issues = new List<JiraIssue>
        {
            CreateIssue("C-1", Utc(2026, 2, 1), Utc(2026, 2, 10)),
            CreateIssue("C-2", Utc(2026, 1, 1), Utc(2026, 1, 12)),
        };

        var trend = this._analyzer.GetWeeklyTrend(issues, LongLookbackWeeks);

        trend.Select(p => p.Timestamp).Should().BeInAscendingOrder();
    }

    [Fact]
    public void GetWeeklyTrend_ExcludesIssuesOlderThanCutoff()
    {
        var now = DateTime.UtcNow;
        var recent = now.AddDays(-1);
        var stale = now.AddDays(-30);
        var issues = new List<JiraIssue>
        {
            CreateIssue("D-1", recent.AddDays(-1), recent),
            CreateIssue("D-2", stale.AddDays(-1), stale),
        };

        // Two-week lookback: the 30-day-old resolution is outside the window.
        var trend = this._analyzer.GetWeeklyTrend(issues, weeks: 2);

        trend.Should().HaveCount(1);
        trend[0].Timestamp.Should().Be(StartOfIsoWeek(recent));
    }

    [Fact]
    public async Task AnalyzeProjectAsync_InterpolatesPercentiles()
    {
        // Cycle times 1, 2, 3, 4 days. Sorted index for P50 = 1.5 -> 2.5; P75 = 2.25 -> 3.25.
        var created = Utc(2026, 3, 1);
        var issues = new List<JiraIssue>
        {
            CreateIssue("P-1", created, created.AddDays(1)),
            CreateIssue("P-2", created, created.AddDays(2)),
            CreateIssue("P-3", created, created.AddDays(3)),
            CreateIssue("P-4", created, created.AddDays(4)),
        };
        this._jiraServiceMock
            .Setup(s => s.GetProjectIssuesAsync("PROJ"))
            .ReturnsAsync(issues);

        var result = await this._analyzer.AnalyzeProjectAsync("PROJ");

        result.ProjectKey.Should().Be("PROJ");
        result.AverageCycleTime.Should().BeApproximately(2.5, 0.0001);
        result.MedianCycleTime.Should().BeApproximately(2.5, 0.0001);
        result.P50CycleTime.Should().BeApproximately(2.5, 0.0001);
        result.P75CycleTime.Should().BeApproximately(3.25, 0.0001);
    }

    [Fact]
    public async Task AnalyzeProjectAsync_IgnoresNegativeCycleTimes()
    {
        // The second issue is resolved before it was created; it must not affect the statistics.
        var created = Utc(2026, 3, 1);
        var issues = new List<JiraIssue>
        {
            CreateIssue("N-1", created, created.AddDays(2)),
            CreateIssue("N-2", created, created.AddDays(-5)),
            CreateIssue("N-3", created, created.AddDays(4)),
        };
        this._jiraServiceMock
            .Setup(s => s.GetProjectIssuesAsync("NEG"))
            .ReturnsAsync(issues);

        var result = await this._analyzer.AnalyzeProjectAsync("NEG");

        result.AverageCycleTime.Should().BeApproximately(3.0, 0.0001);
        result.MedianCycleTime.Should().BeApproximately(3.0, 0.0001);
    }

    private static DateTime StartOfIsoWeek(DateTime value)
    {
        var utc = value.ToUniversalTime();
        return utc.Date.AddDays(-((7 + (int)utc.DayOfWeek - 1) % 7));
    }
}
