// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using AwesomeAssertions;
using Microsoft.DotNet.DarcLib.BuildCommitInclusion;
using NUnit.Framework;
using static Microsoft.DotNet.DarcLib.Tests.BuildCommitInclusion.BuildCommitInclusionTestData;

namespace Microsoft.DotNet.DarcLib.Tests.BuildCommitInclusion;

[TestFixture]
public class BuildCommitInclusionInputTests
{
    [Test]
    public void NormalizesUrlsAndShasAndRemovesDuplicatePairs()
    {
        var build = CreateBuild(1);
        RepositoryCommit[] commits =
        [
            new(" HTTPS://dnceng@dnceng.visualstudio.com/Internal/_git/DOTNET-RUNTIME.git/ ", " ABCDEF1 "),
            new(TargetRepository, "abcdef1"),
            new(TargetRepository.ToUpperInvariant(), "1234567"),
        ];

        var result = BuildCommitInclusionInput.NormalizeAndValidate(1, build, commits, BuildCommitInclusionOptions.Default);

        result.Should().Equal(
            new RepositoryCommit(TargetRepository, "abcdef1"),
            new RepositoryCommit(TargetRepository, "1234567"));
    }

    [Test]
    public void ReportsAllInvalidCommitInputs()
    {
        var build = CreateBuild(42);
        RepositoryCommit[] commits =
        [
            new("https://github.com/dotnet/runtime", "--bad"),
            new(TargetRepository, "123"),
        ];

        Action action = () => BuildCommitInclusionInput.NormalizeAndValidate(42, build, commits, BuildCommitInclusionOptions.Default);

        action.Should().Throw<DarcException>()
            .WithMessage("*Commit 1: repository must be an Azure DevOps URL*")
            .WithMessage("*Commit 1: SHA must contain 7 to 40 hexadecimal characters*")
            .WithMessage("*Commit 2: SHA must contain 7 to 40 hexadecimal characters*");
    }

    [Test]
    public void RejectsAnEmptyCommitListAndABuildWithoutAnAzureDevOpsRepository()
    {
        var build = CreateBuild(1, repository: null);

        Action action = () => BuildCommitInclusionInput.NormalizeAndValidate(1, build, [], BuildCommitInclusionOptions.Default);

        action.Should().Throw<DarcException>()
            .WithMessage("*At least one repository commit must be provided*")
            .WithMessage("*Build 1 does not have an Azure DevOps repository*");
    }

    [Test]
    public void RejectsReleasedBuildWhenIncludeReleasedIsFalse()
    {
        var build = CreateBuild(1, released: true);

        Action action = () => BuildCommitInclusionInput.NormalizeAndValidate(
            1, build, [new RepositoryCommit(TargetRepository, RequestedCommit)], BuildCommitInclusionOptions.Default);

        action.Should().Throw<DarcException>().WithMessage("*Released build 1 cannot be checked*");
    }

    [Test]
    public void AcceptsReleasedBuildWhenIncludeReleasedIsTrue()
    {
        var build = CreateBuild(1, released: true);
        var options = new BuildCommitInclusionOptions(IncludeReleased: true);

        var result = BuildCommitInclusionInput.NormalizeAndValidate(
            1, build, [new RepositoryCommit(TargetRepository, RequestedCommit)], options);

        result.Should().ContainSingle();
    }

    [Test]
    public void RejectsReleasedBuildMaxAgeWithoutIncludeReleasedOrWhenNonPositive()
    {
        var build = CreateBuild(1);
        var withoutFlag = new BuildCommitInclusionOptions(IncludeReleased: false, ReleasedBuildMaxAge: TimeSpan.FromDays(30));
        var nonPositive = new BuildCommitInclusionOptions(IncludeReleased: true, ReleasedBuildMaxAge: TimeSpan.Zero);

        Action withoutFlagAction = () => BuildCommitInclusionInput.NormalizeAndValidate(
            1, build, [new RepositoryCommit(TargetRepository, RequestedCommit)], withoutFlag);
        Action nonPositiveAction = () => BuildCommitInclusionInput.NormalizeAndValidate(
            1, build, [new RepositoryCommit(TargetRepository, RequestedCommit)], nonPositive);

        withoutFlagAction.Should().Throw<DarcException>()
            .WithMessage("*Released build max age cannot be specified unless released builds are enabled*");
        nonPositiveAction.Should().Throw<DarcException>()
            .WithMessage("*Released build max age must be greater than zero*");
    }

    [Test]
    public void AllowsCheckingNonVmrRepositoriesAgainstAVmrBuild()
    {
        var build = CreateBuild(1, VmrRepository);

        var result = BuildCommitInclusionInput.NormalizeAndValidate(
            1, build, [new RepositoryCommit(TargetRepository, RequestedCommit)], BuildCommitInclusionOptions.Default);

        result.Should().ContainSingle();
    }
}
