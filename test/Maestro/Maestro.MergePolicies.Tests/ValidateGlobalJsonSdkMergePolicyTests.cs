// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using AwesomeAssertions;
using Maestro.MergePolicyEvaluation;
using Microsoft.DotNet.DarcLib;
using Microsoft.DotNet.DarcLib.Helpers;
using Microsoft.DotNet.DarcLib.Models.Darc;
using Microsoft.DotNet.ProductConstructionService.Client.Models;
using Microsoft.Extensions.Logging;
using Moq;

namespace Maestro.MergePolicies.Tests;

[TestFixture]
public class ValidateGlobalJsonSdkMergePolicyTests
{
    private const string SdkName = "Microsoft.DotNet.Helix.Sdk";
    private const string VersionDetailsXml = """
        <Dependencies>
          <ProductDependencies>
            <Dependency Name="Microsoft.DotNet.Helix.Sdk" Version="1.2.3">
              <Uri>https://github.com/dotnet/arcade</Uri>
              <Sha>abc123</Sha>
            </Dependency>
          </ProductDependencies>
        </Dependencies>
        """;
    private const string PinnedVersionDetailsXml = """
        <Dependencies>
          <ProductDependencies>
            <Dependency Name="Microsoft.DotNet.Helix.Sdk" Version="1.2.3" Pinned="true">
              <Uri>https://github.com/dotnet/arcade</Uri>
              <Sha>abc123</Sha>
            </Dependency>
          </ProductDependencies>
        </Dependencies>
        """;

    private Mock<IRemote> _mockRemote = null!;
    private ValidateGlobalJsonSdkMergePolicy _policy = null!;
    private PullRequestUpdateSummary _prSummary = null!;

    [SetUp]
    public void Setup()
    {
        _mockRemote = new Mock<IRemote>(MockBehavior.Strict);
        _policy = new ValidateGlobalJsonSdkMergePolicy();
        _prSummary = new PullRequestUpdateSummary(
            url: "https://github.com/test/repo/pull/123",
            coherencyCheckSuccessful: null,
            coherencyErrors: [],
            requiredUpdates: [],
            containedUpdates: [],
            headBranch: "test-branch",
            repoUrl: "https://github.com/test/repo",
            codeFlowDirection: CodeFlowDirection.BackFlow);
    }

    [Test]
    public async Task EvaluateAsync_WhenVersionsMatch_ShouldSucceed()
    {
        // Arrange
        SetupFiles($"{{\"msbuild-sdks\": {{\"{SdkName}\": \"1.2.3\"}}}}", VersionDetailsXml);

        // Act
        var result = await _policy.EvaluateAsync(_prSummary, _mockRemote.Object);

        // Assert
        result.Status.Should().Be(MergePolicyEvaluationStatus.DecisiveSuccess);
    }

    [Test]
    public async Task EvaluateAsync_WhenSdkIsMissingFromVersionDetails_ShouldFailWithCorrection()
    {
        // Arrange
        SetupFiles($"{{\"msbuild-sdks\": {{\"{SdkName}\": \"1.2.3\"}}}}", "<Dependencies />");

        // Act
        var result = await _policy.EvaluateAsync(_prSummary, _mockRemote.Object);

        // Assert
        result.Status.Should().Be(MergePolicyEvaluationStatus.DecisiveFailure);
        result.Message.Should().Contain(SdkName);
        result.Message.Should().Contain("Add a `<Dependency Name=");
        result.Message.Should().Contain("1.2.3");
    }

    [Test]
    public async Task EvaluateAsync_WhenVersionsMismatch_ShouldFailWithBothVersions()
    {
        // Arrange
        SetupFiles($"{{\"msbuild-sdks\": {{\"{SdkName}\": \"2.0.0\"}}}}", VersionDetailsXml);

        // Act
        var result = await _policy.EvaluateAsync(_prSummary, _mockRemote.Object);

        // Assert
        result.Status.Should().Be(MergePolicyEvaluationStatus.DecisiveFailure);
        result.Message.Should().Contain(SdkName);
        result.Message.Should().Contain("2.0.0");
        result.Message.Should().Contain("1.2.3");
    }

