// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.ComponentModel.DataAnnotations;
using System.Diagnostics;
using System.Text.Json.Serialization;

namespace JiraAnalyticsCli.Models;

/// <summary>
/// Represents a Jira issue with all relevant metadata for analytics
/// </summary>
[DebuggerDisplay("{ToString(),nq}")]
public class JiraIssue
{
    private static readonly HashSet<string> CompletedStatuses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Done",
        "Closed",
        "Resolved"
    };

    [Required]
    [JsonPropertyName("key")]
    public string Key { get; set; } = string.Empty;

    [Required]
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [Required]
    [JsonPropertyName("summary")]
    public string Summary { get; set; } = string.Empty;

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [Required]
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    [Required]
    [JsonPropertyName("type")]
    public string IssueType { get; set; } = string.Empty;

    [JsonPropertyName("assignee")]
    public string? Assignee { get; set; }

    [JsonPropertyName("priority")]
    public string Priority { get; set; } = "Medium";

    [JsonPropertyName("storyPoints")]
    public int? StoryPoints { get; set; }

    [JsonPropertyName("dueDate")]
    public DateTime? DueDate { get; set; }

    [Required]
    [JsonPropertyName("created")]
    public DateTime CreatedDate { get; set; }

    [JsonPropertyName("updated")]
    public DateTime UpdatedDate { get; set; }

    [JsonPropertyName("resolutionDate")]
    public DateTime? ResolutionDate { get; set; }

    [JsonPropertyName("labels")]
    public List<string> Labels { get; set; } = new();

    [JsonPropertyName("components")]
    public List<string> Components { get; set; } = new();

    [JsonPropertyName("projectKey")]
    public string ProjectKey { get; set; } = string.Empty;

    [JsonPropertyName("sprintId")]
    public int? SprintId { get; set; }

    public bool IsOverdue()
    {
        // An issue is overdue if it has a due date that has passed and isn't resolved
        return this.DueDate.HasValue &&
               this.DueDate.Value < DateTime.UtcNow &&
               this.Status != "Done" &&
               this.Status != "Closed" &&
               !this.ResolutionDate.HasValue;
    }

    public bool IsHighPriority()
    {
        return this.Priority is "Critical" or "Blocker" or "High";
    }

    public int GetDaysOpenWithoutProgress()
    {
        // Calculate days open without status change
        var daysSinceCreation = (int)(DateTime.UtcNow - this.CreatedDate).TotalDays;
        return Math.Max(daysSinceCreation, 0);
    }

    public double GetCycleTime()
    {
        // Cycle time: from created to resolved (in days)
        if (!this.ResolutionDate.HasValue)
        {
            return (DateTime.UtcNow - this.CreatedDate).TotalDays;
        }

        return (this.ResolutionDate.Value - this.CreatedDate).TotalDays;
    }

    public bool IsInProgress()
    {
        return this.Status is "In Progress" or "In Review" or "Testing";
    }

    /// <summary>
    /// Determines whether the issue counts as finished for burndown purposes.
    /// </summary>
    /// <returns><see langword="true"/> when <see cref="Status"/> is "Done", "Closed" or "Resolved" (case-insensitive); otherwise <see langword="false"/>.</returns>
    public bool IsCompleted()
    {
        return CompletedStatuses.Contains(this.Status);
    }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(this.Key))
        {
            throw new ArgumentException("Issue key cannot be empty");
        }

        if (string.IsNullOrWhiteSpace(this.Summary))
        {
            throw new ArgumentException("Issue summary cannot be empty");
        }

        if (this.CreatedDate == default)
        {
            throw new ArgumentException("Created date must be set");
        }

        if (this.DueDate.HasValue && this.DueDate.Value < this.CreatedDate)
        {
            throw new ArgumentException("Due date cannot be before creation date");
        }
    }

    public override string ToString()
    {
        return $"[{this.Key}] {this.Status} - {this.StoryPoints ?? 0} pts, created {this.CreatedDate:yyyy-MM-dd}, " +
               $"resolved {this.ResolutionDate?.ToString("yyyy-MM-dd") ?? "open"}";
    }
}
