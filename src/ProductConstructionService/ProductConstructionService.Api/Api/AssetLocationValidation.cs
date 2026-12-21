// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using ProductConstructionService.Api.v2018_07_16.Models;

namespace ProductConstructionService.Api.Api;

internal static class AssetLocationValidation
{
    public const string InvalidNugetFeedLocationMessage =
        "NuGet feed locations must use HTTPS and belong to the an allowed Azure DevOps organization (or nuget.org).";

    public static bool HasDisallowedLocation(IEnumerable<AssetData>? assets)
    {
        return assets?.Any(asset => asset.Locations?.Any(location => !IsAllowed(location.Location, location.Type)) == true) == true;
    }

    public static bool IsAllowed(string? location, LocationType locationType)
    {
        if (locationType != LocationType.NugetFeed)
        {
            return true;
        }

        if (!Uri.TryCreate(location, UriKind.Absolute, out var uri) ||
            uri.Scheme != Uri.UriSchemeHttps ||
            !uri.IsDefaultPort ||
            !string.IsNullOrEmpty(uri.UserInfo))
        {
            return false;
        }

        return uri.Host.Equals("api.nuget.org", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("www.nuget.org", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("nuget.org", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.Equals("dnceng.pkgs.visualstudio.com", StringComparison.OrdinalIgnoreCase) ||
            (uri.Host.Equals("pkgs.dev.azure.com", StringComparison.OrdinalIgnoreCase) &&
                uri.AbsolutePath.StartsWith("/dnceng/", StringComparison.OrdinalIgnoreCase));
    }
}
