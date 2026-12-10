using System.Globalization;
using JiraAnalyticsCli.Models;
using JiraAnalyticsCli.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace JiraAnalyticsCli.Tests.Services;

/// <summary>
/// Unit tests for <see cref="ExportService"/> format handling in burndown chart export.
/// </summary>
public class ExportServiceTests
{
    private const int SprintId = 1;

    private readonly Mock<IJiraApiService> _jiraServiceMock;
    private readonly ExportService _service;

    /// <summary>
    /// Initializes a new instance of <see cref="ExportServiceTests"/> with a Jira mock that returns one sprint and one burndown snapshot.
    /// </summary>
    public ExportServiceTests()
    {
        this._jiraServiceMock = new Mock<IJiraApiService>();
        this._jiraServiceMock
            .Setup(j => j.GetSprintAsync(SprintId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Sprint { Id = SprintId, Name = "Sprint 1" });
        this._jiraServiceMock
            .Setup(j => j.GetSprintIssuesAsync(SprintId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<JiraIssue>());
        this._jiraServiceMock
            .Setup(j => j.GetBurndownDataAsync(SprintId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new List<BurndownSnapshot>
            {
                new() { SprintId = SprintId, TotalStoryPoints = 10, RemainingStoryPoints = 5 }
            });

        this._service = new ExportService(
            this._jiraServiceMock.Object,
            new Mock<IAnalyticsService>().Object,
            new Mock<ILogger<ExportService>>().Object,
            new Mock<IServiceProvider>().Object);
    }

    /// <summary>
    /// Verifies that an unsupported burndown format throws <see cref="NotSupportedException"/>, lists the supported formats,
    /// and does not create an output file.
    /// </summary>
    /// <param name="format">A format that burndown export does not support.</param>
    /// <returns>A task that represents the asynchronous test execution.</returns>
    [Theory]
    [InlineData("csv")]
    [InlineData("pdf")]
    [InlineData("pngg")]
    public async Task ExportBurndownChart_ShouldThrowNotSupported_WhenFormatIsUnsupported(string format)
    {
        var outputPath = Path.Combine(Path.GetTempPath(), $"burndown-{Guid.NewGuid():N}.{format}");

        try
        {
            var ex = await Assert.ThrowsAsync<NotSupportedException>(
                () => this._service.ExportBurndownChart(SprintId, format, outputPath));

            Assert.Contains("png", ex.Message, StringComparison.Ordinal);
            Assert.Contains("svg", ex.Message, StringComparison.Ordinal);
            Assert.Contains("json", ex.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(outputPath));
        }
        finally
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }

    /// <summary>
    /// Verifies that an upper-case format is accepted and encoded as PNG when the current culture is Turkish,
    /// where <c>ToLower()</c> maps 'I' to a dotless letter.
    /// </summary>
    /// <returns>A task that represents the asynchronous test execution.</returns>
    [Fact]
    public async Task ExportBurndownChart_ShouldAcceptUpperCasePng_WhenCurrentCultureIsTurkish()
    {
        var previousCulture = CultureInfo.CurrentCulture;
        var outputPath = Path.Combine(Path.GetTempPath(), $"burndown-{Guid.NewGuid():N}.png");

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");

            await this._service.ExportBurndownChart(SprintId, "PNG", outputPath);

            Assert.True(File.Exists(outputPath));
            var header = await File.ReadAllBytesAsync(outputPath);
            Assert.True(header.Length >= 4);
            Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47 }, header[..4]);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
    }
}
