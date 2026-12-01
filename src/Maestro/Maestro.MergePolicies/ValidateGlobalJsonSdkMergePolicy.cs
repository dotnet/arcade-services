// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Maestro.MergePolicyEvaluation;
using Microsoft.DotNet.DarcLib;
using Microsoft.DotNet.DarcLib.Helpers;
using Microsoft.DotNet.DarcLib.Models.Darc;

#nullable enable
namespace Maestro.MergePolicies;

public class ValidateGlobalJsonSdkMergePolicy : MergePolicy
{
    public override string Name => "GlobalJsonSdk";

    public override string DisplayName => "Flow-managed MSBuild SDK Validation Merge Policy";

    public override async Task<MergePolicyEvaluationResult> EvaluateAsync(PullRequestUpdateSummary pr, IRemote remote)
    {
        if (pr.CodeFlowDirection == CodeFlowDirection.ForwardFlow)
        {
            return SucceedDecisively($"{DisplayName}: Skipped for forward-flow PRs");
        }

        string globalJsonPath = VersionFiles.GlobalJson;
        string versionDetailsPath = VersionFiles.VersionDetailsXml;

        string globalJsonContent;
        try
        {
            globalJsonContent = await remote.GetFileContentsAsync(globalJsonPath, pr.TargetRepoUrl, pr.HeadBranch);
        }
        catch (DependencyFileNotFoundException)
        {
            return FailDecisively(
                $"#### ❌ {DisplayName}: Validation Failed",
                $"The `{globalJsonPath}` file was not found in the PR branch, so flow-managed SDK versions could not be validated.");
        }
        catch
        {
            return FailTransiently($"Failed to evaluate {DisplayName}", $"An error occurred while reading `{globalJsonPath}`.");
        }

        IEnumerable<DependencyDetail> dependencies;
        try
        {
            dependencies = await remote.GetDependenciesAsync(pr.TargetRepoUrl, pr.HeadBranch);
        }
        catch (DependencyFileNotFoundException)
        {
            return FailDecisively(
                $"#### ❌ {DisplayName}: Validation Failed",
                $"The `{versionDetailsPath}` file was not found. Add the flow-managed SDK dependency entries there.");
        }
        catch
        {
            return FailTransiently($"Failed to evaluate {DisplayName}", $"An error occurred while reading `{versionDetailsPath}`.");
        }

        JsonDocument globalJsonDocument;
        try
        {
            globalJsonDocument = JsonDocument.Parse(globalJsonContent);
        }
        catch (JsonException)
        {
            return FailDecisively(
                $"#### ❌ {DisplayName}: Validation Failed",
                $"Could not parse `{globalJsonPath}`. Ensure the file contains valid JSON before merging.");
        }

        using (globalJsonDocument)
        {
            JsonElement globalJson = globalJsonDocument.RootElement;
            if (!globalJson.TryGetProperty("msbuild-sdks", out JsonElement msbuildSdksToken))
            {
                return SucceedDecisively($"{DisplayName}: All validation checks passed");
            }

            if (msbuildSdksToken.ValueKind != JsonValueKind.Object)
            {
                return FailDecisively(
                    $"#### ❌ {DisplayName}: Validation Failed",
                    $"The `msbuild-sdks` entry in `{globalJsonPath}` must be a JSON object.");
            }

            List<string> validationErrors = [];
            foreach (JsonProperty sdkEntry in msbuildSdksToken.EnumerateObject())
            {
                if (!DependencyFileManager.KnownFlowManagedMsBuildSdkNames.Contains(sdkEntry.Name))
                {
                    continue;
                }

                if (sdkEntry.Value.ValueKind != JsonValueKind.String)
                {
                    validationErrors.Add($"- `{sdkEntry.Name}` must have a string version in `{globalJsonPath}`.");
                    continue;
                }

                string globalJsonVersion = sdkEntry.Value.GetString()!;
                DependencyDetail? dependency = dependencies.FirstOrDefault(d =>
                    d.Name.Equals(sdkEntry.Name, StringComparison.OrdinalIgnoreCase));

                if (dependency == null)
                {
                    validationErrors.Add(
                        $"- `{sdkEntry.Name}` is set to `{globalJsonVersion}` in `{globalJsonPath}`, but is missing from `{versionDetailsPath}`. Add a `<Dependency Name=\"{sdkEntry.Name}\" Version=\"{globalJsonVersion}\">` entry.");
                }
                else if (!dependency.Pinned && !string.Equals(globalJsonVersion, dependency.Version, StringComparison.Ordinal))
                {
                    validationErrors.Add(
                        $"- `{sdkEntry.Name}` is `{globalJsonVersion}` in `{globalJsonPath}` but `{dependency.Version}` in `{versionDetailsPath}`. Update the entries so their versions match.");
                }
            }

            if (validationErrors.Count > 0)
            {
                string message = $"Flow-managed MSBuild SDK versions must be represented consistently in `{globalJsonPath}` and `{versionDetailsPath}`:{Environment.NewLine}{Environment.NewLine}{string.Join(Environment.NewLine, validationErrors)}";
                return FailDecisively($"#### ❌ {DisplayName}: Validation Failed", message);
            }

            return SucceedDecisively($"{DisplayName}: All validation checks passed");
        }
    }
}