    [Test]
    public async Task EvaluateAsync_WhenPinnedSdkVersionsMismatch_ShouldSucceed()
    {
        // Arrange
        SetupFiles($"{{\"msbuild-sdks\": {{\"{SdkName}\": \"2.0.0\"}}}}", PinnedVersionDetailsXml);

        // Act
        var result = await _policy.EvaluateAsync(_prSummary, _mockRemote.Object);

        // Assert
        result.Status.Should().Be(MergePolicyEvaluationStatus.DecisiveSuccess);
    }

    [Test]
    public async Task EvaluateAsync_WhenOnlyUnmanagedSdkIsListed_ShouldSucceed()
    {
        // Arrange
        SetupFiles("""
            {
              "msbuild-sdks": {
                "Third.Party.Sdk": "9.9.9"
              },
              "tools": { "dotnet": "9.9.9" },
              "sdk": { "version": "9.9.9" }
            }
            """, "<Dependencies />");

        // Act
        var result = await _policy.EvaluateAsync(_prSummary, _mockRemote.Object);

        // Assert
        result.Status.Should().Be(MergePolicyEvaluationStatus.DecisiveSuccess);
    }

    [Test]
    public void BuildBatchedSubscriptionMergePolicies_ShouldIncludePolicyByDefault()
    {
        // Arrange
        var builder = new MergePolicyBuilder(
            Mock.Of<IBasicBarClient>(),
            Mock.Of<ILogger<IMergePolicy>>());

        // Act
        var policies = builder.BuildBatchedSubscriptionMergePolicies(null);

        // Assert
        policies.Should().ContainSingle(policy => policy.Name == "GlobalJsonSdk");
    }

      [Test]
      public void BuildNonBatchedSubscriptionMergePolicies_WhenForwardFlow_ShouldIncludePolicy()
      {
        // Arrange
        var builder = new MergePolicyBuilder(
          Mock.Of<IBasicBarClient>(),
          Mock.Of<ILogger<IMergePolicy>>());
        var subscription = new Subscription(
          id: Guid.NewGuid(),
          mergePrs: false,
          enabled: true,
          sourceEnabled: true,
          autoApprove: false,
          sourceRepository: "https://github.com/test/source",
          targetRepository: "https://github.com/test/vmr",
          targetBranch: "main",
          ignoredChecks: [],
          sourceDirectory: null,
          targetDirectory: "src/test/source",
          pullRequestFailureNotificationTags: null,
          excludedAssets: null);

        // Act
        var policies = builder.BuildNonBatchedSubscriptionMergePolicies(subscription);

        // Assert
        policies.Should().ContainSingle(policy => policy.Name == "GlobalJsonSdk");
      }

      [Test]
      public async Task EvaluateAsync_WhenForwardFlow_ShouldSucceedWithoutReadingFiles()
      {
        // Arrange
        _prSummary.CodeFlowDirection = CodeFlowDirection.ForwardFlow;

        // Act
        var result = await _policy.EvaluateAsync(_prSummary, _mockRemote.Object);

        // Assert
        result.Status.Should().Be(MergePolicyEvaluationStatus.DecisiveSuccess);
        result.Title.Should().Contain("Skipped for forward-flow PRs");
        _mockRemote.VerifyNoOtherCalls();
      }

    private void SetupFiles(string globalJson, string versionDetailsXml)
    {
        _mockRemote.Setup(r => r.GetFileContentsAsync(
                VersionFiles.GlobalJson,
                _prSummary.TargetRepoUrl,
                _prSummary.HeadBranch))
            .ReturnsAsync(globalJson);
      var dependencies = new VersionDetailsParser()
        .ParseVersionDetailsXml(DependencyFileManager.GetXmlDocument(versionDetailsXml), includePinned: true)
        .Dependencies;
      _mockRemote.Setup(r => r.GetDependenciesAsync(
          _prSummary.TargetRepoUrl,
          _prSummary.HeadBranch,
          null,
          null))
        .ReturnsAsync(dependencies);
    }
}