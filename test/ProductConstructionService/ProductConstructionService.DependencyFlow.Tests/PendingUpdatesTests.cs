// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Maestro.Data.Models;
using Microsoft.DotNet.Box.WorkItems;
using NUnit.Framework;

namespace ProductConstructionService.DependencyFlow.Tests;

[TestFixture, NonParallelizable]
internal class PendingUpdatesTests : PendingUpdatePullRequestUpdaterTests
{
    [Test]
    public async Task PendingUpdatesNotUpdatablePr()
    {
        GivenATestChannel();
        GivenASubscription(
            new SubscriptionPolicy
            {
                Batchable = true,
                UpdateFrequency = UpdateFrequency.EveryBuild
            });
        Build b = GivenANewBuild(true);

        GivenAPendingUpdateReminder(b);
        AndPendingUpdates(b);
        using (WithExistingPullRequest(b, canUpdate: false))
        {
            var res = await WhenProcessPendingUpdatesAsyncIsCalled(b);
            ShouldHaveSubscriptionUpdateResult(SubscriptionOutcomeType.Rescheduled, res.OutcomeType);
        }
    }

    [Test]
    public async Task PendingUpdatesUpdatablePr()
    {
        GivenATestChannel();
        GivenASubscription(
            new SubscriptionPolicy
            {
                Batchable = true,
                UpdateFrequency = UpdateFrequency.EveryBuild
            });
        Build b = GivenANewBuild(true);

        GivenAPendingUpdateReminder(b);
        AndPendingUpdates(b);
        WithRequireNonCoherencyUpdates();
        WithNoRequiredCoherencyUpdates();
        using (WithExistingPullRequest(b, canUpdate: true))
        {
            var res = await WhenProcessPendingUpdatesAsyncIsCalled(b, shouldGetUpdates: true);

            ShouldHaveSubscriptionUpdateResult(SubscriptionOutcomeType.Updated, res.OutcomeType);
            ThenGetRequiredUpdatesShouldHaveBeenCalled(b, true);
            ThenUpdateReminderIsRemoved();
            AndPendingUpdateIsRemoved();
            AndCommitUpdatesShouldHaveBeenCalled(b);
            AndUpdatePullRequestShouldHaveBeenCalled();
            AndShouldHavePullRequestCheckReminder();
        }
    }

    [Test]
    public async Task PendingUpdatesNotUpdatableGroupingTest()
    {
        GivenATestChannel();
        GivenASubscription(
            new SubscriptionPolicy
            {
                Batchable = true,
                UpdateFrequency = UpdateFrequency.EveryBuild
            });
        Build b1 = GivenANewBuild(true);
        Build b2 = GivenANewBuild(true);
        b2.Id = 2;

        using (WithExistingPullRequest(b1, canUpdate: false))
        {
            var res = await WhenProcessPendingUpdatesAsyncIsCalled(b2);

            ShouldHaveSubscriptionUpdateResult(SubscriptionOutcomeType.Rescheduled, res.OutcomeType);
            ThenShouldHaveInProgressPullRequestState(b1, b2.Id);
            ThenShouldHavePendingUpdateState(b2, isCodeFlow: false);
            AndShouldNotHavePullRequestCheckReminder();
        }
    }

    [Test]
    public async Task DeferringNewerBuildReplacesOlderQueuedUpdate()
    {
        GivenATestChannel();
        GivenASubscription(
            new SubscriptionPolicy
            {
                Batchable = true,
                UpdateFrequency = UpdateFrequency.EveryBuild
            });
        Build b1 = GivenANewBuild(true);
        Build b2 = GivenANewBuild(true);
        b2.Id = 2;
        Build b3 = GivenANewBuild(true);
        b3.Id = 3;
        AfterDbUpdateActions.Add(() => SetReminder(Subscription, CreateSubscriptionUpdate(b2)));

        using (WithExistingPullRequest(b1, canUpdate: false, nextBuildToProcess: b2.Id))
        {
            var res = await WhenProcessPendingUpdatesAsyncIsCalled(b3);

            ShouldHaveSubscriptionUpdateResult(SubscriptionOutcomeType.Rescheduled, res.OutcomeType);
            ThenShouldHaveInProgressPullRequestState(b1, b3.Id);
            ThenShouldHavePendingUpdateState(b3, isCodeFlow: false);
            AndShouldNotHavePullRequestCheckReminder();
        }
    }

