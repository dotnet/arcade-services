// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using AwesomeAssertions;
using Microsoft.DotNet.Internal.Credentials;
using Microsoft.DotNet.DarcLib.Helpers;
using Microsoft.DotNet.DarcLib.Models;
using Microsoft.DotNet.Internal.Testing.Utility;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Moq;
using NUnit.Framework;
using Octokit;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;

namespace Microsoft.DotNet.DarcLib.Tests;

#region Fakes
public class SimpleCacheEntry : ICacheEntry
{
    public SimpleCacheEntry(object key)
    {
        Key = key;
    }

    public object Key { get; }

    public object Value { get; set; }
    public DateTimeOffset? AbsoluteExpiration { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public TimeSpan? AbsoluteExpirationRelativeToNow { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public TimeSpan? SlidingExpiration { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }

    public IList<IChangeToken> ExpirationTokens => throw new NotImplementedException();

    public IList<PostEvictionCallbackRegistration> PostEvictionCallbacks => throw new NotImplementedException();

    public CacheItemPriority Priority { get => throw new NotImplementedException(); set => throw new NotImplementedException(); }
    public long? Size { get; set; }

    public void Dispose() { }
}

public class SimpleCache : IMemoryCache
{
    public int CacheHits { get; set; }
    public int CacheMisses { get; set; }
    public ConcurrentDictionary<object, ICacheEntry> cache = new();

    public ICacheEntry CreateEntry(object key)
    {
        var newEntry = new SimpleCacheEntry(key);
        return cache.AddOrUpdate(key, new SimpleCacheEntry(key), (existingKey, existingValue) => newEntry);
    }

    public void Dispose()
    {
    }

    public void Remove(object key)
    {
        cache.Remove(key, out _);
    }

    public bool TryGetValue(object key, out object value)
    {
        if (cache.TryGetValue(key, out ICacheEntry existingEntry))
        {
            // GitHubClient should be setting the size of the 
            // entries (they should be non-zero).
            (existingEntry.Size > 0).Should().BeTrue();
            CacheHits++;
            value = existingEntry.Value;
            return true;
        }
        else
        {
            CacheMisses++;
            value = null;
            return false;
        }
    }
}

public class AbuseRateLimitFakeResponse : IResponse
{
    private readonly int? _retryAfter;

    public AbuseRateLimitFakeResponse() { }

    public AbuseRateLimitFakeResponse(int retryAfter)
    {
        _retryAfter = retryAfter;
    }

    public object Body 
    { 
        get
        {   
            return "{\"message\": \"You have triggered an abuse detection mechanism and have been temporarily blocked from content creation. Please retry your request again later.\", \"documentation_url\": \"https://developer.github.com/v3/#abuse-rate-limits\"}";
        }
    }

    public IReadOnlyDictionary<string, string> Headers
    {
        get
        {
            var headers = new Dictionary<string, string>();
            if(_retryAfter.HasValue)
            {
                headers.Add("Retry-After", _retryAfter.Value.ToString());
            }
            return headers;
        }
    }

    public ApiInfo ApiInfo => throw new NotImplementedException();

    public HttpStatusCode StatusCode => HttpStatusCode.Forbidden;

    public string ContentType => throw new NotImplementedException();
}
#endregion

#region GitHubClient with set-able IGitHubClient 
/// <summary>
/// Lacking any DI, this class lets us put a Mock IGitHubClient into something that is effectively the same,
/// other than providing the ability to stick any IGitHubClient in as desired.
/// </summary>
internal class TestGitHubClient : GitHubClient
{
    private IGitHubClient _client;
    public void SetGitHubClientObject(IGitHubClient value)
    {
        _client = value;
    }

    public override IGitHubClient GetClient(string owner, string repo) => _client;
    public override IGitHubClient GetClient(string repoUri) => _client;

    public TestGitHubClient(string gitExecutable, string accessToken, ILogger logger, string temporaryRepositoryPath, IMemoryCache cache)
        : base(new ResolvedTokenProvider(accessToken), new ProcessManager(logger, gitExecutable), logger, temporaryRepositoryPath, cache)
    {
    }
}
#endregion

[TestFixture]
public class GitHubClientTests
{
    #region Setup / Teardown

    // When adding more tests, new OctoKit mocks go here and get set up either per-fact or in 
    // GitHubClientTests_SetUp(), depending on whether they are used in multiple places.
    protected Mock<IGitHubClient> OctoKitGithubClient;
    protected Mock<IRepositoriesClient> OctoKitRepositoriesClient;
    protected Mock<IPullRequestsClient> OctoKitPullRequestsClient;
    protected Mock<IPullRequestReviewsClient> OctoKitPullRequestReviewsClient;
    protected Mock<IGitDatabaseClient> OctoKitGitDatabaseClient;
    protected Mock<IBlobsClient> OctoKitGitBlobsClient;
    protected Mock<IRepositoryCommitsClient> OctoKitRepositoryCommitsClient;
    private TestGitHubClient _gitHubClientForTest;

    [SetUp]
    public void GitHubClientTests_SetUp()
    {
        OctoKitPullRequestReviewsClient = new Mock<IPullRequestReviewsClient>();

        OctoKitPullRequestsClient = new Mock<IPullRequestsClient>();
        OctoKitPullRequestsClient.SetupGet(x => x.Review).Returns(OctoKitPullRequestReviewsClient.Object);

        OctoKitRepositoryCommitsClient = new Mock<IRepositoryCommitsClient>();

        OctoKitRepositoriesClient = new Mock<IRepositoriesClient>();
        OctoKitRepositoriesClient.SetupGet(x => x.PullRequest).Returns(OctoKitPullRequestsClient.Object);
        OctoKitRepositoriesClient.SetupGet(x => x.Commit).Returns(OctoKitRepositoryCommitsClient.Object);

        OctoKitGitBlobsClient = new Mock<IBlobsClient>();

        OctoKitGitDatabaseClient = new Mock<IGitDatabaseClient>();
        OctoKitGitDatabaseClient.Setup(m => m.Blob).Returns(OctoKitGitBlobsClient.Object);

        OctoKitGithubClient = new Mock<IGitHubClient>();
        OctoKitGithubClient.SetupGet(x => x.Repository).Returns(OctoKitRepositoriesClient.Object);
        OctoKitGithubClient.Setup(m => m.Git).Returns(OctoKitGitDatabaseClient.Object);

        var nUnitLogger = new NUnitLogger();
        _gitHubClientForTest = new TestGitHubClient("git", "fake-token", nUnitLogger, "fake-path", null);
        _gitHubClientForTest.SetGitHubClientObject(OctoKitGithubClient.Object);
    }
    #endregion

    [TestCase(true)]
    [TestCase(false)]
    public async Task TreeItemCacheTest(bool enableCache)
    {
        SimpleCache cache = enableCache ? new SimpleCache() : null;
        var client = new Mock<GitHubClient>(null, null, NullLogger.Instance, null, cache);

        List<(string, string, TreeItem)> treeItemsToGet =
        [
            ("a", "b", new TreeItem("path", "mode", TreeType.Blob, 10, "1", "https://url")),
            ("a", "b", new TreeItem("path", "mode", TreeType.Blob, 10, "2", "https://url")),
            ("a", "b", new TreeItem("path", "mode", TreeType.Blob, 10, "3", "https://url")),
            ("a", "b", new TreeItem("path", "mode", TreeType.Blob, 10, "4", "https://url")),
            ("dotnet", "corefx", new TreeItem("path", "mode", TreeType.Blob, 10, "11", "https://url")),
            ("dotnet", "corefx", new TreeItem("path", "mode", TreeType.Blob, 10, "12", "https://url")),
        ];

        // Mock up the github client
        var octoKitClientMock = new Mock<IGitHubClient>();
        var octoKitGitMock = new Mock<IGitDatabaseClient>();
        var octoKitBlobClientMock = new Mock<IBlobsClient>();
        var blob = new Blob("foo", "content", EncodingType.Utf8, "somesha", 10);

        foreach (var treeItem in treeItemsToGet)
        {
            octoKitBlobClientMock.Setup(m => m.Get(treeItem.Item1, treeItem.Item2, treeItem.Item3.Sha)).ReturnsAsync(blob);
        }

        octoKitGitMock.Setup(m => m.Blob).Returns(octoKitBlobClientMock.Object);
        octoKitClientMock.Setup(m => m.Git).Returns(octoKitGitMock.Object);
        client.Setup(m => m.GetClient(It.IsAny<string>())).Returns(octoKitClientMock.Object);
        client.Setup(m => m.GetClient(It.IsAny<string>(), It.IsAny<string>())).Returns(octoKitClientMock.Object);

        // Request all but the last tree item in the list, then request the full set, then again.
        // For the cache scenario, we should have no cache hits on first pass, n-1 on the second, and N on the last
        // For the no-cache scenario, we simply not crash.

        for (int i = 0; i < treeItemsToGet.Count - 1; i++)
        {
            await client.Object.GetGitTreeItem("path", treeItemsToGet[i].Item3, treeItemsToGet[i].Item1, treeItemsToGet[i].Item2);
        }

        int expectedCacheHits = 0;
        int expectedCacheMisses = treeItemsToGet.Count - 1;
        if (enableCache)
        {
            cache.CacheMisses.Should().Be(expectedCacheMisses);
            cache.CacheHits.Should().Be(expectedCacheHits);
        }

        // Request full set
        for (int i = 0; i < treeItemsToGet.Count; i++)
        {
            await client.Object.GetGitTreeItem("path", treeItemsToGet[i].Item3, treeItemsToGet[i].Item1, treeItemsToGet[i].Item2);
        }

        if (enableCache)
        {
            expectedCacheMisses++;
            expectedCacheHits += (treeItemsToGet.Count - 1);
            cache.CacheMisses.Should().Be(treeItemsToGet.Count);
            cache.CacheHits.Should().Be(treeItemsToGet.Count - 1);
        }

        // Request full set
        for (int i = 0; i < treeItemsToGet.Count; i++)
        {
            await client.Object.GetGitTreeItem("path", treeItemsToGet[i].Item3, treeItemsToGet[i].Item1, treeItemsToGet[i].Item2);
        }

        if (enableCache)
        {
            expectedCacheHits += treeItemsToGet.Count;
            cache.CacheMisses.Should().Be(expectedCacheMisses);
            cache.CacheHits.Should().Be(expectedCacheHits);
        }

        // Request an item with the same SHA but different path
        var renamedTreeItem = treeItemsToGet[0];
        var renamedTreeItemBlob = renamedTreeItem.Item3;
        renamedTreeItem.Item3 = new TreeItem("anotherPath",
            renamedTreeItemBlob.Mode,
            TreeType.Blob,
            renamedTreeItemBlob.Size,
            renamedTreeItemBlob.Sha,
            renamedTreeItemBlob.Url);

        await client.Object.GetGitTreeItem("anotherPath", renamedTreeItem.Item3, renamedTreeItem.Item1, renamedTreeItem.Item2);

        if (enableCache)
        {
            // First time the new item should not be in the cache
            expectedCacheMisses++;
            cache.CacheMisses.Should().Be(expectedCacheMisses);
            cache.CacheHits.Should().Be(expectedCacheHits);
            // Get it again, this time it should be in the cache
            expectedCacheHits++;
            await client.Object.GetGitTreeItem("anotherPath", renamedTreeItem.Item3, renamedTreeItem.Item1, renamedTreeItem.Item2);
            cache.CacheHits.Should().Be(expectedCacheHits);
        }
    }

    [Test]
    public async Task GetGitTreeItemAbuseExceptionRetryTest()
    {
        var client = new Mock<GitHubClient>(null, null, NullLogger.Instance, null, new SimpleCache());

        var blob = new Blob("foo", "fakeContent", EncodingType.Utf8, "somesha", 10);
        var treeItem = new TreeItem("fakePath", "fakeMode", TreeType.Blob, 10, "1", "https://url");
        string path = "fakePath";
        string owner = "fakeOwner";
        string repo = "fakeRepo";
        var abuseException = new AbuseException(new AbuseRateLimitFakeResponse());

        OctoKitGitBlobsClient.SetupSequence(m => m.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(abuseException)
            .ReturnsAsync(blob);
        client.Setup(m => m.GetClient(It.IsAny<string>())).Returns(OctoKitGithubClient.Object);
        client.Setup(m => m.GetClient(It.IsAny<string>(), It.IsAny<string>())).Returns(OctoKitGithubClient.Object);

        var resultGitFile = await client.Object.GetGitTreeItem(path, treeItem, owner, repo);
        resultGitFile.FilePath.Should().Be(path + "/" + treeItem.Path);
        resultGitFile.Content.TrimEnd().Should().Be(blob.Content);
        resultGitFile.Mode.Should().Be(treeItem.Mode);

        OctoKitGitBlobsClient.Verify(m => m.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(2));
    }

    [Test]
    public async Task GetGitTreeItemAbuseExceptionRetryWithRateLimitTest()
    {
        var client = new Mock<GitHubClient>(null, null, NullLogger.Instance, null, new SimpleCache());

        var blob = new Blob("foo", "fakeContent", EncodingType.Utf8, "somesha", 10);
        var treeItem = new TreeItem("fakePath", "fakeMode", TreeType.Blob, 10, "1", "https://url");
        string path = "fakePath";
        string owner = "fakeOwner";
        string repo = "fakeRepo";
        var abuseException = new AbuseException(new AbuseRateLimitFakeResponse(5));

        OctoKitGitBlobsClient.SetupSequence(m => m.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(abuseException)
            .ReturnsAsync(blob);
        client.Setup(m => m.GetClient(It.IsAny<string>())).Returns(OctoKitGithubClient.Object);
        client.Setup(m => m.GetClient(It.IsAny<string>(), It.IsAny<string>())).Returns(OctoKitGithubClient.Object);

        var resultGitFile = await client.Object.GetGitTreeItem(path, treeItem, owner, repo);
        resultGitFile.FilePath.Should().Be(path + "/" + treeItem.Path);
        resultGitFile.Content.TrimEnd().Should().Be(blob.Content);
        resultGitFile.Mode.Should().Be(treeItem.Mode);

        OctoKitGitBlobsClient.Verify(m => m.Get(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()), Times.Exactly(2));
    }

    [Test]
    public async Task GetCommitAsyncRetriesOnTransientFailureAndSucceeds()
    {
        string owner = "dotnet";
        string repo = "roslyn";
        string sha = "1d4c0ff6b7d7d0b42ab174386c4545679d416fe8";
        var repository = new Repository(1234);
        var innerCommit = new Octokit.Commit(
            null, null, null, null, sha, null, null, "test message", null, null, null, new List<GitReference>(), 0, null);
        var commit = new GitHubCommit(
            null, null, null, null, sha, null, null, null, null,
            innerCommit, null, null, null, null, null);
        var gatewayTimeoutException = new ApiException("Gateway Timeout", HttpStatusCode.GatewayTimeout);

        OctoKitRepositoriesClient.Setup(m => m.Get(owner, repo)).ReturnsAsync(repository);
        OctoKitRepositoryCommitsClient.SetupSequence(m => m.Get(repository.Id, sha))
            .ThrowsAsync(gatewayTimeoutException)
            .ReturnsAsync(commit);

        var result = await _gitHubClientForTest.GetCommitAsync($"https://github.com/{owner}/{repo}", sha);

        result.Should().NotBeNull();
        result.Sha.Should().Be(sha);
        OctoKitRepositoryCommitsClient.Verify(m => m.Get(repository.Id, sha), Times.Exactly(2));
    }

    [Test]
    public async Task GetCommitAsyncReturnsNullWhenCommitDoesNotExist()
    {
        string owner = "dotnet";
        string repo = "roslyn";
        string sha = "1d4c0ff6b7d7d0b42ab174386c4545679d416fe8";
        var repository = new Repository(1234);
        var notFoundException = new NotFoundException("Not Found", HttpStatusCode.NotFound);

        OctoKitRepositoriesClient.Setup(m => m.Get(owner, repo)).ReturnsAsync(repository);
        OctoKitRepositoryCommitsClient.Setup(m => m.Get(repository.Id, sha)).ThrowsAsync(notFoundException);

        var result = await _gitHubClientForTest.GetCommitAsync($"https://github.com/{owner}/{repo}", sha);

        result.Should().BeNull();
        OctoKitRepositoryCommitsClient.Verify(m => m.Get(repository.Id, sha), Times.Once);
    }

    [TestCase("success", CheckState.Success)]
    [TestCase("skipped", CheckState.Success)]
    [TestCase("neutral", CheckState.Neutral)]
    [TestCase("failure", CheckState.Failure)]
    [TestCase("cancelled", CheckState.Failure)]
    [TestCase("timed_out", CheckState.Failure)]
    [TestCase("action_required", CheckState.Failure)]
    public async Task GetPullRequestChecksAsync_MapsCheckRunConclusionsAsync(string conclusion, CheckState expectedState)
    {
        // Arrange
        const string owner = "test";
        const string repo = "repo";
        const string sha = "abc123";
        var serializer = new Octokit.Internal.SimpleJsonSerializer();
        var commits = new List<PullRequestCommit> { serializer.Deserialize<PullRequestCommit>($"{{\"sha\":\"{sha}\"}}") };
        var combinedStatus = serializer.Deserialize<CombinedCommitStatus>("{\"statuses\":[]}");
        var checkRuns = serializer.Deserialize<CheckRunsResponse>(
            $"{{\"total_count\":1,\"check_runs\":[{{\"name\":\"check\",\"status\":\"completed\",\"conclusion\":\"{conclusion}\",\"external_id\":\"\"}}]}}");

        var statusClient = new Mock<ICommitStatusClient>();
        statusClient.Setup(m => m.GetCombined(owner, repo, sha)).ReturnsAsync(combinedStatus);
        OctoKitRepositoriesClient.SetupGet(x => x.Status).Returns(statusClient.Object);
        OctoKitPullRequestsClient.Setup(m => m.Commits(owner, repo, 1)).ReturnsAsync(commits);

        var checkRunsClient = new Mock<ICheckRunsClient>();
        checkRunsClient.Setup(m => m.GetAllForReference(owner, repo, sha)).ReturnsAsync(checkRuns);
        var checksClient = new Mock<IChecksClient>();
        checksClient.SetupGet(m => m.Run).Returns(checkRunsClient.Object);
        OctoKitGithubClient.SetupGet(x => x.Check).Returns(checksClient.Object);

        // Act
        IList<Check> checks = await _gitHubClientForTest.GetPullRequestChecksAsync($"https://api.github.com/repos/{owner}/{repo}/pulls/1");

        // Assert
        checks.Should().ContainSingle().Which.Status.Should().Be(expectedState);
    }

    [TestCase("https://api.github.com/repos/githubclienttests/getlatestreviews/pulls/123", 10, 10, false)] // Happy path: 10 approvals
    [TestCase("https://api.github.com/repos/githubclienttests/getlatestreviews/pulls/123", 10, 10, true)]  // Same as above but user comments 1 minute later
    [TestCase("https://api.github.com/repos/githubclienttests/getlatestreviews/pulls/123", 0, 0, false)]   // No reviews yet
    [TestCase("https://api.github.com/repos/githubclienttests/getlatestreviews/pulls/124", 0, 5, false)]   // Reviews exist, not for this one.
    public async Task GetReviewsForPullRequestOnePerUser(string pullRequestUrl, int expectedReviewCount, int fakeUserCount, bool usersCommentAfterApprove)
    {
        var pullRequestReviewData = GetApprovingPullRequestData("githubclienttests", "getlatestreviews", 123, fakeUserCount, usersCommentAfterApprove);
        var reviews = await GetLatestReviewsForPullRequestWrapperAsync(pullRequestReviewData, pullRequestUrl);
        reviews.Should().HaveCount(expectedReviewCount);
        reviews.Any(r => r.Status == ReviewState.ChangesRequested || r.Status == ReviewState.Rejected).Should().BeFalse();
    }

    [TestCase("https://api.github.com/repos/githubclienttests/getlatestreviews/pulls/123", 0, 10)]
    [TestCase("https://api.github.com/repos/githubclienttests/getlatestreviews/pulls/124", 0, 0)]
    public async Task GetReviewsForPullRequestCommentsOnly(string pullRequestUrl, int expectedReviewCount, int fakeUserCount)
    {
        var pullRequestReviewData = GetOnlyCommentsPullRequestData("githubclienttests", "getlatestreviews", 123, fakeUserCount);
        var reviews = await GetLatestReviewsForPullRequestWrapperAsync(pullRequestReviewData, pullRequestUrl);
        reviews.Should().HaveCount(expectedReviewCount);
    }

    [TestCase("https://api.github.com/repos/githubclienttests/getmixedreviews/pulls/456", 10, 10, false)] // Happy path: 10 approvals
    [TestCase("https://api.github.com/repos/githubclienttests/getmixedreviews/pulls/456", 10, 10, true)]  // Same as above but user comments 1 minute later
    [TestCase("https://api.github.com/repos/githubclienttests/getmixedreviews/pulls/456", 0, 0, false, false)]   // No reviews yet
    [TestCase("https://api.github.com/repos/githubclienttests/getmixedreviews/pulls/457", 0, 5, false, false)]   // Reviews exist, not for this one.
    public async Task GetReviewsForPullRequestMultiPerUser(string pullRequestUrl, int expectedReviewCount, int fakeUserCount, bool usersCommentAfterApprove, bool successExpected = true)
    {
        var pullRequestReviewData = GetMixedPullRequestData("githubclienttests", "getmixedreviews", 456, fakeUserCount, usersCommentAfterApprove);
        var reviews = await GetLatestReviewsForPullRequestWrapperAsync(pullRequestReviewData, pullRequestUrl);
        reviews.Should().HaveCount(expectedReviewCount);

        if (successExpected)
        {
            reviews.Any(r => r.Status == ReviewState.ChangesRequested || r.Status == ReviewState.Rejected).Should().BeFalse();
            reviews.Should().HaveCountGreaterThanOrEqualTo(1);
        }
        else if (reviews.Count > 0)
        {
            reviews.Any(r => r.Status == ReviewState.ChangesRequested || r.Status == ReviewState.Rejected).Should().BeTrue();
        }
    }

    private async Task<IList<Review>> GetLatestReviewsForPullRequestWrapperAsync(Dictionary<Tuple<string, string, int>, List<PullRequestReview>> data, string pullRequestUrl)
    {
        List<PullRequestReview> fakeReviews = [];

        // Use Moq to put the return value 
        OctoKitPullRequestReviewsClient.Setup(x => x.GetAll(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<int>()))
            .Callback((string x, string y, int z) =>
            {
                var theKey = new Tuple<string, string, int>(x, y, z);
                if (data.TryGetValue(theKey, out List<PullRequestReview> value))
                {
                    fakeReviews.AddRange(value);
                }

            })
            .ReturnsAsync(fakeReviews);

        return await _gitHubClientForTest.GetLatestPullRequestReviewsAsync(pullRequestUrl);
    }

    [Test]
    public async Task GetFileContentsAsyncReadsFileThroughOctokit()
    {
        // Arrange
        var contentsClient = new Mock<IRepositoryContentsClient>();
        OctoKitRepositoriesClient.SetupGet(x => x.Content).Returns(contentsClient.Object);
        string encoded = Convert.ToBase64String([0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes("<Dependencies />")]);
        contentsClient
            .Setup(x => x.GetAllContentsByRef("dotnet", "source-build-reference-packages", "eng/Version.Details.xml", "abc123"))
            .ReturnsAsync([CreateFileContent(encoded)]);

        // Act
        string contents = await _gitHubClientForTest.GetFileContentsAsync(
            "eng/Version.Details.xml", "https://github.com/dotnet/source-build-reference-packages", "abc123");

        // Assert
        contents.Should().Be("<Dependencies />");
    }

    [Test]
    public async Task GetFileContentsAsyncThrowsDependencyFileNotFoundWhenFileIsMissing()
    {
        // Arrange
        var contentsClient = new Mock<IRepositoryContentsClient>();
        OctoKitRepositoriesClient.SetupGet(x => x.Content).Returns(contentsClient.Object);
        contentsClient
            .Setup(x => x.GetAllContentsByRef(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(new NotFoundException("Not Found", HttpStatusCode.NotFound));

        // Act
        Func<Task> act = () => _gitHubClientForTest.GetFileContentsAsync(
            "eng/Version.Details.xml", "https://github.com/dotnet/arcade", "main");

        // Assert
        await act.Should().ThrowAsync<DependencyFileNotFoundException>();
    }

    [Test]
    public async Task CheckIfFileExistsAsyncReturnsNullWhenFileIsMissing()
    {
        // Arrange
        var contentsClient = new Mock<IRepositoryContentsClient>();
        OctoKitRepositoriesClient.SetupGet(x => x.Content).Returns(contentsClient.Object);
        contentsClient
            .Setup(x => x.GetAllContentsByRef(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>()))
            .ThrowsAsync(new NotFoundException("Not Found", HttpStatusCode.NotFound));

        // Act
        string sha = await _gitHubClientForTest.CheckIfFileExistsAsync("https://github.com/dotnet/arcade", "eng/missing.xml", "main");

        // Assert
        sha.Should().BeNull();
    }

    private static RepositoryContent CreateFileContent(string encodedContent) =>
        new("Version.Details.xml", "eng/Version.Details.xml", "filesha", encodedContent.Length, ContentType.File,
            null, null, null, null, "base64", encodedContent, null, null);

    #region Functions for creating fake review data

    private static Dictionary<Tuple<string, string, int>, List<PullRequestReview>> GetApprovingPullRequestData(string owner, string repoName, int requestId, int userCount, bool commentAfter)
    {
        var data = new Dictionary<Tuple<string, string, int>, List<PullRequestReview>>();
        var keyValue = new Tuple<string, string, int>(owner, repoName, requestId);
        data.Add(keyValue, []);
        DateTimeOffset baseOffset = DateTimeOffset.UtcNow;

        for (int i = 0; i < userCount; i++)
        {
            data[keyValue].Add(CreateFakePullRequestReview(PullRequestReviewState.Approved, owner, repoName, requestId, baseOffset, $"username{i}"));
            if (commentAfter)
            {
                data[keyValue].Add(CreateFakePullRequestReview(PullRequestReviewState.Commented, owner, repoName, requestId, baseOffset.AddMinutes(1), $"username{i}"));
            }
        }
        return data;
    }

    private static Dictionary<Tuple<string, string, int>, List<PullRequestReview>> GetMixedPullRequestData(string owner, string repoName, int requestId, int userCount, bool commentAfter)
    {
        var data = new Dictionary<Tuple<string, string, int>, List<PullRequestReview>>();
        var keyValue = new Tuple<string, string, int>(owner, repoName, requestId);
        data.Add(keyValue, []);
        DateTimeOffset baseOffset = DateTimeOffset.UtcNow;

        for (int i = 0; i < userCount; i++)
        {
            data[keyValue].Add(CreateFakePullRequestReview(PullRequestReviewState.Commented, owner, repoName, requestId, baseOffset, $"username{i}"));
            data[keyValue].Add(CreateFakePullRequestReview(PullRequestReviewState.ChangesRequested, owner, repoName, requestId, baseOffset.AddMinutes(1), $"username{i}"));
            data[keyValue].Add(CreateFakePullRequestReview(PullRequestReviewState.Approved, owner, repoName, requestId, baseOffset.AddMinutes(2), $"username{i}"));
            if (commentAfter)
            {
                data[keyValue].Add(CreateFakePullRequestReview(PullRequestReviewState.Commented, owner, repoName, requestId, baseOffset.AddMinutes(3), $"username{i}"));
            }
        }
        return data;
    }

    private static Dictionary<Tuple<string, string, int>, List<PullRequestReview>> GetOnlyCommentsPullRequestData(string owner, string repoName, int requestId, int userCount)
    {
        var data = new Dictionary<Tuple<string, string, int>, List<PullRequestReview>>();
        var keyValue = new Tuple<string, string, int>(owner, repoName, requestId);
        data.Add(keyValue, []);
        DateTimeOffset baseOffset = DateTimeOffset.UtcNow;

        for (int i = 0; i < userCount; i++)
        {
            data[keyValue].Add(CreateFakePullRequestReview(PullRequestReviewState.Commented, owner, repoName, requestId, baseOffset, $"username{i}"));
        }
        return data;
    }

    private static PullRequestReview CreateFakePullRequestReview(PullRequestReviewState reviewState, string owner, string repoName, int requestId, DateTimeOffset reviewTime, string userName)
    {
        return new PullRequestReview(
            0,
            string.Empty,
            "41deec8f17c45a064c542438da456c99a37710d9",
            GetFakeUser(userName),
            "Ship it... or don't, whatever.",
            string.Empty,
            $"https://api.github.com/repos/{owner}/{repoName}/pulls/{requestId}",
            reviewState,
            AuthorAssociation.None,
            reviewTime);
    }

    private static User GetFakeUser(string userId)
    {
        // We mostly only care about the user's login id (userId)", this ctor is huge, sorry about that.
        return new User(null, null, null, 0, null, DateTimeOffset.MinValue, DateTimeOffset.MinValue,
            0, "fake@email.com", 0, 0, false, null, 0, 0, "nonexistent", userId, userId,
            string.Empty, 0, null, 0, 0, 0, string.Empty, null, false, string.Empty, null);
    }

    #endregion
}
