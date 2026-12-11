// =============================================================================
// Author: Vladyslav Zaiets | https://sarmkadan.com
// CTO & Software Architect
// =============================================================================

using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using JiraAnalyticsCli.Configuration;
using JiraAnalyticsCli.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace JiraAnalyticsCli.Tests.Services;

/// <summary>
/// Integration tests for JiraApiService validating HTTP error handling,
/// auth header format, pagination edge cases, and timeout behaviour.
/// </summary>
public class JiraApiServiceTests
{
    private static JiraApiService CreateService(
        HttpMessageHandler handler,
        string? apiToken = "test-token",
        string baseUrl = "https://jira.example.com")
    {
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri(baseUrl) };

        // Replicate the header setup performed by the DI container in Program.cs
        if (!string.IsNullOrEmpty(apiToken))
        {
            httpClient.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", apiToken);
        }
        httpClient.DefaultRequestHeaders.Accept.Add(
            new System.Net.Http.Headers.MediaTypeWithQualityHeaderValue("application/json"));

        var factoryMock = new Mock<IHttpClientFactory>();
        factoryMock.Setup(f => f.CreateClient("jira")).Returns(httpClient);

        var configMock = new Mock<ICliConfig>();
        configMock.Setup(c => c.JiraApiToken).Returns(apiToken ?? string.Empty);
        configMock.Setup(c => c.JiraBaseUrl).Returns(baseUrl);

        var loggerMock = new Mock<ILogger<JiraApiService>>();

