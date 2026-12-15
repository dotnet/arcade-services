// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Maestro.Data.Models;
using Microsoft.DotNet.DarcLib;
using Microsoft.DotNet.DarcLib.Helpers;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using NUnit.Framework;

namespace ProductConstructionService.DependencyFlow.Tests;

[TestFixture, NonParallelizable]
internal class CodeFlowServiceGeneratedCommitsTests : UpdateAssetsPullRequestUpdaterTests
{
    private const string PreviousCommit = "previous-service-commit";
    private const string NewServiceCommit = "new-service-commit";
    private Mock<IServiceCommitTracker> _commitTracker = null!;

    [SetUp]
    public void SetUp()
    {
        _commitTracker = new(MockBehavior.Strict);
    }

    protected override void RegisterServices(IServiceCollection services)
    {
        base.RegisterServices(services);
        services.AddSingleton(_commitTracker.Object);
    }

    [TestCase(null)]
    [TestCase(CodeFlowManualInterventionReason.Conflict)]
    [TestCase(CodeFlowManualInterventionReason.RecreationFallbackLimitReached)]
    [Platform("Win", Reason = "Uses hard-coded Windows paths")]
    public async Task ExistingPrRecomputesServiceGeneratedCommitsOnlyAfterPushingAsync(
        CodeFlowManualInterventionReason? manualInterventionReason)
    {
        // Arrange
        GivenATestChannel();
        GivenACodeFlowSubscription(new SubscriptionPolicy
        {
            Batchable = false,
            UpdateFrequency = UpdateFrequency.EveryBuild,
        });

        Build oldBuild = GivenANewBuild(true);
        Build newBuild = GivenANewBuild(true);
        newBuild.Commit = "new-source-commit";

        using (WithExistingCodeFlowPullRequest(oldBuild, canUpdate: true, willFlowNewBuild: true))
        {
            AfterDbUpdateActions.Add(() =>
            {
                var pr = CreatePullRequestState(oldBuild, VmrPullRequestUrl, serviceGeneratedCommits: [PreviousCommit]);
                SetState(Subscription, pr);
                SetExpectedPullRequestState(Subscription, pr);
            });
            ExpectPrMetadataToBeUpdated();

            if (manualInterventionReason == CodeFlowManualInterventionReason.Conflict)
            {
                WithForwardFlowConflict(
                    DarcRemotes[Subscription.TargetRepository],
                    [new UnixPath("src/conflict.txt")],
                    setUpMergeStatusUpdate: false);
            }
            else if (manualInterventionReason == CodeFlowManualInterventionReason.RecreationFallbackLimitReached)
            {
                WithForwardFlowRecreationFallbackLimitReached(
                    DarcRemotes[Subscription.TargetRepository], setUpMergeStatusUpdate: false);
            }
            else if (manualInterventionReason == null)
            {
                _commitTracker
                    .Setup(tracker => tracker.GetReachableCommitsAsync(
                        It.IsAny<ILocalGitClient>(),
                        new NativePath(VmrPath),
                        InProgressPrHeadBranch,
                        It.Is<IEnumerable<string>>(commits => commits.SequenceEqual(new[] { PreviousCommit }))))
                    .ReturnsAsync([PreviousCommit, NewServiceCommit]);
            }

            // Act
            await WhenUpdateAssetsAsyncIsCalled(newBuild, isCodeflow: true);

            // Assert
            List<string> expectedCommits = manualInterventionReason == null
                ? [PreviousCommit, NewServiceCommit]
                : [PreviousCommit];
            var expectedState = CreatePullRequestState(newBuild, VmrPullRequestUrl, serviceGeneratedCommits: expectedCommits);
            ThenShouldHaveInProgressPullRequestState(newBuild, expectedState: expectedState);
            AndShouldHavePullRequestCheckReminder();
            _commitTracker.Verify(
                tracker => tracker.GetReachableCommitsAsync(
                    It.IsAny<ILocalGitClient>(),
                    It.IsAny<NativePath>(),
                    It.IsAny<string>(),
                    It.IsAny<IEnumerable<string>>()),
                manualInterventionReason == null ? Times.Once() : Times.Never());
        }
    }
}