    [Test]
    public async Task PendingUpdatesShouldNotBeProcessedUnlessNewerBuildQueued()
    {
        GivenATestChannel();
        GivenASubscription(
            new SubscriptionPolicy
            {
                Batchable = true,
                UpdateFrequency = UpdateFrequency.EveryBuild
            });
        Build b1 = GivenANewBuild(true);
        Build b2 = GivenANewBuild(true);
        b2.Id = 2;
        Build b3 = GivenANewBuild(true);
        b3.Id = 3;

        using (WithExistingPullRequest(b1, canUpdate: true, nextBuildToProcess: b3.Id, setupRemoteMock: false))
        {

            var res = await WhenProcessPendingUpdatesAsyncIsCalled(b2, applyNewestOnly: true);

            ShouldHaveSubscriptionUpdateResult(SubscriptionOutcomeType.NoUpdate, res.OutcomeType);
            ThenShouldHaveInProgressPullRequestState(b1, b3.Id);
            AndShouldHaveNoPendingUpdateState();
            AndShouldNotHavePullRequestCheckReminder();
        }
    }

    [Test]
    public async Task PendingUpdatesShouldBeProcessedWhenNewestBuildPending()
    {
        GivenATestChannel();
        GivenASubscription(
            new SubscriptionPolicy
            {
                Batchable = true,
                UpdateFrequency = UpdateFrequency.EveryBuild
            });
        Build b1 = GivenANewBuild(true);
        Build b2 = GivenANewBuild(true);
        b2.Id = 2;

        WithRequireNonCoherencyUpdates();
        WithNoRequiredCoherencyUpdates();
        using (WithExistingPullRequest(b1, canUpdate: true, nextBuildToProcess: b2.Id, setupRemoteMock: true))
        {
            var res = await WhenProcessPendingUpdatesAsyncIsCalled(b2, applyNewestOnly: true, shouldGetUpdates: true);

            ShouldHaveSubscriptionUpdateResult(SubscriptionOutcomeType.Updated, res.OutcomeType);
            ThenShouldHaveInProgressPullRequestState(b2);
            AndShouldHaveNoPendingUpdateState();
            AndShouldHavePullRequestCheckReminder();
        }
    }

    [Test]
    public async Task PendingUpdatesShouldBeForceProcessedWhenNotUpdatablePr()
    {
        GivenATestChannel();
        GivenASubscription(
            new SubscriptionPolicy
            {
                Batchable = true,
                UpdateFrequency = UpdateFrequency.EveryBuild
            });
        Build b = GivenANewBuild(true);

        GivenAPendingUpdateReminder(b);
        AndPendingUpdates(b);
        WithRequireNonCoherencyUpdates();
        WithNoRequiredCoherencyUpdates();
        using (WithExistingPullRequest(b, canUpdate: false))
        {

            var res = await WhenProcessPendingUpdatesAsyncIsCalled(b, forceUpdate: true, shouldGetUpdates: true);

            ShouldHaveSubscriptionUpdateResult(SubscriptionOutcomeType.Updated, res.OutcomeType);
            ThenGetRequiredUpdatesShouldHaveBeenCalled(b, true);
            ThenUpdateReminderIsRemoved();
            AndPendingUpdateIsRemoved();
            AndCommitUpdatesShouldHaveBeenCalled(b);
            AndUpdatePullRequestShouldHaveBeenCalled();
            AndShouldHavePullRequestCheckReminder();
        }
    }
}
