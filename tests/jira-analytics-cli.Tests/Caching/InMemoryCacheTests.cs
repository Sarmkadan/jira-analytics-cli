// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using FluentAssertions;
using JiraAnalyticsCli.Caching;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace JiraAnalyticsCli.Tests.Caching;

/// <summary>
/// Contains unit tests for the <see cref="InMemoryCache"/> class.
/// Covers round-trips, expiration, pattern removal, statistics and concurrent mutation bookkeeping.
/// </summary>
public class InMemoryCacheTests
{
    private static InMemoryCache CreateCache() =>
        new(NullLogger<InMemoryCache>.Instance);

    private static CachePolicy CreatePolicy(string key) =>
        CachePolicy.WithAbsoluteExpiration(key, TimeSpan.FromMinutes(5));

    /// <summary>
    /// Creates a policy whose absolute lifetime is already in the past, so the entry is expired on first read.
    /// </summary>
    private static CachePolicy CreateExpiredPolicy(string key) =>
        CachePolicy.WithAbsoluteExpiration(key, TimeSpan.FromMinutes(-1));

    /// <summary>
    /// Complex value type used to verify JSON round-trips.
    /// </summary>
    public sealed class CacheSample
    {
        public string Name { get; set; } = string.Empty;
        public int Count { get; set; }
        public List<string> Tags { get; set; } = new();
    }

    // -------------------------------------------------------------------------
    // Set / Get
    // -------------------------------------------------------------------------

    /// <summary>
    /// Tests that a complex object stored with <see cref="InMemoryCache.Set{T}"/> is returned equal by <see cref="InMemoryCache.Get{T}"/>.
    /// </summary>
    [Fact]
    public void Set_ThenGet_RoundTripsComplexObject()
    {
        var cache = CreateCache();
        var sample = new CacheSample { Name = "sprint-42", Count = 7, Tags = new List<string> { "a", "b" } };

        cache.Set("sample", sample, CreatePolicy("sample"));

        cache.Get<CacheSample>("sample").Should().BeEquivalentTo(sample);
    }

    /// <summary>
    /// Tests that <see cref="InMemoryCache.Get{T}"/> returns the supplied default and counts a miss for an unknown key.
    /// </summary>
    [Fact]
    public void Get_MissingKey_ReturnsDefaultValueAndIncrementsMisses()
    {
        var cache = CreateCache();

        var result = cache.Get<string>("missing", "fallback");

        result.Should().Be("fallback");
        cache.GetStatistics().Misses.Should().Be(1);
    }

    /// <summary>
    /// Tests that overwriting an existing key replaces its value without increasing the entry count.
    /// </summary>
    [Fact]
    public void Set_SameKeyTwice_KeepsEntryCountAtOneAndReturnsLatestValue()
    {
        var cache = CreateCache();

        cache.Set("key", "first", CreatePolicy("key"));
        cache.Set("key", "second", CreatePolicy("key"));

        cache.GetStatistics().EntryCount.Should().Be(1);
        cache.Get<string>("key").Should().Be("second");
    }

    // -------------------------------------------------------------------------
    // Expiration
    // -------------------------------------------------------------------------

    /// <summary>
    /// Tests that an entry past its absolute expiration returns the default, counts an eviction and is removed from the entry count.
    /// </summary>
    [Fact]
    public void Get_ExpiredAbsolutePolicy_ReturnsDefaultAndEvicts()
    {
        var cache = CreateCache();
        cache.Set("key", "value", CreateExpiredPolicy("key"));

        var result = cache.Get<string>("key", "fallback");

        result.Should().Be("fallback");
        var stats = cache.GetStatistics();
        stats.Evictions.Should().Be(1);
        stats.EntryCount.Should().Be(0);
    }

    /// <summary>
    /// Tests that a read through <see cref="InMemoryCache.Get{T}"/> extends a sliding expiration window.
    /// </summary>
    [Fact]
    public void Get_SlidingExpiration_IsExtendedByAccess()
    {
        var cache = CreateCache();
        var window = TimeSpan.FromSeconds(1);
        cache.Set("key", "value", CachePolicy.WithSlidingExpiration("key", window));

        // Each gap is half the window; without the sliding reset the second read would fall outside it.
        Thread.Sleep(TimeSpan.FromMilliseconds(500));
        cache.Get<string>("key").Should().Be("value");

        Thread.Sleep(TimeSpan.FromMilliseconds(500));
        cache.Get<string>("key").Should().Be("value");

        cache.GetStatistics().Evictions.Should().Be(0);
    }

