// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;

#nullable enable
namespace Microsoft.DotNet.DarcLib.BuildCommitInclusion;

public record RepositoryCommit(string Repository, string Sha);

public record BuildCommitInclusionOptions(
    bool IncludeReleased = false,
    TimeSpan? ReleasedBuildMaxAge = null)
{
    public static readonly TimeSpan DefaultReleasedBuildMaxAge = TimeSpan.FromDays(90);

    public static BuildCommitInclusionOptions Default { get; } = new();
}

public record BuildCommitInclusionResult(
    int BuildId,
    IReadOnlyList<RepositoryInclusionResult> Repositories);

public record RepositoryInclusionResult(
    string Repository,
    RepositoryInclusionStatus Status,
    IReadOnlyList<CommitInclusionResult> Commits);

public record CommitInclusionResult(
    string Sha,
    CommitInclusionStatus Status,
    int? MatchedBuildId = null,
    string? MatchedCommit = null);

public enum RepositoryInclusionStatus
{
    Resolved,
    RepositoryNotInBuild,
}

public enum CommitInclusionStatus
{
    Included,
    NotIncluded,
    CommitNotFound,
    NotChecked,
}
