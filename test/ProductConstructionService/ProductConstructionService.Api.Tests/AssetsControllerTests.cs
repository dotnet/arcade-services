// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Net;
using AwesomeAssertions;
using Maestro.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ProductConstructionService.Api.Api;
using ProductConstructionService.Api.Api.v2020_02_20.Controllers;
using ProductConstructionService.Api.v2018_07_16.Models;
using ProductConstructionService.Api.v2020_02_20.Models;

namespace ProductConstructionService.Api.Tests;

[TestFixture]
public class AssetsControllerTests
{
    [TestCase("https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet/nuget/v3/index.json")]
    [TestCase("https://pkgs.dev.azure.com/dnceng/_packaging/dotnet/nuget/v3/index.json")]
    [TestCase("https://dnceng.pkgs.visualstudio.com/public/_packaging/dotnet/nuget/v3/index.json")]
    [TestCase("https://pkgs.dev.azure.com/dnceng-feeds/public/_packaging/dotnet/nuget/v3/index.json")]
    [TestCase("https://pkgs.dev.azure.com/dnceng-feeds/public/_packaging/darc-pub-dotnet-arcade-b0437974/nuget/v3/index.json")]
    [TestCase("https://api.nuget.org/v3/index.json")]
    [TestCase("https://www.nuget.org/api/v2")]
    [TestCase("https://nuget.org/api/v2")]
    [TestCase("https://PKGS.DEV.AZURE.COM/DNCENG/public/_packaging/dotnet/nuget/v3/index.json")]
    [TestCase("https://example.com/container", LocationType.Container)]
    public async Task AllowedLocationsArePersistedAsync(string location, LocationType locationType = LocationType.NugetFeed)
    {
        await using var context = CreateContext();
        var asset = new Maestro.Data.Models.Asset { Name = "Package", Version = "1.0.0", Locations = [] };
        var bulkAsset = new Maestro.Data.Models.Asset { Name = "BulkPackage", Version = "1.0.0", Locations = [] };
        context.Assets.AddRange(asset, bulkAsset);
        await context.SaveChangesAsync();
        var controller = new AssetsController(context);

        var singleResult = await controller.AddAssetLocationToAsset(asset.Id, location, locationType);
        var bulkResult = await controller.BulkAddLocations(
            [new AssetAndLocation { AssetId = bulkAsset.Id, Location = location, LocationType = locationType }]);

        singleResult.Should().BeOfType<CreatedAtRouteResult>();
        bulkResult.Should().BeOfType<StatusCodeResult>()
            .Which.StatusCode.Should().Be((int)HttpStatusCode.Created);
        context.ChangeTracker.Clear();
        var persistedAssets = await context.Assets.Include(a => a.Locations).ToListAsync();
        persistedAssets.Should().HaveCount(2);
        foreach (var persistedAsset in persistedAssets)
        {
            persistedAsset.Locations.Should().ContainSingle()
                .Which.Should().Match<Maestro.Data.Models.AssetLocation>(l =>
                    l.Location == location && l.Type == (Maestro.Data.Models.LocationType)locationType);
        }
    }

    [TestCase("https://pkgs.dev.azure.com/dnceng-other/public/_packaging/feed/nuget/v3/index.json")]
    [TestCase("https://pkgs.dev.azure.com/dnceng-feeds-other/public/_packaging/feed/nuget/v3/index.json")]
    [TestCase("https://pkgs.dev.azure.com/other/public/_packaging/feed/nuget/v3/index.json")]
    [TestCase("https://other.pkgs.visualstudio.com/public/_packaging/feed/nuget/v3/index.json")]
    [TestCase("https://api.nuget.org.example.com/v3/index.json")]
    [TestCase("https://dnceng.pkgs.visualstudio.com.example.com/feed")]
    [TestCase("https://pkgs.dev.azure.com.example.com/dnceng/feed")]
    [TestCase("https://api.nuget.org@example.com/v3/index.json")]
    [TestCase("https://example.com@api.nuget.org/v3/index.json")]
    [TestCase("https://example.com/dnceng/feed")]
    [TestCase("http://api.nuget.org/v3/index.json")]
    [TestCase("https://api.nuget.org:8080/v3/index.json")]
    [TestCase("https://pkgs.dev.azure.com/other/../other/dnceng/feed")]
    [TestCase("/dnceng/feed")]
    [TestCase("")]
    [TestCase(null)]
    public async Task DisallowedNugetFeedsRejectEntireRequestAsync(string location)
    {
        await using var context = CreateContext();
        var asset = new Maestro.Data.Models.Asset { Name = "Package", Version = "1.0.0", Locations = [] };
        context.Assets.Add(asset);
        await context.SaveChangesAsync();
        var controller = new AssetsController(context);

        var singleResult = await controller.AddAssetLocationToAsset(asset.Id, location, LocationType.NugetFeed);
        var bulkResult = await controller.BulkAddLocations(
        [
            new AssetAndLocation
            {
                AssetId = asset.Id,
                Location = "https://api.nuget.org/v3/index.json",
                LocationType = LocationType.NugetFeed
            },
            new AssetAndLocation { AssetId = asset.Id, Location = location, LocationType = LocationType.NugetFeed }
        ]);

        foreach (var result in new[] { singleResult, bulkResult })
        {
            result.Should().BeOfType<BadRequestObjectResult>()
                .Which.Value.Should().BeOfType<ApiError>()
                .Which.Message.Should().Contain("belong to the an allowed");
        }
        asset.Locations.Should().BeEmpty();
        context.ChangeTracker.HasChanges().Should().BeFalse();
        context.ChangeTracker.Clear();
        (await context.AssetLocations.CountAsync()).Should().Be(0);
    }

    private static BuildAssetRegistryContext CreateContext() =>
        new(new DbContextOptionsBuilder<BuildAssetRegistryContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString())
            .Options);
}
