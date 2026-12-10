// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using AwesomeAssertions;
using Maestro.Data.Models;
using Maestro.MergePolicies;
using Microsoft.DotNet.DarcLib.Helpers;
using Microsoft.DotNet.DarcLib.Models;
using Microsoft.DotNet.DarcLib.Models.VirtualMonoRepo;
using Microsoft.DotNet.DarcLib.VirtualMonoRepo;
using Moq;
using NUnit.Framework;
using ProductConstructionService.DependencyFlow.Model;

namespace ProductConstructionService.DependencyFlow.Tests;

/// <summary>
/// Tests the code flow PR update logic.
/// The tests are writer in the order in which the different phases of the PR are written.
/// Each test should have the inner state that is left behind by the previous state.
/// </summary>
[TestFixture, NonParallelizable]
internal class UpdateAssetsForCodeFlowTests : UpdateAssetsPullRequestUpdaterTests
{
    [Test]
    [Platform("Win", Reason = "Uses hard-coded Windows paths")]
    public async Task UpdateWithNoExistingState()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });

        Build build = GivenANewBuild(true);

        GivenPendingUpdates(build);
        CreatePullRequestShouldReturnAValidValue();

        await WhenUpdateAssetsAsyncIsCalled(build, isCodeflow: true);

        InProgressPullRequest expectedState = CreateExpectedNewPullRequestState(build);

        ThenUpdateReminderIsRemoved();
        AndCodeFlowPullRequestShouldHaveBeenCreated();
        AndCodeShouldHaveBeenFlownForward(build);
        AndShouldHavePullRequestCheckReminder();
        AndShouldHaveInProgressPullRequestState(build, expectedState: expectedState);
        AndPendingUpdateIsRemoved();
    }

    [Test]
    [Platform("Win", Reason = "Uses hard-coded Windows paths")]
    public async Task UpdateWithNoExistingStateForcesUpdateWhenLastAppliedBuildIsOld()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(new SubscriptionPolicy
        {
            Batchable = false,
            UpdateFrequency = UpdateFrequency.EveryBuild,
        });

        Build lastAppliedBuild = GivenANewBuild(true);
        lastAppliedBuild.Commit = "old.commit";
        lastAppliedBuild.DateProduced = DateTimeOffset.UtcNow.AddDays(-31);
        Subscription.LastAppliedBuild = lastAppliedBuild;

        Build newBuild = GivenANewBuild(true);
        GivenPendingUpdates(newBuild);
        CreatePullRequestShouldReturnAValidValue();

        await WhenUpdateAssetsAsyncIsCalled(newBuild, isCodeflow: true);

        ThenUpdateReminderIsRemoved();
        AndCodeFlowPullRequestShouldHaveBeenCreated();
        AndCodeShouldHaveBeenFlownForward(newBuild, forceUpdate: true);
        AndShouldHavePullRequestCheckReminder();
        AndShouldHaveInProgressPullRequestState(newBuild, expectedState: CreateExpectedNewPullRequestState(newBuild));
        AndPendingUpdateIsRemoved();
    }

    [Test]
    public async Task UpdateWithPrNotUpdatable()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });
        Build build = GivenANewBuild(true);

        using (WithExistingCodeFlowPullRequest(build, canUpdate: false))
        {
            await WhenUpdateAssetsAsyncIsCalled(build);

            ThenShouldHavePendingUpdateState(build);
            AndShouldHaveInProgressPullRequestState(
                build,
                nextBuildToProcess: build.Id,
                coherencyCheckSuccessful: true);
        }
    }

    [Test]
    public async Task UpdateWithPrUpdatableButNoUpdates()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });
        Build build = GivenANewBuild(true);

        using (WithExistingCodeFlowPullRequest(build, canUpdate: true))
        {
            await WhenUpdateAssetsAsyncIsCalled(build, isCodeflow: true);

            AndShouldHavePullRequestCheckReminder();
            AndShouldHaveInProgressPullRequestState(build);
        }
    }

    [Test]
    [Platform("Win", Reason = "Uses hard-coded Windows paths")]
    public async Task UpdateCodeFlowPrWithNewBuild()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });

        Build oldBuild = GivenANewBuild(true);
        Build newBuild = GivenANewBuild(true);
        newBuild.Commit = "sha123456";

        using (WithExistingCodeFlowPullRequest(oldBuild, canUpdate: true, willFlowNewBuild: true))
        {
            ExpectPrMetadataToBeUpdated();

            await WhenUpdateAssetsAsyncIsCalled(newBuild, isCodeflow: true);

            ThenShouldHaveInProgressPullRequestState(newBuild);
            AndCodeShouldHaveBeenFlownForward(newBuild);
            AndShouldHavePullRequestCheckReminder();
        }
    }

    [Test]
    [Platform("Win", Reason = "Uses hard-coded Windows paths")]
    public async Task UpdateCodeFlowWithNoPrWithConflict()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });

        Build build = GivenANewBuild(true);

        GivenPendingUpdates(build);
        CreatePullRequestShouldReturnAValidValue();

        WithForwardFlowConflict(
            DarcRemotes[Subscription.TargetRepository],
            [new UnixPath($"src/{Subscription.TargetDirectory}/conflict.txt")]);

        await WhenUpdateAssetsAsyncIsCalled(build, isCodeflow: true);

        // TODO (https://github.com/dotnet/arcade-services/issues/3866): We need to populate InProgressPullRequest fully
        // with assets and other info just like we do in UpdatePullRequestAsync.
        // Right now, we are not flowing packages in codeflow subscriptions yet, so this functionality is no there
        // For now, we manually update the info the unit tests expect.
        var expectedState = new InProgressPullRequest()
        {
            UpdaterId = GetPullRequestUpdaterId(Subscription).Id,
            Url = VmrPullRequestUrl,
            HeadBranch = InProgressPrHeadBranch,
            HeadBranchSha = InProgressPrHeadBranchSha,
            SourceSha = build.Commit,
            ContainedSubscriptions =
            [
                new()
                {
                    SubscriptionId = Subscription.Id,
                    BuildId = build.Id,
                    SourceRepo = build.GetRepository(),
                    CommitSha = build.Commit
                }
            ],
            RequiredUpdates = [],
            CodeFlowDirection = CodeFlowDirection.ForwardFlow,
        };

        ThenUpdateReminderIsRemoved();
        AndCodeFlowPullRequestShouldHaveBeenCreated();
        AndCodeShouldHaveBeenFlownForward(build);
        AndShouldHavePullRequestCheckReminder();
        AndShouldHaveInProgressPullRequestState(build, expectedState: expectedState);
        AndPendingUpdateIsRemoved();
    }

    [Test]
    public async Task NonContinuableNonLinearBackflowIsNotUpdatable()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });
        Subscription.SourceRepository = VmrUri;
        Subscription.TargetRepository = TargetRepo;
        Subscription.SourceEnabled = false;
        Subscription.SourceDirectory = "repo";
        Subscription.TargetDirectory = null;

        Build build = GivenANewBuild(true);
        WithBackflowThrowingNonContinuableNonLinearCodeflowException();

        PullRequestUpdaters.SubscriptionUpdateResult result = await WhenUpdateAssetsAsyncIsCalled(build, isCodeflow: true);

        result.OutcomeType.Should().Be(SubscriptionOutcomeType.NotUpdatable);
        AndBackflowShouldHaveBeenAttemptedOnce(build);
    }

    [Test]
    [Platform("Win", Reason = "Uses hard-coded Windows paths")]
    public async Task UpdateCodeFlowWithNoPrWhenRecreationFallbackLimitIsReached()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });

        Build build = GivenANewBuild(true);

        GivenPendingUpdates(build);
        CreatePullRequestShouldReturnAValidValue();
        WithForwardFlowRecreationFallbackLimitReached(DarcRemotes[Subscription.TargetRepository]);

        var result = await WhenUpdateAssetsAsyncIsCalled(build, isCodeflow: true);

        ThenUpdateReminderIsRemoved();
        result.OutcomeMessage.Should().Be(
            "A codeflow conflict occurred too far back in the codeflow history for the service to resolve it automatically. Manual intervention is required");
        AndCodeFlowPullRequestShouldHaveBeenCreated();
        AndEmptyCodeFlowBranchShouldHaveBeenPushed();
        AndShouldHavePullRequestCheckReminder();
        AndShouldHaveInProgressPullRequestState(build, expectedState: CreateExpectedNewPullRequestState(build));
        AndPendingUpdateIsRemoved();
    }

    [Test]
    public async Task UpdateExistingCodeFlowPrWhenRecreationFallbackLimitIsReached()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });

        Build oldBuild = GivenANewBuild(true);
        Build newBuild = GivenANewBuild(true);
        newBuild.Commit = "sha123456";

        GivenPendingUpdates(newBuild);

        using (WithExistingCodeFlowPullRequest(oldBuild, canUpdate: true, willFlowNewBuild: true))
        {
            ExpectPrMetadataToBeUpdated();
            WithForwardFlowRecreationFallbackLimitReached(
                DarcRemotes[Subscription.TargetRepository],
                setUpMergeStatusUpdate: false);

            await WhenUpdateAssetsAsyncIsCalled(newBuild, isCodeflow: true);

            ThenShouldHaveInProgressPullRequestState(newBuild);
            AndShouldHavePullRequestCheckReminder();
            AndPendingUpdateIsRemoved();
        }
    }

    [Test]
    public async Task UpdateWithManuallyMergedPrAndNewBuild()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            },
            autoApprove: true);
        Build build = GivenANewBuild(true);
        Build build2 = GivenANewBuild(true);

        using (WithExistingCodeFlowPullRequest(build, PrStatus.Merged, null, willFlowNewBuild: true))
        {
            WithNewPrCreated();

            // Original PR is merged, we should try to delete the branch
            DarcRemotes[VmrUri]
                .Setup(x => x.DeletePullRequestBranchAsync(VmrPullRequestUrl))
                .Returns(Task.CompletedTask)
                .Verifiable();

            // We must mock checking for which builds were applied in the merged PR
            DarcRemotes[VmrUri]
                .Setup(x => x.GetSourceManifestAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new SourceManifest(
                    [
                        new RepositoryRecord(
                            Subscription.TargetDirectory,
                            build.GetRepository(),
                            build.Commit,
                            build.Id),
                        new RepositoryRecord(
                            "another-repo",
                            "https://github.com/another/repo",
                            "abcdef01234234423",
                            build.Id + 100),
                    ], []))
                .Verifiable();

            // URI of the new PR that should get created
            VmrPullRequestUrl = $"{VmrUri}/pulls/2";
            CreatePullRequestShouldReturnAValidValue();

            await WhenUpdateAssetsAsyncIsCalled(build2, isCodeflow: true);

            var expectedState = new InProgressPullRequest()
            {
                UpdaterId = GetPullRequestUpdaterId(Subscription).Id,
                Url = VmrPullRequestUrl,
                HeadBranch = InProgressPrHeadBranch,
                HeadBranchSha = InProgressPrHeadBranchSha,
                SourceSha = build2.Commit,
                ContainedSubscriptions =
                [
                    new()
                    {
                        SubscriptionId = Subscription.Id,
                        BuildId = build2.Id,
                        SourceRepo = build.GetRepository(),
                        CommitSha = build2.Commit
                    }
                ],
                RequiredUpdates = [],
                CodeFlowDirection = CodeFlowDirection.ForwardFlow,
            };

            AndShouldHavePullRequestCheckReminder();
            AndShouldHaveCodeflowApprovalCheckReminder(build.Commit, build2.Commit, VmrPullRequestUrl);
            AndShouldHaveInProgressPullRequestState(build2, expectedState: expectedState);
        }
    }

    // Tests a case when user decides to merge the PR manually instead of calling `darc resolve-conflicts`.
    // We must then make sure that the latest applied build for the subscriptions is updated accordingly.
    [Test]
    public async Task UpdateWithManuallyMergedPrAndLatestFlowNotApplied()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            },
            autoApprove: true);

        // The situation is following:
        // 1. build1 is flowed and PR is opened
        // 2. build2 is flowed but conflicts so it's not applied
        // 3. User manually merges the PR without resolving conflicts in the PR.
        //    This means build1 was applied but build2 was not.
        // 4. build2 is flowed again and a new PR should open (with a conflict inside)
        Build build1 = GivenANewBuild(true);
        build1.Id = 100;
        Build build2 = GivenANewBuild(true);
        build2.Id = 101;

        using (WithExistingCodeFlowPullRequest(build2, PrStatus.Merged, null, willFlowNewBuild: true))
        {
            WithNewPrCreated();

            // Original PR is merged, we should try to delete the branch
            DarcRemotes[VmrUri]
                .Setup(x => x.DeletePullRequestBranchAsync(VmrPullRequestUrl))
                .Returns(Task.CompletedTask)
                .Verifiable();

            // When the build2 was not applied, we must find build1 metadata in the merged source manifest
            DarcRemotes[VmrUri]
                .Setup(x => x.GetSourceManifestAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new SourceManifest(
                    [
                        new RepositoryRecord(
                            Subscription.TargetDirectory,
                            build1.GetRepository(),
                            build1.Commit,
                            build1.Id),
                        new RepositoryRecord(
                            "another-repo",
                            "https://github.com/another/repo",
                            "abcdef01234234423",
                            build1.Id + 100),
                    ], []))
                .Verifiable();

            // URI of the new PR that should get created
            VmrPullRequestUrl = $"{VmrUri}/pulls/2";
            CreatePullRequestShouldReturnAValidValue();

            await WhenUpdateAssetsAsyncIsCalled(build2, isCodeflow: true);

            Subscription.LastAppliedBuild.Id.Should().Be(build1.Id);

            var expectedState = new InProgressPullRequest()
            {
                UpdaterId = GetPullRequestUpdaterId(Subscription).Id,
                Url = VmrPullRequestUrl,
                HeadBranch = InProgressPrHeadBranch,
                HeadBranchSha = InProgressPrHeadBranchSha,
                SourceSha = build2.Commit,
                ContainedSubscriptions =
                [
                    new()
                    {
                        SubscriptionId = Subscription.Id,
                        BuildId = build2.Id,
                        SourceRepo = build1.GetRepository(),
                        CommitSha = build2.Commit,
                    }
                ],
                RequiredUpdates = [],
                CodeFlowDirection = CodeFlowDirection.ForwardFlow,
            };

            AndShouldHavePullRequestCheckReminder();
            AndShouldHaveCodeflowApprovalCheckReminder(build1.Commit, build2.Commit, VmrPullRequestUrl);
            AndShouldHaveInProgressPullRequestState(build2, expectedState: expectedState);
        }
    }

    [Test]
    public async Task UnsafeFlowClosesOldPrAndOpensNewOne()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            });

        Build oldBuild = GivenANewBuild(true);
        Build newBuild = GivenANewBuild(true);
        newBuild.Commit = "sha123456";

        var oldPrUrl = VmrPullRequestUrl;

        using (WithExistingCodeFlowPullRequest(oldBuild, canUpdate: true, willFlowNewBuild: true))
        {
            WithForwardFlowThrowingNonLinearException();
            WithNewPrCreated();

            // Set up the new PR URL
            var newPrUrl = $"{VmrUri}/pulls/2";
            VmrPullRequestUrl = newPrUrl;
            CreatePullRequestShouldReturnAValidValue();

            await WhenUpdateAssetsAsyncIsCalled(newBuild, isCodeflow: true);

            var expectedState = new InProgressPullRequest()
            {
                UpdaterId = GetPullRequestUpdaterId(Subscription).Id,
                Url = newPrUrl,
                HeadBranch = InProgressPrHeadBranch,
                HeadBranchSha = InProgressPrHeadBranchSha,
                SourceSha = newBuild.Commit,
                ContainedSubscriptions =
                [
                    new()
                    {
                        SubscriptionId = Subscription.Id,
                        BuildId = newBuild.Id,
                        SourceRepo = newBuild.GetRepository(),
                        CommitSha = newBuild.Commit
                    }
                ],
                RequiredUpdates = [],
                CodeFlowDirection = CodeFlowDirection.ForwardFlow,
                UnsafeFlow = true,
            };

            AndCodeFlowPullRequestShouldHaveBeenCreated();
            AndOldPullRequestShouldHaveBeenClosed(oldPrUrl, newPrUrl);
            AndShouldHavePullRequestCheckReminder();
            AndShouldHaveInProgressPullRequestState(newBuild, expectedState: expectedState);
        }
    }


    [Test]
    public async Task UpdateWithExistingOppositeSubscription()
    {
        GivenATestChannel();
        GivenACodeFlowSubscription(
            new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            },
            autoApprove: true);

        var oppositeChannel = new Channel
        {
            Name = "channelB",
            Classification = "class"
        };

        ContextUpdates.Add(context => context.Channels.Add(oppositeChannel));

        var oppositeSub = new Subscription
        {
            Id = Guid.NewGuid(),
            Channel = oppositeChannel,
            SourceRepository = VmrUri,
            TargetRepository = SourceRepo,
            TargetBranch = TargetBranch,
            PolicyObject = new SubscriptionPolicy
            {
                Batchable = false,
                UpdateFrequency = UpdateFrequency.EveryBuild,
            },
            SourceEnabled = true,
            SourceDirectory = "repo",
            ExcludedAssets = [new AssetFilter() { Filter = "Excluded.Package" }],
        };
        ContextUpdates.Add(context => context.Subscriptions.Add(oppositeSub));

        var defaultChannel = new DefaultChannel
        {
            Id = 100,
            Repository = VmrUri,
            Branch = TargetBranch,
            Channel = oppositeChannel,
            ChannelId = oppositeChannel.Id,
            Enabled = true,
        };
        ContextUpdates.Add(context => context.DefaultChannels.Add(defaultChannel));

        Build build = GivenANewBuild(true);
        Build build2 = GivenANewBuild(true);

        using (WithExistingCodeFlowPullRequest(build, PrStatus.Merged, null, willFlowNewBuild: true))
        {
            // Original PR is merged, we should try to delete the branch
            DarcRemotes[VmrUri]
                .Setup(x => x.DeletePullRequestBranchAsync(VmrPullRequestUrl))
                .Returns(Task.CompletedTask)
                .Verifiable();

            // We must mock checking for which builds were applied in the merged PR
            DarcRemotes[VmrUri]
                .Setup(x => x.GetSourceManifestAsync(It.IsAny<string>(), It.IsAny<string>()))
                .ReturnsAsync(new SourceManifest(
                    [
                        new RepositoryRecord(
                        Subscription.TargetDirectory,
                        build.GetRepository(),
                        build.Commit,
                        build.Id),
                    new RepositoryRecord(
                        "another-repo",
                        "https://github.com/another/repo",
                        "abcdef01234234423",
                        build.Id + 100),
                    ], []))
                .Verifiable();

            // URI of the new PR that should get created
            VmrPullRequestUrl = $"{VmrUri}/pulls/2";
            CreatePullRequestShouldReturnAValidValue();

            await WhenUpdateAssetsAsyncIsCalled(build2, isCodeflow: true);

            var expectedState = new InProgressPullRequest()
            {
                UpdaterId = GetPullRequestUpdaterId(Subscription).Id,
                Url = VmrPullRequestUrl,
                HeadBranch = InProgressPrHeadBranch,
                HeadBranchSha = InProgressPrHeadBranchSha,
                SourceSha = build2.Commit,
                ContainedSubscriptions =
                [
                    new()
                {
                    SubscriptionId = Subscription.Id,
                    BuildId = build2.Id,
                    SourceRepo = build.GetRepository(),
                    CommitSha = build2.Commit
                }
                ],
                RequiredUpdates = [],
                CodeFlowDirection = CodeFlowDirection.ForwardFlow,
            };

            AndShouldHavePullRequestCheckReminder();
            AndShouldHaveCodeflowApprovalCheckReminder(build.Commit, build2.Commit, VmrPullRequestUrl);
            AndShouldHaveInProgressPullRequestState(build2, expectedState: expectedState);
        }
    }

    protected override void ThenShouldHavePendingUpdateState(Build forBuild, bool _ = false)
    {
        base.ThenShouldHavePendingUpdateState(forBuild, true);
    }

    protected void GivenPendingUpdates(Build forBuild)
    {
        AfterDbUpdateActions.Add(
            () =>
            {
                var update = CreateSubscriptionUpdate(forBuild, isCodeFlow: false);
                SetExpectedReminder(Subscription, update);
            });
    }

    private InProgressPullRequest CreateExpectedNewPullRequestState(Build build)
    {
        // TODO (https://github.com/dotnet/arcade-services/issues/3866): Populate InProgressPullRequest fully in production.
        return new InProgressPullRequest
        {
            UpdaterId = GetPullRequestUpdaterId(Subscription).Id,
            Url = VmrPullRequestUrl,
            HeadBranch = InProgressPrHeadBranch,
            HeadBranchSha = InProgressPrHeadBranchSha,
            SourceSha = build.Commit,
            ContainedSubscriptions =
            [
                new()
                {
                    SubscriptionId = Subscription.Id,
                    BuildId = build.Id,
                    SourceRepo = build.GetRepository(),
                    CommitSha = build.Commit
                }
            ],
            RequiredUpdates = [],
            CodeFlowDirection = CodeFlowDirection.ForwardFlow,
        };
    }
}