        return new JiraApiService(factoryMock.Object, configMock.Object, loggerMock.Object);
    }

    // -------------------------------------------------------------------------
    // HTTP status code tests
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectAsync_Returns_Null_On_401_Unauthorized()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.Unauthorized);
        var sut = CreateService(handler);

        var result = await sut.GetProjectAsync("PROJ");

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetProjectAsync_Returns_Null_On_403_Forbidden()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.Forbidden);
        var sut = CreateService(handler);

        var result = await sut.GetProjectAsync("PROJ");

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetProjectAsync_Returns_Null_On_429_TooManyRequests()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.TooManyRequests);
        var sut = CreateService(handler);

        var result = await sut.GetProjectAsync("PROJ");

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetProjectAsync_Returns_Null_On_500_InternalServerError()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.InternalServerError);
        var sut = CreateService(handler);

        var result = await sut.GetProjectAsync("PROJ");

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetSprintIssuesAsync_Returns_Empty_On_401_Unauthorized()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.Unauthorized);
        var sut = CreateService(handler);

        var result = await sut.GetSprintIssuesAsync(1);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSprintIssuesAsync_Returns_Empty_On_500_InternalServerError()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.InternalServerError);
        var sut = CreateService(handler);

        var result = await sut.GetSprintIssuesAsync(1);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetProjectSprintsAsync_Returns_Empty_On_403_Forbidden()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.Forbidden);
        var sut = CreateService(handler);

        var result = await sut.GetProjectSprintsAsync("PROJ");

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task VerifyConnectionAsync_Returns_False_On_401_Unauthorized()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.Unauthorized);
        var sut = CreateService(handler);

        var result = await sut.VerifyConnectionAsync();

        result.Should().BeFalse();
    }

    [Fact]
    public async Task VerifyConnectionAsync_Returns_True_On_200_OK()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, "{}");
        var sut = CreateService(handler);

        var result = await sut.VerifyConnectionAsync();

        result.Should().BeTrue();
    }

    // -------------------------------------------------------------------------
    // Successful deserialization tests
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectAsync_Returns_Project_On_200_With_Valid_Json()
    {
        const string json = """
            {
                "id": "10001",
                "key": "PROJ",
                "name": "Test Project",
                "description": "A test project",
                "type": "software",
                "created": "2024-01-01T00:00:00.000Z"
            }
            """;

        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, json);
        var sut = CreateService(handler);

        var result = await sut.GetProjectAsync("PROJ");

        result.Should().NotBeNull();
        result!.Key.Should().Be("PROJ");
        result.Name.Should().Be("Test Project");
        result.Id.Should().Be("10001");
    }

    [Fact]
    public async Task GetSprintIssuesAsync_Returns_Empty_When_Issues_Array_Missing()
    {
        const string json = "{}";
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, json);
        var sut = CreateService(handler);

        var result = await sut.GetSprintIssuesAsync(42);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetProjectSprintsAsync_Returns_Empty_When_Values_Array_Is_Empty()
    {
        const string json = """{ "values": [] }""";
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, json);
        var sut = CreateService(handler);

        var result = await sut.GetProjectSprintsAsync("PROJ");

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSprintIssuesAsync_Parses_Multiple_Issues_Correctly()
    {
        const string json = """
            {
                "issues": [
                    {
                        "id": "1",
                        "key": "PROJ-1",
                        "fields": {
                            "summary": "Issue one",
                            "status": { "name": "In Progress" },
                            "issuetype": { "name": "Story" },
                            "priority": { "name": "High" },
                            "created": "2024-01-01T00:00:00.000Z",
                            "updated": "2024-01-02T00:00:00.000Z"
                        }
                    },
                    {
                        "id": "2",
                        "key": "PROJ-2",
                        "fields": {
                            "summary": "Issue two",
                            "status": { "name": "Done" },
                            "issuetype": { "name": "Bug" },
                            "priority": { "name": "Low" },
                            "created": "2024-01-03T00:00:00.000Z",
                            "updated": "2024-01-04T00:00:00.000Z"
                        }
                    }
                ]
            }
            """;

        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, json);
        var sut = CreateService(handler);

        var result = await sut.GetSprintIssuesAsync(10);

        result.Should().HaveCount(2);
        result[0].Key.Should().Be("PROJ-1");
        result[1].Key.Should().Be("PROJ-2");
    }

    // -------------------------------------------------------------------------
    // Pagination: empty next page token
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectSprintsAsync_Handles_Empty_Values_Array_As_Last_Page()
    {
        // Simulates a paginated API response where values is empty (end of results)
        const string json = """{ "values": [], "isLast": true, "startAt": 50, "maxResults": 50 }""";
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, json);
        var sut = CreateService(handler);

        var result = await sut.GetProjectSprintsAsync("PROJ");

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetSprintIssuesAsync_Returns_Empty_When_Issues_Array_Is_Empty()
    {
        const string json = """{ "issues": [], "total": 0, "startAt": 0, "maxResults": 100 }""";
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, json);
        var sut = CreateService(handler);

        var result = await sut.GetSprintIssuesAsync(5);

        result.Should().BeEmpty();
    }

    // -------------------------------------------------------------------------
    // Request timeout handling
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectAsync_Returns_Null_When_Request_Times_Out()
    {
        var handler = new TimeoutHttpMessageHandler();
        var sut = CreateService(handler);

        var result = await sut.GetProjectAsync("PROJ");

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetSprintIssuesAsync_Returns_Empty_When_Request_Times_Out()
    {
        var handler = new TimeoutHttpMessageHandler();
        var sut = CreateService(handler);

        var result = await sut.GetSprintIssuesAsync(1);

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task VerifyConnectionAsync_Returns_False_When_Request_Times_Out()
    {
        var handler = new TimeoutHttpMessageHandler();
        var sut = CreateService(handler);

        var result = await sut.VerifyConnectionAsync();

        result.Should().BeFalse();
    }

    // -------------------------------------------------------------------------
    // Burndown snapshot derivation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetBurndownDataAsync_Reports_Zero_Points_When_Sprint_Has_No_Estimates()
    {
        const string body = """
        {"issues":[
          {"key":"P-1","id":"1","fields":{"summary":"a","status":{"name":"Done"},"customfield_10016":null}},
          {"key":"P-2","id":"2","fields":{"summary":"b","status":{"name":"To Do"},"customfield_10016":null}}
        ]}
        """;
        var sut = CreateService(new FakeHttpMessageHandler(HttpStatusCode.OK, body));

        var result = await sut.GetBurndownDataAsync(1);

        var snapshot = result.Should().ContainSingle().Subject;
        snapshot.TotalStoryPoints.Should().Be(0);
        snapshot.CompletedStoryPoints.Should().Be(0);
        snapshot.RemainingStoryPoints.Should().Be(0);
        snapshot.TotalIssueCount.Should().Be(2);
        snapshot.CompletedIssueCount.Should().Be(1);
        snapshot.RemainingIssueCount.Should().Be(1);
        var validate = () => snapshot.Validate();
        validate.Should().NotThrow();
    }

    [Fact]
    public async Task GetBurndownDataAsync_Counts_Resolved_Issues_As_Completed()
    {
        const string body = """
        {"issues":[
          {"key":"P-1","id":"1","fields":{"summary":"a","status":{"name":"Resolved"},"customfield_10016":"3"}},
          {"key":"P-2","id":"2","fields":{"summary":"b","status":{"name":"To Do"},"customfield_10016":"2"}}
        ]}
        """;
        var sut = CreateService(new FakeHttpMessageHandler(HttpStatusCode.OK, body));

        var result = await sut.GetBurndownDataAsync(1);

        var snapshot = result.Should().ContainSingle().Subject;
        snapshot.TotalStoryPoints.Should().Be(5);
        snapshot.CompletedStoryPoints.Should().Be(3);
        snapshot.RemainingStoryPoints.Should().Be(2);
        snapshot.CompletedIssueCount.Should().Be(1);
        snapshot.RemainingIssueCount.Should().Be(1);
    }

    // -------------------------------------------------------------------------
    // Authentication header format validation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectAsync_Sends_Bearer_Authorization_Header()
    {
        const string expectedToken = "my-api-token-abc123";
        HttpRequestMessage? capturedRequest = null;

        var handler = new CapturingHttpMessageHandler(req =>
        {
            capturedRequest = req;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        });

        var sut = CreateService(handler, apiToken: expectedToken);
        await sut.GetProjectAsync("PROJ");

        capturedRequest.Should().NotBeNull();
        capturedRequest!.Headers.Authorization.Should().NotBeNull();
        capturedRequest.Headers.Authorization!.Scheme.Should().Be("Bearer");
        capturedRequest.Headers.Authorization.Parameter.Should().Be(expectedToken);
    }

    [Fact]
    public async Task VerifyConnectionAsync_Sends_Accept_Json_Header()
    {
        HttpRequestMessage? capturedRequest = null;

        var handler = new CapturingHttpMessageHandler(req =>
        {
            capturedRequest = req;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}", Encoding.UTF8, "application/json") };
        });

        var sut = CreateService(handler);
        await sut.VerifyConnectionAsync();

        capturedRequest.Should().NotBeNull();
        var acceptHeader = capturedRequest!.Headers.Accept.ToString();
        acceptHeader.Should().Contain("application/json");
    }

    // -------------------------------------------------------------------------
    // Malformed JSON deserialization
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectAsync_Returns_Null_On_Malformed_Json_Response()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, "{ invalid json !!!");
        var sut = CreateService(handler);

        var result = await sut.GetProjectAsync("PROJ");

        result.Should().BeNull();
    }

    [Fact]
    public async Task GetSprintIssuesAsync_Returns_Empty_On_Malformed_Json_Response()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, "{ broken :");
        var sut = CreateService(handler);

        var result = await sut.GetSprintIssuesAsync(1);

        result.Should().BeEmpty();
    }

    // -------------------------------------------------------------------------
    // Input validation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectAsync_Throws_On_Null_ProjectKey()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK);
        var sut = CreateService(handler);

        await sut.Invoking(s => s.GetProjectAsync(null!))
            .Should().ThrowAsync<ArgumentNullException>();
    }

    [Fact]
    public async Task GetProjectAsync_Throws_On_Empty_ProjectKey()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK);
        var sut = CreateService(handler);

        await sut.Invoking(s => s.GetProjectAsync(string.Empty))
            .Should().ThrowAsync<ArgumentException>();
    }

    [Fact]
    public async Task GetSprintIssuesAsync_Throws_On_Zero_SprintId()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK);
        var sut = CreateService(handler);

        await sut.Invoking(s => s.GetSprintIssuesAsync(0))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    [Fact]
    public async Task GetSprintAsync_Throws_On_Negative_SprintId()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK);
        var sut = CreateService(handler);

        await sut.Invoking(s => s.GetSprintAsync(-1))
            .Should().ThrowAsync<ArgumentOutOfRangeException>();
    }

    // -------------------------------------------------------------------------
    // Pagination tests for GetProjectIssuesAsync
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectIssuesAsync_Paginates_Through_All_Pages()
    {
        // 250 issues over 3 pages: 100 + 100 + 50
        var callCount = 0;
        var handler = new CapturingHttpMessageHandler(req =>
        {
            callCount++;
            var startAt = GetQueryParam(req.RequestUri!, "startAt");
            var page = startAt / 100;
            var issues = new List<object>();
            var count = page == 2 ? 50 : 100;
            for (int i = 0; i < count; i++)
            {
                var issueNum = page * 100 + i + 1;
                issues.Add(new
                {
                    id = issueNum.ToString(),
                    key = $"PROJ-{issueNum}",
                    fields = new
                    {
                        summary = $"Issue {issueNum}",
                        status = new { name = "Done" },
                        issuetype = new { name = "Story" },
                        priority = new { name = "Medium" },
                        created = "2024-01-01T00:00:00.000Z",
                        updated = "2024-01-02T00:00:00.000Z"
                    }
                });
            }
            var json = JsonSerializer.Serialize(new { total = 250, startAt, maxResults = 100, issues });
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        });

        var sut = CreateService(handler);
        var result = await sut.GetProjectIssuesAsync("PROJ");

        result.Should().HaveCount(250);
        callCount.Should().Be(3);
        result[0].Key.Should().Be("PROJ-1");
        result[249].Key.Should().Be("PROJ-250");
    }

    [Fact]
    public async Task GetProjectIssuesAsync_Stops_On_Empty_Page()
    {
        // First page has 100 issues, second page is empty
        var callCount = 0;
        var handler = new CapturingHttpMessageHandler(req =>
        {
            callCount++;
            var startAt = GetQueryParam(req.RequestUri!, "startAt");
            if (startAt == 0)
            {
                var issues = new List<object>();
                for (int i = 1; i <= 100; i++)
                {
                    issues.Add(new
                    {
                        id = i.ToString(),
                        key = $"PROJ-{i}",
                        fields = new
                        {
                            summary = $"Issue {i}",
                            status = new { name = "Done" },
                            issuetype = new { name = "Story" },
                            priority = new { name = "Medium" },
                            created = "2024-01-01T00:00:00.000Z",
                            updated = "2024-01-02T00:00:00.000Z"
                        }
                    });
                }
                var json = JsonSerializer.Serialize(new { total = 100, startAt = 0, maxResults = 100, issues });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
            else
            {
                // Empty second page
                var json = JsonSerializer.Serialize(new { total = 100, startAt = 100, maxResults = 100, issues = new List<object>() });
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
            }
        });

        var sut = CreateService(handler);
        var result = await sut.GetProjectIssuesAsync("PROJ");

        result.Should().HaveCount(100);
        callCount.Should().Be(2);
    }

    [Fact]
    public async Task GetProjectIssuesAsync_Returns_Empty_On_Http_Failure()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.InternalServerError);
        var sut = CreateService(handler);

        var result = await sut.GetProjectIssuesAsync("PROJ");

        result.Should().BeEmpty();
    }

    [Fact]
    public async Task GetProjectIssuesAsync_Returns_Empty_On_Malformed_Json()
    {
        var handler = new FakeHttpMessageHandler(HttpStatusCode.OK, "{ broken :");
        var sut = CreateService(handler);

        var result = await sut.GetProjectIssuesAsync("PROJ");

        result.Should().BeEmpty();
    }

    // -------------------------------------------------------------------------
    // Streaming tests against a server that caps page size below the request
    // -------------------------------------------------------------------------

    [Fact]
    public async Task StreamIssuesByJqlAsync_Yields_All_Issues_When_Server_Caps_Pages()
    {
        const int total = 120;
        const int serverCap = 50;
        var requestedStarts = new List<int>();
        var handler = new CapturingHttpMessageHandler(req =>
        {
            var startAt = GetQueryParam(req.RequestUri!, "startAt");
            requestedStarts.Add(startAt);
            return BuildSearchPage(total, startAt, Math.Min(serverCap, total - startAt));
        });

        var sut = CreateService(handler);
        var keys = new List<string>();
        await foreach (var issue in sut.StreamIssuesByJqlAsync("project = PROJ", pageSize: 100))
        {
            keys.Add(issue.Key);
        }

        keys.Should().HaveCount(total);
        keys.Should().OnlyHaveUniqueItems();
        keys.Should().Equal(Enumerable.Range(1, total).Select(n => $"PROJ-{n}"));
        requestedStarts.Should().Equal(0, 50, 100);
    }

    [Fact]
    public async Task StreamProjectIssuesAsync_Yields_All_Issues_When_Server_Caps_Pages()
    {
        const int total = 120;
        const int serverCap = 50;
        var jqls = new List<string>();
        var handler = new CapturingHttpMessageHandler(req =>
        {
            var startAt = GetQueryParam(req.RequestUri!, "startAt");
            jqls.Add(System.Web.HttpUtility.ParseQueryString(req.RequestUri!.Query)["jql"] ?? string.Empty);
            return BuildSearchPage(total, startAt, Math.Min(serverCap, total - startAt));
        });

        var sut = CreateService(handler);
        var count = 0;
        await foreach (var _ in sut.StreamProjectIssuesAsync("PROJ", pageSize: 100))
        {
            count++;
        }

        count.Should().Be(total);
        jqls.Should().HaveCount(3);
        jqls.Should().OnlyContain(jql => jql.StartsWith("project = \"PROJ\"", StringComparison.Ordinal));
    }

    /// <summary>Builds a JSON search response page with issues numbered startAt+1 .. startAt+count.</summary>
    private static HttpResponseMessage BuildSearchPage(int total, int startAt, int count)
    {
        var issues = Enumerable.Range(startAt + 1, count).Select(n => new
        {
            id = n.ToString(),
            key = $"PROJ-{n}",
            fields = new
            {
                summary = $"Issue {n}",
                status = new { name = "Done" },
                issuetype = new { name = "Story" },
                priority = new { name = "Medium" },
                created = "2024-01-01T00:00:00.000Z",
                updated = "2024-01-02T00:00:00.000Z"
            }
        });
        var json = JsonSerializer.Serialize(new { total, startAt, maxResults = count, issues });
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    private static int GetQueryParam(Uri uri, string paramName)
    {
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        var value = query[paramName];
        return int.TryParse(value, out var result) ? result : 0;
    }

    // -------------------------------------------------------------------------
    // Project key injection tests
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("X OR project is not EMPTY", "\"X OR project is not EMPTY\"")]
    [InlineData("AND", "\"AND\"")]
    [InlineData("PROJ\"OR 1=1", "\"PROJ\\\"OR 1=1\"")]
    [InlineData("PROJ\\", "\"PROJ\\\\\"")]
    public async Task GetProjectIssuesAsync_Quotes_Project_Key_In_Jql(string projectKey, string expectedLiteral)
    {
        string? jql = null;
        var handler = new CapturingHttpMessageHandler(req =>
        {
            jql = System.Web.HttpUtility.ParseQueryString(req.RequestUri!.Query)["jql"];
            return BuildSearchPage(0, 0, 0);
        });
        var sut = CreateService(handler);

        await sut.GetProjectIssuesAsync(projectKey);

        jql.Should().Be($"project = {expectedLiteral} ORDER BY created DESC");
    }

    [Theory]
    [InlineData("X OR project is not EMPTY", "\"X OR project is not EMPTY\"")]
    [InlineData("PROJ\"OR 1=1", "\"PROJ\\\"OR 1=1\"")]
    public async Task StreamProjectIssuesAsync_Quotes_Project_Key_In_Jql(string projectKey, string expectedLiteral)
    {
        string? jql = null;
        var handler = new CapturingHttpMessageHandler(req =>
        {
            jql = System.Web.HttpUtility.ParseQueryString(req.RequestUri!.Query)["jql"];
            return BuildSearchPage(0, 0, 0);
        });
        var sut = CreateService(handler);

        await foreach (var _ in sut.StreamProjectIssuesAsync(projectKey)) { }

        jql.Should().Be($"project = {expectedLiteral} ORDER BY created DESC");
    }

    [Fact]
    public async Task GetProjectAsync_Escapes_Project_Key_In_Path()
    {
        string? requested = null;
        var handler = new CapturingHttpMessageHandler(req =>
        {
            requested = req.RequestUri!.AbsoluteUri;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var sut = CreateService(handler);

        var result = await sut.GetProjectAsync("A/B?x");

        result.Should().BeNull();
        requested.Should().Contain("/rest/api/3/projects/A%2FB%3Fx");
    }

    [Fact]
    public async Task GetProjectSprintsAsync_Escapes_Project_Key_In_Path()
    {
        string? requested = null;
        var handler = new CapturingHttpMessageHandler(req =>
        {
            requested = req.RequestUri!.AbsoluteUri;
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });
        var sut = CreateService(handler);

        var result = await sut.GetProjectSprintsAsync("A/B?x");

        result.Should().BeEmpty();
        requested.Should().Contain("/rest/api/3/projects/A%2FB%3Fx/sprints");
    }

    // -------------------------------------------------------------------------
    // SearchByJqlAsync request building and argument validation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task SearchByJqlAsync_Escapes_Jql_And_Sends_MaxResults_And_StartAt()
    {
        const string jql = "project = \"PROJ\" AND summary ~ \"Café 日本\" AND labels != \"a b\"";
        Uri? requested = null;
        var handler = new CapturingHttpMessageHandler(req =>
        {
            requested = req.RequestUri;
            return BuildJsonResponse(new { total = 0, startAt = 10, maxResults = 25, issues = Array.Empty<object>() });
        });
        var sut = CreateService(handler);

        await sut.SearchByJqlAsync(jql, maxResults: 25, startAt: 10);

        requested.Should().NotBeNull();
        requested!.Query.Should().Contain($"jql={Uri.EscapeDataString(jql)}&maxResults=25&startAt=10");
        System.Web.HttpUtility.ParseQueryString(requested.Query)["jql"].Should().Be(jql);
    }

    [Fact]
    public async Task SearchByJqlAsync_Sends_Default_MaxResults_And_StartAt_When_Omitted()
    {
        Uri? requested = null;
        var handler = new CapturingHttpMessageHandler(req =>
        {
            requested = req.RequestUri;
            return BuildJsonResponse(new { total = 0, startAt = 0, maxResults = 50, issues = Array.Empty<object>() });
        });
        var sut = CreateService(handler);

        await sut.SearchByJqlAsync("project = PROJ");

        requested.Should().NotBeNull();
        requested!.Query.Should().Contain("maxResults=50&startAt=0");
    }

    [Theory]
    [InlineData(0, 0, "maxResults")]
    [InlineData(-1, 0, "maxResults")]
    [InlineData(50, -1, "startAt")]
    public async Task SearchByJqlAsync_Throws_On_Invalid_Paging_Arguments_Without_Sending_Request(int maxResults, int startAt, string paramName)
    {
        var requestCount = 0;
        var handler = new CapturingHttpMessageHandler(_ =>
        {
            requestCount++;
            return BuildJsonResponse(new { total = 0, startAt = 0, maxResults = 0, issues = Array.Empty<object>() });
        });
        var sut = CreateService(handler);

        Func<Task> act = () => sut.SearchByJqlAsync("project = PROJ", maxResults, startAt);

        await act.Should().ThrowAsync<ArgumentOutOfRangeException>().WithParameterName(paramName);
        requestCount.Should().Be(0);
    }

    // -------------------------------------------------------------------------
    // GetProjectTeamAsync aggregation
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectTeamAsync_Groups_By_Assignee_Ordinally_And_Skips_Unassigned_And_Whitespace()
    {
        var handler = new CapturingHttpMessageHandler(_ => BuildJsonResponse(new
        {
            total = 6,
            startAt = 0,
            maxResults = 6,
            issues = new object[]
            {
                IssueJson("PROJ-1", assignee: "bob"),
                IssueJson("PROJ-2", assignee: "Alice"),
                IssueJson("PROJ-3", assignee: "alice"),
                IssueJson("PROJ-4", assignee: "bob"),
                IssueJson("PROJ-5"),
                IssueJson("PROJ-6", assignee: "   ")
            }
        }));
        var sut = CreateService(handler);

        var team = await sut.GetProjectTeamAsync("PROJ");

        team.Select(d => d.DisplayName).Should().Equal("Alice", "alice", "bob");
        team.Select(d => d.Key).Should().Equal("Alice", "alice", "bob");
        team.Single(d => d.Key == "bob").AssignedIssues.Select(i => i.Key).Should().Equal("PROJ-1", "PROJ-4");
        team.Single(d => d.Key == "Alice").AssignedIssues.Select(i => i.Key).Should().Equal("PROJ-2");
        team.Single(d => d.Key == "alice").AssignedIssues.Select(i => i.Key).Should().Equal("PROJ-3");
    }

    [Fact]
    public async Task GetProjectTeamAsync_Orders_Developers_By_DisplayName_Ordinally()
    {
        var handler = new CapturingHttpMessageHandler(_ => BuildJsonResponse(new
        {
            total = 4,
            startAt = 0,
            maxResults = 4,
            issues = new object[]
            {
                IssueJson("PROJ-1", assignee: "bob"),
                IssueJson("PROJ-2", assignee: "Zoe"),
                IssueJson("PROJ-3", assignee: "Alice"),
                IssueJson("PROJ-4", assignee: "alice")
            }
        }));
        var sut = CreateService(handler);

        var team = await sut.GetProjectTeamAsync("PROJ");

        team.Select(d => d.DisplayName).Should().Equal("Alice", "Zoe", "alice", "bob");
    }

    // -------------------------------------------------------------------------
    // Story point parsing (culture-independent)
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("3.5", 4)]
    [InlineData("2.5", 3)]
    [InlineData("0.4", 0)]
    public async Task SearchByJqlAsync_Parses_Decimal_StoryPoints_Under_German_Culture(string storyPoints, int expected)
    {
        var previousCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        try
        {
            var handler = new CapturingHttpMessageHandler(_ => BuildJsonResponse(new
            {
                total = 1,
                startAt = 0,
                maxResults = 1,
                issues = new object[] { IssueJson("PROJ-1", storyPoints: storyPoints) }
            }));
            var sut = CreateService(handler);

            var result = await sut.SearchByJqlAsync("project = PROJ");

            result.Issues.Should().ContainSingle().Which.StoryPoints.Should().Be(expected);
        }
        finally
        {
            CultureInfo.CurrentCulture = previousCulture;
        }
    }

    // -------------------------------------------------------------------------
    // Cancellation must propagate, not be swallowed by the catch filters
    // -------------------------------------------------------------------------

    [Fact]
    public async Task GetProjectAsync_Propagates_OperationCanceledException_When_Token_Is_Cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var sut = CreateService(new CancellationAwareHttpMessageHandler());

        Func<Task> act = () => sut.GetProjectAsync("PROJ", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task SearchByJqlAsync_Propagates_OperationCanceledException_When_Token_Is_Cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var sut = CreateService(new CancellationAwareHttpMessageHandler());

        Func<Task> act = () => sut.SearchByJqlAsync("project = PROJ", cancellationToken: cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task GetProjectTeamAsync_Propagates_OperationCanceledException_When_Token_Is_Cancelled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var sut = CreateService(new CancellationAwareHttpMessageHandler());

        Func<Task> act = () => sut.GetProjectTeamAsync("PROJ", cts.Token);

        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    /// <summary>Builds a 200 OK response with the given object serialized as JSON.</summary>
    private static HttpResponseMessage BuildJsonResponse(object body)
    {
        var json = JsonSerializer.Serialize(body);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    /// <summary>
    /// Builds a minimal issue payload. A null <paramref name="assignee"/> omits the assignee field entirely.
    /// </summary>
    private static object IssueJson(string key, string? assignee = null, string? storyPoints = null)
    {
        var fields = new Dictionary<string, object?>
        {
            ["summary"] = $"Issue {key}",
            ["status"] = new { name = "Done" },
            ["issuetype"] = new { name = "Story" },
            ["priority"] = new { name = "Medium" },
            ["created"] = "2024-01-01T00:00:00.000Z",
            ["updated"] = "2024-01-02T00:00:00.000Z"
        };

        if (assignee != null)
        {
            fields["assignee"] = new { displayName = assignee };
        }

        if (storyPoints != null)
        {
            fields["customfield_10016"] = storyPoints;
        }

        return new { id = key, key, fields };
    }
}

// =============================================================================
// Test helpers
// =============================================================================

/// <summary>Returns a fixed HTTP response for every request.</summary>
internal sealed class FakeHttpMessageHandler : HttpMessageHandler
{
    private readonly HttpStatusCode _statusCode;
    private readonly string _body;

    public FakeHttpMessageHandler(HttpStatusCode statusCode, string body = "")
    {
        this._statusCode = statusCode;
        this._body = body;
    }

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = new HttpResponseMessage(this._statusCode)
        {
            Content = new StringContent(this._body, Encoding.UTF8, "application/json")
        };
        return Task.FromResult(response);
    }
}

/// <summary>Simulates a network timeout by throwing TaskCanceledException.</summary>
internal sealed class TimeoutHttpMessageHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
        => throw new TaskCanceledException("Request timed out");
}

/// <summary>Captures the outgoing request and delegates response creation to a factory.</summary>
internal sealed class CapturingHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _responseFactory;

    public CapturingHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
        => this._responseFactory = responseFactory;

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(this._responseFactory(request));
}

/// <summary>Honours the request's cancellation token by throwing before any response is produced.</summary>
internal sealed class CancellationAwareHttpMessageHandler : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json")
        });
    }
}