    /// <summary>
    /// Tests that <see cref="InMemoryCache.CleanupExpired"/> removes only expired entries and returns how many it removed.
    /// </summary>
    [Fact]
    public void CleanupExpired_RemovesOnlyExpiredEntriesAndReturnsCount()
    {
        var cache = CreateCache();
        cache.Set("expired-1", "a", CreateExpiredPolicy("expired-1"));
        cache.Set("expired-2", "b", CreateExpiredPolicy("expired-2"));
        cache.Set("live", "c", CreatePolicy("live"));

        var removed = cache.CleanupExpired();

        removed.Should().Be(2);
        cache.GetStatistics().EntryCount.Should().Be(1);
        cache.Contains("live").Should().BeTrue();
    }

    // -------------------------------------------------------------------------
    // RemoveByPattern
    // -------------------------------------------------------------------------

    /// <summary>
    /// Tests that <c>*</c> and <c>?</c> wildcards in <see cref="InMemoryCache.RemoveByPattern"/> remove only matching keys.
    /// </summary>
    [Fact]
    public void RemoveByPattern_WildcardsRemoveOnlyMatchingKeys()
    {
        var cache = CreateCache();
        cache.Set("user:1", "a", CreatePolicy("user:1"));
        cache.Set("user:22", "b", CreatePolicy("user:22"));
        cache.Set("order:1", "c", CreatePolicy("order:1"));
        cache.Set("order:12", "d", CreatePolicy("order:12"));

        var starRemoved = cache.RemoveByPattern("user:*");
        var questionRemoved = cache.RemoveByPattern("order:?");

        starRemoved.Should().Be(2);
        questionRemoved.Should().Be(1);
        cache.Contains("user:1").Should().BeFalse();
        cache.Contains("user:22").Should().BeFalse();
        cache.Contains("order:1").Should().BeFalse();
        cache.Contains("order:12").Should().BeTrue();
        cache.GetStatistics().EntryCount.Should().Be(1);
    }

    /// <summary>
    /// Tests that regex metacharacters in a <see cref="InMemoryCache.RemoveByPattern"/> pattern are matched literally.
    /// </summary>
    [Fact]
    public void RemoveByPattern_DotInPattern_MatchesLiterally()
    {
        var cache = CreateCache();
        cache.Set("a.b", "dot", CreatePolicy("a.b"));
        cache.Set("axb", "other", CreatePolicy("axb"));

        var removed = cache.RemoveByPattern("a.b");

        removed.Should().Be(1);
        cache.Contains("a.b").Should().BeFalse();
        cache.Contains("axb").Should().BeTrue();
    }

    // -------------------------------------------------------------------------
    // Clear / Statistics
    // -------------------------------------------------------------------------

    /// <summary>
    /// Tests that <see cref="InMemoryCache.Clear"/> resets the entry count to zero.
    /// </summary>
    [Fact]
    public void Clear_ResetsEntryCountToZero()
    {
        var cache = CreateCache();
        cache.Set("a", "1", CreatePolicy("a"));
        cache.Set("b", "2", CreatePolicy("b"));
        cache.Set("c", "3", CreatePolicy("c"));

        cache.Clear();

        cache.GetStatistics().EntryCount.Should().Be(0);
        cache.Contains("a").Should().BeFalse();
    }

    /// <summary>
    /// Tests that <see cref="InMemoryCache.GetStatistics"/> reports a hit rate of zero when no requests were made.
    /// </summary>
    [Fact]
    public void GetStatistics_NoRequests_HitRateIsZero()
    {
        var cache = CreateCache();

        var stats = cache.GetStatistics();

        stats.Hits.Should().Be(0);
        stats.Misses.Should().Be(0);
        stats.HitRate.Should().Be(0);
    }

    // -------------------------------------------------------------------------
    // Concurrency
    // -------------------------------------------------------------------------

    /// <summary>
    /// Tests that the entry count stays equal to the number of live keys after concurrent Set and Remove on the same keys.
    /// </summary>
    [Fact]
    public void ParallelSetAndRemove_SameKeys_EntryCountMatchesLiveKeys()
    {
        var cache = CreateCache();
        var keys = Enumerable.Range(0, 10).Select(i => $"k{i}").ToArray();

        Parallel.For(0, 8, _ =>
        {
            for (var i = 0; i < 500; i++)
            {
                var key = keys[Random.Shared.Next(keys.Length)];
                if (Random.Shared.Next(2) == 0)
                {
                    cache.Set(key, i, CreatePolicy(key));
                }
                else
                {
                    cache.Remove(key);
                }
            }
        });

        var liveKeys = keys.Count(cache.Contains);
        cache.GetStatistics().EntryCount.Should().Be(liveKeys);
    }
}
