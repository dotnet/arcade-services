// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.DotNet.ProductConstructionService.Client.Models;

#nullable enable
namespace Microsoft.DotNet.DarcLib.BuildCommitInclusion;

internal static class BuildGraphTraversal
{
    public static IReadOnlyDictionary<string, IReadOnlyList<Build>> GetCandidateBuilds(
        int rootBuildId,
        IReadOnlyCollection<Build> graph,
        IReadOnlyCollection<string> repositories,
        BuildCommitInclusionOptions options)
    {
        var buildsById = graph.ToDictionary(build => build.Id);
        Build root = buildsById.GetValueOrDefault(rootBuildId)
            ?? throw new DarcException($"Build graph does not contain root build {rootBuildId}.");

        List<Build> reachableBuilds = GetReachableBuildsInBfsOrder(root, buildsById, options);
        var distinctRepositories = repositories.Distinct(RepositoryUrlComparer.Instance);

        Dictionary<string, IReadOnlyList<Build>> result = new(RepositoryUrlComparer.Instance);
        foreach (string repository in distinctRepositories)
        {
            result[repository] = GetCandidateBuildsForRepository(repository, reachableBuilds);
        }

        return result;
    }

    private static List<Build> GetReachableBuildsInBfsOrder(
        Build root,
        Dictionary<int, Build> buildsById,
        BuildCommitInclusionOptions options)
    {
        List<Build> reachableBuilds = [];
        HashSet<int> visited = [];
        Queue<Build> pending = new();
        pending.Enqueue(root);

        DateTimeOffset? minDateProduced = options.IncludeReleased
            ? root.DateProduced - (options.ReleasedBuildMaxAge ?? BuildCommitInclusionOptions.DefaultReleasedBuildMaxAge)
            : null;

        while (pending.TryDequeue(out Build? build))
        {
            if (!visited.Add(build.Id))
            {
                continue;
            }

            if (!options.IncludeReleased && build.Released)
            {
                continue;
            }

            if (minDateProduced is not null && build.DateProduced < minDateProduced.Value)
            {
                continue;
            }

            reachableBuilds.Add(build);

            var dependencies = build.Dependencies
                ?? throw new DarcException($"Build {build.Id} has no dependency data in the build graph.");

            foreach (BuildRef dependency in dependencies)
            {
                Build dependencyBuild = buildsById.GetValueOrDefault(dependency.BuildId)
                    ?? throw new DarcException($"Build {build.Id} references missing build {dependency.BuildId} in the build graph.");
                pending.Enqueue(dependencyBuild);
            }
        }

        return reachableBuilds;
    }

    private static IReadOnlyList<Build> GetCandidateBuildsForRepository(string repository, List<Build> reachableBuilds)
    {
        List<Build> candidates = [];
        HashSet<string> seenCommits = new(StringComparer.OrdinalIgnoreCase);

        foreach (Build build in reachableBuilds)
        {
            if (!BelongsToRepository(build, repository))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(build.Commit))
            {
                throw new DarcException($"Build {build.Id} has no commit.");
            }

            if (seenCommits.Add(build.Commit))
            {
                candidates.Add(build);
            }
        }

        return candidates;
    }

    private static bool BelongsToRepository(Build build, string repository)
        => !string.IsNullOrWhiteSpace(build.AzureDevOpsRepository)
            && RepositoryUrlComparer.Instance.Equals(build.AzureDevOpsRepository, repository);
}
