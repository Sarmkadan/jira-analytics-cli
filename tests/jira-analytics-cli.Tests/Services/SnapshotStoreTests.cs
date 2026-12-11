// =============================================================================
// Tests for SnapshotStore
// =============================================================================

using System.Text.Json;
using FluentAssertions;
using JiraAnalyticsCli.Models;
using JiraAnalyticsCli.Services;
using Microsoft.Extensions.Logging;
using Xunit;

namespace JiraAnalyticsCli.Tests.Services;

/// <summary>
/// Covers round-tripping, ordering, corrupt/invalid line handling, argument checks, concurrent appends
/// and the <c>JIRA_SNAPSHOT_DIR</c> fallback in <see cref="SnapshotStore"/>. Each test gets its own temp
/// directory, which is deleted on dispose. The class shares a collection so the environment-variable test
/// never overlaps with the others.
/// </summary>
[Collection("SnapshotStore process environment")]
public sealed class SnapshotStoreTests : IDisposable
{
    private const string SnapshotDirectoryEnvironmentVariable = "JIRA_SNAPSHOT_DIR";
    private const int SprintId = 5;

    private static readonly DateTimeOffset BaseTimestamp = new(2026, 3, 2, 10, 0, 0, TimeSpan.Zero);

    private readonly string _dataDirectory;
    private readonly CapturingLogger<SnapshotStore> _logger;

    public SnapshotStoreTests()
    {
        this._dataDirectory = Path.Combine(Path.GetTempPath(), "snapshot-store-tests-" + Guid.NewGuid().ToString("N"));
        this._logger = new CapturingLogger<SnapshotStore>();
    }

    public void Dispose()
    {
        if (Directory.Exists(this._dataDirectory))
        {
            Directory.Delete(this._dataDirectory, recursive: true);
        }
    }

    private SnapshotStore CreateStore() => new(this._logger, this._dataDirectory);

    private string SprintFilePath => Path.Combine(this._dataDirectory, $"sprint-{SprintId}.jsonl");

    private static BurndownSnapshot CreateSnapshot(DateTimeOffset timestamp, int sprintId = SprintId) => new()
    {
        Timestamp = timestamp,
        SprintId = sprintId,
        TotalStoryPoints = 10,
        CompletedStoryPoints = 3,
        RemainingStoryPoints = 7,
        TotalIssueCount = 5,
        CompletedIssueCount = 1,
        RemainingIssueCount = 4,
        ScopeChanges = 2,
    };

