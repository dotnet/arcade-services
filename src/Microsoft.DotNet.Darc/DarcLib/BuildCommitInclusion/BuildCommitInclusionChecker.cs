// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.DotNet.DarcLib.Helpers;
using Microsoft.DotNet.DarcLib.VirtualMonoRepo;
using Microsoft.DotNet.ProductConstructionService.Client;
using Microsoft.DotNet.ProductConstructionService.Client.Models;
using Microsoft.Extensions.Logging;

#nullable enable
namespace Microsoft.DotNet.DarcLib.BuildCommitInclusion;

public interface IBuildCommitInclusionChecker
{
    Task<BuildCommitInclusionResult> CheckAsync(
        int buildId,
        IReadOnlyCollection<RepositoryCommit> commits,
        BuildCommitInclusionOptions? options = null,
        CancellationToken cancellationToken = default);
}

public class BuildCommitInclusionChecker(
    IBasicBarClient barClient,
    IVmrCloneManager vmrCloneManager,
    IRepositoryCloneManager repositoryCloneManager,
    IEnumerable<ICommitInclusionCheck> checks,
    ILogger<BuildCommitInclusionChecker> logger) : IBuildCommitInclusionChecker
{
    private readonly IReadOnlyList<ICommitInclusionCheck> _checks = checks.ToList();

    public async Task<BuildCommitInclusionResult> CheckAsync(
        int buildId,
        IReadOnlyCollection<RepositoryCommit> commits,
        BuildCommitInclusionOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var effectiveOptions = options ?? BuildCommitInclusionOptions.Default;

        logger.LogInformation("Fetching build {buildId} from BAR...", buildId);

        Build? build;
        try
        {
            build = await barClient.GetBuildAsync(buildId);
        }
        catch (RestApiException exception) when (exception.Response.Status == (int)HttpStatusCode.NotFound)
        {
            throw new DarcException($"Build {buildId} was not found.");
        }

        if (build is null)
        {
            throw new DarcException($"Build {buildId} was not found.");
        }

        var normalizedCommits = BuildCommitInclusionInput.NormalizeAndValidate(buildId, build, commits, effectiveOptions);

        var groups = normalizedCommits
            .GroupBy(commit => commit.Repository, RepositoryUrlComparer.Instance)
            .ToList();
        var requestedRepositories = groups.Select(group => group.Key).ToList();

        logger.LogInformation("Fetching dependency graph for build {buildId}...", build.Id);
        var graph = await barClient.GetBuildGraphAsync(build.Id, includeToolset: true);
        var candidateBuildsByRepo = BuildGraphTraversal.GetCandidateBuilds(
            build.Id,
            graph,
            requestedRepositories,
            effectiveOptions);

        List<RepositoryInclusionResult> repositories = [];
        foreach (var group in groups)
        {
            var candidateBuilds = candidateBuildsByRepo[group.Key];
            RepositoryInclusionResult repositoryResult;

            if (candidateBuilds.Count == 0)
            {
                logger.LogInformation("No candidate builds found for {repository} in build {buildId}.", group.Key, buildId);
                var notCheckedCommits = group
                    .Select(commit => new CommitInclusionResult(commit.Sha, CommitInclusionStatus.NotChecked))
                    .ToList();
                repositoryResult = new RepositoryInclusionResult(
                    group.Key,
                    RepositoryInclusionStatus.RepositoryNotInBuild,
                    notCheckedCommits);
            }
            else
            {
                logger.LogInformation("Found {count} candidate build(s) for {repository}.", candidateBuilds.Count, group.Key);
                var commitResults = await CheckRepositoryCommitsAsync(group.ToList(), candidateBuilds, cancellationToken);
                repositoryResult = new RepositoryInclusionResult(
                    group.Key,
                    RepositoryInclusionStatus.Resolved,
                    commitResults);
            }

            repositories.Add(repositoryResult);
        }

        return new BuildCommitInclusionResult(buildId, repositories);
    }

    private async Task<IReadOnlyList<CommitInclusionResult>> CheckRepositoryCommitsAsync(
        IReadOnlyList<RepositoryCommit> commits,
        IReadOnlyList<Build> candidateBuilds,
        CancellationToken cancellationToken)
    {
        Dictionary<string, CommitInclusionResult> resultsBySha = new(StringComparer.OrdinalIgnoreCase);
        foreach (RepositoryCommit commit in commits)
        {
            resultsBySha[commit.Sha] = new CommitInclusionResult(commit.Sha, CommitInclusionStatus.CommitNotFound);
        }

        ILocalGitRepo clone = await PrepareCloneAsync(candidateBuilds, cancellationToken);

        foreach (Build candidateBuild in candidateBuilds)
        {
            var remainingCommits = commits
                .Where(commit => resultsBySha[commit.Sha].Status != CommitInclusionStatus.Included)
                .ToList();

            if (remainingCommits.Count == 0)
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();

            logger.LogInformation(
                "Checking {count} commit(s) against build {buildId} ({commit})...",
                remainingCommits.Count,
                candidateBuild.Id,
                candidateBuild.Commit);

            foreach (RepositoryCommit commit in remainingCommits)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (await clone.GetObjectTypeAsync(commit.Sha) != GitObjectType.Commit)
                {
                    continue;
                }

                bool included = await IsCommitIncludedAsync(clone, commit.Sha, candidateBuild.Commit, cancellationToken);
                if (included)
                {
                    resultsBySha[commit.Sha] = new CommitInclusionResult(
                        commit.Sha,
                        CommitInclusionStatus.Included,
                        candidateBuild.Id,
                        candidateBuild.Commit);
                }
                else
                {
                    resultsBySha[commit.Sha] = new CommitInclusionResult(commit.Sha, CommitInclusionStatus.NotIncluded);
                }
            }
        }

        List<CommitInclusionResult> orderedResults = [];
        foreach (RepositoryCommit commit in commits)
        {
            orderedResults.Add(resultsBySha[commit.Sha]);
        }

        return orderedResults;
    }

    private async Task<ILocalGitRepo> PrepareCloneAsync(
        IReadOnlyList<Build> candidateBuilds,
        CancellationToken cancellationToken)
    {
        Build firstBuild = candidateBuilds[0];
        logger.LogInformation(
            "Preparing clone of {repository} for build {buildId} ({commit})...",
            firstBuild.AzureDevOpsRepository,
            firstBuild.Id,
            firstBuild.Commit);

        bool isVmrRepository = RepositoryUrlComparer.Instance.Equals(
            firstBuild.AzureDevOpsRepository,
            BuildCommitInclusionInput.VmrRepository);

        ILocalGitRepo clone;
        if (isVmrRepository)
        {
            var remoteUris = candidateBuilds
                .Select(build => build.AzureDevOpsRepository)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var requestedRefs = candidateBuilds
                .Select(build => build.Commit)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            clone = await vmrCloneManager.PrepareVmrAsync(
                remoteUris,
                requestedRefs,
                firstBuild.Commit,
                resetToRemote: false,
                cancellationToken);
        }
        else
        {
            clone = await repositoryCloneManager.PrepareCloneAsync(
                firstBuild.AzureDevOpsRepository,
                firstBuild.Commit,
                resetToRemote: false,
                cancellationToken);
        }

        return clone;
    }

    private async Task<bool> IsCommitIncludedAsync(
        ILocalGitRepo repository,
        string sha,
        string buildCommit,
        CancellationToken cancellationToken)
    {
        var context = new CommitInclusionCheckContext(repository, sha, buildCommit);
        foreach (ICommitInclusionCheck check in _checks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await check.IsIncludedAsync(context, cancellationToken))
            {
                logger.LogInformation("Commit {commit} was included by {check}", sha, check.Name);
                return true;
            }
        }

        return false;
    }
}
