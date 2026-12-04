// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Maestro.Services.Common.Cache;
using Maestro.MergePolicyEvaluation;
using Microsoft.DotNet.DarcLib;
using ProductConstructionService.DependencyFlow.Model;
using ProductConstructionService.DependencyFlow.PullRequestUpdaters;
using ProductConstructionService.DependencyFlow.WorkItems;
using Maestro.WorkItems;

namespace ProductConstructionService.DependencyFlow;

/// <summary>
///     Manages the Redis-backed state for a pull request updater.
/// </summary>
internal class PullRequestStateManager : IPullRequestStateManager
{
    private readonly IPullRequestTarget _pullRequestTarget;
    private readonly IRedisCache<InProgressPullRequest> _pullRequestState;
    private readonly IRedisCache<MergePolicyEvaluationResults> _mergePolicyEvaluationState;
    private readonly IReminderManager<SubscriptionUpdateWorkItem> _pullRequestUpdateReminders;
    private readonly IReminderManager<PullRequestCheck> _pullRequestCheckReminders;
    private readonly IReminderManager<CodeflowApprovalCheck> _codeflowApprovalCheckReminders;

    public PullRequestStateManager(
        IPullRequestTarget pullRequestTarget,
        IRedisCacheFactory cacheFactory,
        IReminderManagerFactory reminderManagerFactory)
    {
        _pullRequestTarget = pullRequestTarget;
        var cacheKey = _pullRequestTarget.UpdaterId;
        _pullRequestState = cacheFactory.Create<InProgressPullRequest>(cacheKey);
        _mergePolicyEvaluationState = cacheFactory.Create<MergePolicyEvaluationResults>(cacheKey);
        _pullRequestUpdateReminders = reminderManagerFactory.CreateReminderManager<SubscriptionUpdateWorkItem>(cacheKey);
        _pullRequestCheckReminders = reminderManagerFactory.CreateReminderManager<PullRequestCheck>(cacheKey);
        _codeflowApprovalCheckReminders = reminderManagerFactory.CreateReminderManager<CodeflowApprovalCheck>(cacheKey);
    }

    public Task<InProgressPullRequest?> GetInProgressPullRequestAsync() =>
        _pullRequestState.TryGetStateAsync();

    public Task SetInProgressPullRequestAsync(InProgressPullRequest pr) =>
        _pullRequestState.SetAsync(pr);

    public Task<MergePolicyEvaluationResults?> GetMergePolicyEvaluationResultsAsync() =>
        _mergePolicyEvaluationState.TryGetStateAsync();

    public Task SetMergePolicyEvaluationResultsAsync(MergePolicyEvaluationResults results) =>
        _mergePolicyEvaluationState.SetAsync(results);

    public Task ClearMergePolicyEvaluationStateAsync() =>
        _mergePolicyEvaluationState.TryDeleteAsync();

    public async Task SetCheckReminderAsync(InProgressPullRequest prState, PullRequest prInfo, bool isCodeFlow, TimeSpan reminderDelay)
    {
        var reminder = new PullRequestCheck()
        {
            UpdaterId = _pullRequestTarget.UpdaterId,
            Url = prState.Url,
            IsCodeFlow = isCodeFlow
        };

        prState.LastCheck = DateTime.UtcNow;
        prState.NextCheck = prState.LastCheck + reminderDelay;
        prState.HeadBranchSha = prInfo.HeadBranchSha;

        await _pullRequestCheckReminders.SetReminderAsync(reminder, reminderDelay, isCodeFlow);
        await _pullRequestState.SetAsync(prState);
    }

    public Task SetCheckReminderAsync(InProgressPullRequest prState, PullRequest prInfo, bool isCodeFlow) =>
        SetCheckReminderAsync(prState, prInfo, isCodeFlow, PullRequestUpdater.DefaultReminderDelay);

    public Task UnsetCheckReminderAsync(bool isCodeFlow) =>
        _pullRequestCheckReminders.UnsetReminderAsync(isCodeFlow);

    public Task SetUpdateReminderAsync(SubscriptionUpdateWorkItem update, TimeSpan delay, bool isCodeFlow) =>
        _pullRequestUpdateReminders.SetReminderAsync(update, delay, isCodeFlow);

    public Task UnsetUpdateReminderAsync(bool isCodeFlow) =>
        _pullRequestUpdateReminders.UnsetReminderAsync(isCodeFlow);

    public async Task ClearAllStateAsync(bool isCodeFlow, bool clearPendingUpdates)
    {
        await _pullRequestState.TryDeleteAsync();
        await _mergePolicyEvaluationState.TryDeleteAsync();
        await _pullRequestCheckReminders.UnsetReminderAsync(isCodeFlow);
        await _codeflowApprovalCheckReminders.UnsetReminderAsync(isCodeFlow);
        if (clearPendingUpdates)
        {
            await _pullRequestUpdateReminders.UnsetReminderAsync(isCodeFlow); 
        }
    }

    public async Task ScheduleUpdateForLater(InProgressPullRequest pr, SubscriptionUpdateWorkItem update, bool isCodeFlow)
    {
        // SetReminderAsync is a no-op when a reminder already exists, so an older deferred update would stay queued
        // while NextBuildsToProcess points to this newer build. When the older reminder fired, it would be skipped
        // as superseded and, with the check reminder unset below, nothing would ever process the PR again.
        // Replace the existing reminder so the queued update always matches NextBuildsToProcess.
        await UnsetUpdateReminderAsync(isCodeFlow);
        await SetUpdateReminderAsync(update, PullRequestUpdater.DefaultReminderDelay, isCodeFlow);
        await UnsetCheckReminderAsync(isCodeFlow);
        pr.NextBuildsToProcess[update.SubscriptionId] = update.BuildId;
        await SetInProgressPullRequestAsync(pr);
    }

    public async Task SetCodeflowApprovalCheck(CodeflowApprovalCheck check) =>
        await _codeflowApprovalCheckReminders.SetReminderAsync(check, PullRequestUpdater.DefaultReminderDelay, isCodeFlow: true);
}
