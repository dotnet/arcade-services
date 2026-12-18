// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Linq;
using AwesomeAssertions;
using Microsoft.DotNet.DarcLib.BuildCommitInclusion;
using NUnit.Framework;
using static Microsoft.DotNet.DarcLib.Tests.BuildCommitInclusion.BuildCommitInclusionTestData;

namespace Microsoft.DotNet.DarcLib.Tests.BuildCommitInclusion;

[TestFixture]
public class BuildGraphTraversalTests
{
    [Test]
    public void MatchesRootAndLegacyAzureDevOpsUrls()
    {
        var root = CreateBuild(30, LegacyTargetRepository);

        var result = BuildGraphTraversal.GetCandidateBuilds(30, [root], [TargetRepository], BuildCommitInclusionOptions.Default);

        result[TargetRepository].Should().Equal(root);
    }

    [Test]
    public void ReturnsMatchingBuildsInBfsOrderAcrossProductAndToolsetEdges()
    {
        var root = CreateBuild(1, RootRepository, dependencies: [Product(2), Toolset(3)]);
        var intermediate = CreateBuild(2, RootRepository, dependencies: [Product(4)]);
        var shallowToolset = CreateBuild(3, TargetRepository, commit: "1111111");
        var deepProduct = CreateBuild(4, TargetRepository, commit: "2222222");

        var result = BuildGraphTraversal.GetCandidateBuilds(
            1,
            [root, intermediate, shallowToolset, deepProduct],
            [TargetRepository],
            BuildCommitInclusionOptions.Default);

        result[TargetRepository].Select(build => build.Id).Should().Equal(3, 4);
    }

    [Test]
    public void ReturnsSameRepositoryAtMultipleLevelsInBfsOrder()
    {
        var vmr2xx = CreateBuild(200, VmrRepository, commit: "2222222", dependencies: [Product(100)]);
        var vmr1xx = CreateBuild(100, VmrRepository, commit: "1111111");

        var result = BuildGraphTraversal.GetCandidateBuilds(
            200,
            [vmr2xx, vmr1xx],
            [VmrRepository],
            BuildCommitInclusionOptions.Default);

        result[VmrRepository].Select(build => build.Id).Should().Equal(200, 100);
    }

    [Test]
    public void DeduplicatesBuildsWithSameRepositoryAndCommitKeepingFirstInBfsOrder()
    {
        var root = CreateBuild(50, RootRepository, dependencies: [Product(30), Product(20)]);
        var first = CreateBuild(30, TargetRepository, commit: BuildCommit);
        var duplicate = CreateBuild(20, LegacyTargetRepository, commit: BuildCommit.ToUpperInvariant());

        var result = BuildGraphTraversal.GetCandidateBuilds(
            50,
            [root, first, duplicate],
            [TargetRepository],
            BuildCommitInclusionOptions.Default);

        result[TargetRepository].Should().Equal(first);
    }

    [Test]
    public void HandlesCyclesAndSharedNodesWithoutDuplicatingBuilds()
    {
        var root = CreateBuild(1, RootRepository, dependencies: [Product(2), Product(3)]);
        var left = CreateBuild(2, RootRepository, dependencies: [Product(4)]);
        var right = CreateBuild(3, RootRepository, dependencies: [Product(4), Product(1)]);
        var leaf = CreateBuild(4, TargetRepository, dependencies: [Product(2)]);

        var result = BuildGraphTraversal.GetCandidateBuilds(
            1,
            [root, left, right, leaf],
            [TargetRepository],
            BuildCommitInclusionOptions.Default);

        result[TargetRepository].Should().Equal(leaf);
    }

    [Test]
    public void SkipsReleasedBuildsAndBuildsWithoutAzureDevOpsRepositoryByDefault()
    {
        var root = CreateBuild(1, RootRepository, dependencies: [Product(2), Product(4)]);
        var released = CreateBuild(2, RootRepository, released: true, dependencies: [Product(3)]);
        var underReleased = CreateBuild(3, TargetRepository);
        var onlyGitHub = CreateBuild(4, repository: null);
        onlyGitHub.GitHubRepository = TargetRepository;

        var result = BuildGraphTraversal.GetCandidateBuilds(
            1,
            [root, released, underReleased, onlyGitHub],
            [TargetRepository],
            BuildCommitInclusionOptions.Default);

        result[TargetRepository].Should().BeEmpty();
    }

    [Test]
    public void IncludesReleasedBuildsWithinMaxAgeAndPrunesOlderBuildsWithTheirSubtrees()
    {
        var rootDate = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var root = CreateBuild(1, RootRepository, released: true, dateProduced: rootDate, dependencies: [Product(2), Product(3)]);
        var recentReleased = CreateBuild(2, TargetRepository, commit: "1111111", released: true, dateProduced: rootDate.AddDays(-30));
        var tooOldReleased = CreateBuild(3, TargetRepository, commit: "2222222", released: true, dateProduced: rootDate.AddDays(-61), dependencies: [Product(4)]);
        var underTooOld = CreateBuild(4, TargetRepository, commit: "3333333", released: true, dateProduced: rootDate.AddDays(-10));
        var options = new BuildCommitInclusionOptions(IncludeReleased: true, ReleasedBuildMaxAge: TimeSpan.FromDays(60));

        var result = BuildGraphTraversal.GetCandidateBuilds(
            1,
            [root, recentReleased, tooOldReleased, underTooOld],
            [TargetRepository],
            options);

        result[TargetRepository].Should().Equal(recentReleased);
    }
}