    [Fact]
    public async Task LoadAsync_MissingFile_ReturnsEmpty()
    {
        var store = this.CreateStore();

        var loaded = await store.LoadAsync(SprintId);

        loaded.Should().BeEmpty();
        this._logger.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task AppendAsync_ThenLoadAsync_RoundTripsAllFields()
    {
        var store = this.CreateStore();
        var snapshot = new BurndownSnapshot
        {
            Timestamp = new DateTimeOffset(2026, 3, 2, 12, 30, 15, TimeSpan.FromHours(2)),
            SprintId = SprintId,
            TotalStoryPoints = 21,
            CompletedStoryPoints = 8,
            RemainingStoryPoints = 13,
            TotalIssueCount = 9,
            CompletedIssueCount = 4,
            RemainingIssueCount = 5,
            ScopeChanges = -3,
        };

        await store.AppendAsync(snapshot);
        var loaded = await store.LoadAsync(SprintId);

        loaded.Should().ContainSingle()
            .Which.Should().BeEquivalentTo(snapshot);
        loaded[0].Timestamp.Should().Be(snapshot.Timestamp);
        loaded[0].Timestamp.Offset.Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public async Task LoadAsync_SnapshotsAppendedOutOfOrder_ReturnedOrderedByTimestamp()
    {
        var store = this.CreateStore();
        var first = CreateSnapshot(BaseTimestamp);
        var second = CreateSnapshot(BaseTimestamp.AddHours(1));
        var third = CreateSnapshot(BaseTimestamp.AddHours(2));

        await store.AppendAsync(third);
        await store.AppendAsync(first);
        await store.AppendAsync(second);

        var loaded = await store.LoadAsync(SprintId);

        loaded.Select(s => s.Timestamp).Should().Equal(first.Timestamp, second.Timestamp, third.Timestamp);
    }

    [Fact]
    public async Task LoadAsync_TruncatedLastLine_SkipsItWithWarningAndKeepsOtherLines()
    {
        var store = this.CreateStore();
        await store.AppendAsync(CreateSnapshot(BaseTimestamp));
        await store.AppendAsync(CreateSnapshot(BaseTimestamp.AddHours(1)));
        File.AppendAllText(this.SprintFilePath, "{\"timestamp\":\"2026-03-02T12:00:00+00:00\",\"sprintId\":5,\"remainingStoryPoints\":");

        var loaded = await store.LoadAsync(SprintId);

        loaded.Should().HaveCount(2);
        this._logger.Messages.Should().ContainSingle(m =>
            m.Level == LogLevel.Warning && m.Message.Contains("corrupt snapshot line 3"));
    }

    [Fact]
    public async Task LoadAsync_ParsesButFailsValidation_SkipsLineWithWarning()
    {
        var store = this.CreateStore();
        await store.AppendAsync(CreateSnapshot(BaseTimestamp));

        var invalid = CreateSnapshot(BaseTimestamp.AddHours(1));
        invalid.CompletedStoryPoints = 6; // completed + remaining no longer equals total
        File.AppendAllText(this.SprintFilePath, JsonSerializer.Serialize(invalid) + Environment.NewLine);

        var loaded = await store.LoadAsync(SprintId);

        loaded.Should().ContainSingle()
            .Which.Timestamp.Should().Be(BaseTimestamp);
        this._logger.Messages.Should().ContainSingle(m =>
            m.Level == LogLevel.Warning && m.Message.Contains("invalid snapshot line 2"));
    }

    [Fact]
    public async Task LoadAsync_BlankLines_AreIgnoredWithoutWarnings()
    {
        Directory.CreateDirectory(this._dataDirectory);
        var first = JsonSerializer.Serialize(CreateSnapshot(BaseTimestamp));
        var second = JsonSerializer.Serialize(CreateSnapshot(BaseTimestamp.AddHours(1)));
        File.WriteAllText(this.SprintFilePath, $"{first}\n\n   \n{second}\n\t\n");

        var loaded = await this.CreateStore().LoadAsync(SprintId);

        loaded.Should().HaveCount(2);
        this._logger.Messages.Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task LoadAsync_NonPositiveSprintId_ThrowsArgumentOutOfRange(int sprintId)
    {
        var store = this.CreateStore();

        Func<Task> act = () => store.LoadAsync(sprintId);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task AppendAsync_NullSnapshot_ThrowsArgumentNull()
    {
        var store = this.CreateStore();

        Func<Task> act = () => store.AppendAsync(null!);

        await act.Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task AppendAsync_ConcurrentCalls_ProduceTwentyValidLines()
    {
        var store = this.CreateStore();

        await Task.WhenAll(Enumerable.Range(1, 20)
            .Select(i => store.AppendAsync(CreateSnapshot(BaseTimestamp.AddMinutes(i)))));

        var lines = File.ReadAllLines(this.SprintFilePath);
        lines.Should().HaveCount(20);
        lines.Should().OnlyContain(line => JsonSerializer.Deserialize<BurndownSnapshot>(line) != null);

        var loaded = await store.LoadAsync(SprintId);
        loaded.Should().HaveCount(20);
        this._logger.Messages.Should().BeEmpty();
    }

    [Fact]
    public async Task Constructor_NullDataDirectory_UsesJiraSnapshotDirEnvironmentVariable()
    {
        var previous = Environment.GetEnvironmentVariable(SnapshotDirectoryEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(SnapshotDirectoryEnvironmentVariable, this._dataDirectory);
            var store = new SnapshotStore(this._logger);

            await store.AppendAsync(CreateSnapshot(BaseTimestamp));

            File.Exists(this.SprintFilePath).Should().BeTrue();
        }
        finally
        {
            Environment.SetEnvironmentVariable(SnapshotDirectoryEnvironmentVariable, previous);
        }
    }
}
