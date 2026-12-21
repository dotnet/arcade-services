// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using AwesomeAssertions;
using Maestro.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.DotNet.Box.WorkItems;
using Microsoft.DotNet.DarcLib;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Internal;
using Moq;
using ProductConstructionService.Api.Api;
using ProductConstructionService.Api.v2018_07_16.Models;
using ProductConstructionService.DependencyFlow.WorkItems;
using Api2018 = ProductConstructionService.Api.Api.v2018_07_16.Controllers;
using Api2019 = ProductConstructionService.Api.Api.v2019_01_16.Controllers;
using Api2020 = ProductConstructionService.Api.Api.v2020_02_20.Controllers;
using BuildData2019 = ProductConstructionService.Api.v2019_01_16.Models.BuildData;
using BuildData2020 = ProductConstructionService.Api.v2020_02_20.Models.BuildData;

namespace ProductConstructionService.Api.Tests;

[TestFixture]
public class BuildAssetLocationTests
{
    private const string AllowedFeed = "https://api.nuget.org/v3/index.json";
    private const string DisallowedFeed = "https://pkgs.dev.azure.com/another-org/_packaging/feed/nuget/v3/index.json";
    private const string ContainerLocation = "https://example.com/container";
    private const string Repository = "https://github.com/dotnet/example";
    private const string CommitSha = "fake-commit";
    private const string BuildNumber = "1.0";

    [TestCase("2018-07-16")]
    [TestCase("2019-01-16")]
    [TestCase("2020-02-20")]
    public async Task CreateBuildRejectsDisallowedFeedWithoutSavingAsync(string apiVersion)
    {
        await using var context = CreateContext();
        List<AssetData> assets =
        [
            new() { Name = "AllowedPackage", Version = "1.0.0", Locations = [new() { Location = AllowedFeed, Type = LocationType.NugetFeed }] },
            new() { Name = "RejectedPackage", Version = "1.0.0", Locations = [new() { Location = DisallowedFeed, Type = LocationType.NugetFeed }] },
        ];

        IActionResult result = apiVersion switch
        {
            "2018-07-16" => await new Api2018.BuildsController(context).Create(new BuildData
            {
                Repository = Repository,
                Commit = CommitSha,
                BuildNumber = BuildNumber,
                Assets = assets,
            }),
            "2019-01-16" => await new Api2019.BuildsController(context, Mock.Of<ISystemClock>()).Create(new BuildData2019
            {
                AzureDevOpsRepository = Repository,
                Commit = CommitSha,
                AzureDevOpsBuildNumber = BuildNumber,
                Assets = assets,
            }),
            "2020-02-20" => await CreateV2020BuildAsync(context, assets),
            _ => throw new ArgumentOutOfRangeException(nameof(apiVersion), apiVersion, null),
        };

        result.Should().BeOfType<BadRequestObjectResult>()
            .Which.Value.Should().BeOfType<ApiError>()
            .Which.Message.Should().Contain("NuGet feed locations");
        context.ChangeTracker.HasChanges().Should().BeFalse();
        (await context.Builds.AnyAsync()).Should().BeFalse();
        (await context.AssetLocations.AnyAsync()).Should().BeFalse();
    }

    [Test]
    public async Task CreateBuildPersistsAllowedFeedAndContainerLocationsAsync()
    {
        await using var context = CreateContext();
        List<AssetData> assets =
        [
            new()
            {
                Name = "Package",
                Version = "1.0.0",
                Locations =
                [
                    new() { Location = AllowedFeed, Type = LocationType.NugetFeed },
                    new() { Location = ContainerLocation, Type = LocationType.Container },
                ],
            },
            new() { Name = "PackageWithoutLocations", Version = "1.0.0" },
        ];

        var result = await CreateV2020BuildAsync(context, assets);

        result.Should().BeOfType<CreatedAtRouteResult>();
        var locations = await context.AssetLocations.Select(location => location.Location).ToListAsync();
        locations.Should().BeEquivalentTo(new[] { AllowedFeed, ContainerLocation });
    }

    private static Task<IActionResult> CreateV2020BuildAsync(BuildAssetRegistryContext context, List<AssetData> assets)
    {
        var producerFactory = new Mock<IWorkItemProducerFactory>();
        producerFactory.Setup(factory => factory.CreateProducer<BuildCoherencyInfoWorkItem>(false))
            .Returns(Mock.Of<IWorkItemProducer<BuildCoherencyInfoWorkItem>>());
        var controller = new Api2020.BuildsController(context, Mock.Of<ISystemClock>(), Mock.Of<IRemoteFactory>(), producerFactory.Object);

        return controller.Create(new BuildData2020
        {
            Commit = CommitSha,
            AzureDevOpsAccount = "dnceng",
            AzureDevOpsProject = "public",
            AzureDevOpsRepository = Repository,
            AzureDevOpsBuildNumber = BuildNumber,
            AzureDevOpsBranch = "main",
            Assets = assets,
        });
    }

    private static BuildAssetRegistryContext CreateContext() =>
        new(new DbContextOptionsBuilder<BuildAssetRegistryContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
}
