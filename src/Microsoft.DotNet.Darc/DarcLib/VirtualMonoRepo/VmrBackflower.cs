// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LibGit2Sharp;
using Microsoft.DotNet.Box.Common;
using Microsoft.DotNet.DarcLib.Helpers;
using Microsoft.DotNet.DarcLib.Models.VirtualMonoRepo;
using Microsoft.DotNet.ProductConstructionService.Client.Models;
using Microsoft.Extensions.Logging;

#nullable enable
namespace Microsoft.DotNet.DarcLib.VirtualMonoRepo;

public interface IVmrBackFlower : IVmrCodeFlower
{
    /// <summary>
    /// Flows backward the code from the VMR to the target branch of a product repo.
    /// This overload is used in the context of the darc CLI.
    /// </summary>
    /// <param name="mapping">Mapping to flow</param>
    /// <param name="targetRepo">Local checkout of the repository</param>
    /// <param name="buildToFlow">Build to flow</param>
    /// <param name="excludedAssets">Assets to exclude from the dependency flow</param>
    /// <param name="targetBranch">Target branch to create the PR against. If target branch does not exist, it is created off of this branch</param>
    /// <param name="headBranch">New/existing branch to make the changes on</param>
    /// <param name="forceUpdate">Apply updates always, even when no or non-meaningful changes only are flown</param>
    /// <param name="unsafeFlow">If true, ignores non-linear flow errors (flowing from a different branch etc)</param>
    /// <param name="maxRecreationFallbackAttempts">Maximum number of codeflow rewind attempts, or <see langword="null"/> for no limit</param>
    Task<CodeFlowResult> FlowBackAsync(
        string mapping,
        NativePath targetRepo,
        Build buildToFlow,
        IReadOnlyCollection<string>? excludedAssets,
        string targetBranch,
        string headBranch,
        bool forceUpdate,
        bool unsafeFlow,
        CancellationToken cancellationToken = default,
        int? maxRecreationFallbackAttempts = 50);
}

public class VmrBackFlower : VmrCodeFlower, IVmrBackFlower
{
    private readonly IVmrInfo _vmrInfo;
    private readonly ISourceManifest _sourceManifest;
    private readonly IVmrDependencyTracker _dependencyTracker;
    private readonly IVmrCloneManager _vmrCloneManager;
    private readonly IRepositoryCloneManager _repositoryCloneManager;
    private readonly ILocalGitClient _localGitClient;
    private readonly ILocalGitRepoFactory _localGitRepoFactory;
    private readonly IVmrPatchHandler _vmrPatchHandler;
    private readonly IWorkBranchFactory _workBranchFactory;
    private readonly IBackflowConflictResolver _conflictResolver;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger<VmrCodeFlower> _logger;

    public VmrBackFlower(
            IVmrInfo vmrInfo,
            ISourceManifest sourceManifest,
            IVmrDependencyTracker dependencyTracker,
            IVmrCloneManager vmrCloneManager,
            IRepositoryCloneManager repositoryCloneManager,
            ILocalGitClient localGitClient,
            ILocalGitRepoFactory localGitRepoFactory,
            IVersionDetailsParser versionDetailsParser,
            IVmrPatchHandler vmrPatchHandler,
            IWorkBranchFactory workBranchFactory,
            IBackflowConflictResolver versionFileConflictResolver,
            IFileSystem fileSystem,
            IBasicBarClient barClient,
            ICommentCollector commentCollector,
            ILogger<VmrCodeFlower> logger)
        : base(vmrInfo, sourceManifest, dependencyTracker, localGitClient, localGitRepoFactory, versionDetailsParser, fileSystem, commentCollector, logger)
    {
        _vmrInfo = vmrInfo;
        _sourceManifest = sourceManifest;
        _dependencyTracker = dependencyTracker;
        _vmrCloneManager = vmrCloneManager;
        _repositoryCloneManager = repositoryCloneManager;
        _localGitClient = localGitClient;
        _localGitRepoFactory = localGitRepoFactory;
        _vmrPatchHandler = vmrPatchHandler;
        _workBranchFactory = workBranchFactory;
        _conflictResolver = versionFileConflictResolver;
        _fileSystem = fileSystem;
        _logger = logger;
    }

    public async Task<CodeFlowResult> FlowBackAsync(
        string mappingName,
        NativePath targetRepoPath,
        Build build,
        IReadOnlyCollection<string>? excludedAssets,
        string targetBranch,
        string headBranch,
        bool forceUpdate,
        bool unsafeFlow,
        CancellationToken cancellationToken = default,
        int? maxRecreationFallbackAttempts = 50)
    {
        (bool headBranchExisted, SourceMapping mapping, LastFlows lastFlows, ILocalGitRepo targetRepo) = await PrepareVmrAndRepo(
            mappingName,
            build,
            targetBranch,
            headBranch,
            targetRepoPath,
            additionalTargetRemotes: [],
            unsafeFlow,
            cancellationToken);

        return await FlowBackAsync(
            new CodeflowOptions(
                mapping,
                new Backflow(build.Commit, lastFlows.LastFlow.RepoSha),
                targetBranch,
                headBranch,
                build,
                excludedAssets,
                KeepConflicts: true,
                forceUpdate,
                unsafeFlow,
                UseRecreationFallback: true,
                MaxRecreationFallbackAttempts: maxRecreationFallbackAttempts),
            targetRepo,
            lastFlows,
            headBranchExisted,
            cancellationToken);
    }

    protected async Task<CodeFlowResult> FlowBackAsync(
        CodeflowOptions codeflowOptions,
        ILocalGitRepo targetRepo,
        LastFlows lastFlows,
        bool headBranchExisted,
        CancellationToken cancellationToken)
    {

        // We need to check if the commit we'd backflow won't try to override the target repo branch with a different one,
        // to do this we need to check if the last forward flow repo sha is ancestor to the current backflow repo sha
        // if it is, we can continue with the unsafe flow, if it's not, that means we'll try to overwrite the branch contents
        // with a different branch
        var targetRepoHeadBranchSha = await targetRepo.GetShaForRefAsync(codeflowOptions.TargetBranch);
        if (!await targetRepo.IsAncestorCommit(lastFlows.LastForwardFlow.RepoSha, targetRepoHeadBranchSha))
        {
            throw new BackflowNonContinuableNonLinearCodeflowException(codeflowOptions.Build.Commit, lastFlows.LastForwardFlow.RepoSha, targetRepoHeadBranchSha);
        }

        CodeFlowResult result = await FlowCodeAsync(
            codeflowOptions,
            lastFlows,
            targetRepo,
            headBranchExisted,
            cancellationToken);

        await CommentIncludedPRs(
            _localGitRepoFactory.Create(_vmrInfo.VmrPath),
            lastFlows.LastBackFlow?.VmrSha ?? Constants.EmptyGitObject,
            codeflowOptions.Build.Commit,
            codeflowOptions.Build.GetRepository(),
            "VMR PRs included in this codeflow update:",
            pathFilter: VmrInfo.GetRelativeRepoSourcesPath(codeflowOptions.Mapping.Name),
            cancellationToken);

        // When we recreated a previous flow, it becomes the crossing flow as it was another flow
        // leading into the same target branch. This will help us identify gradual changes and iterate on them
        LastFlows lastFlowsAfterRecreation = lastFlows;
        if (codeflowOptions.KeepConflicts && lastFlows.CrossingFlow == null && result.RecreatedPreviousFlows)
        {
            lastFlowsAfterRecreation = lastFlows with
            {
                CrossingFlow = lastFlows.LastBackFlow,
            };
        }

        VersionFileUpdateResult mergeResult = await _conflictResolver.TryMergingBranchAndUpdateDependencies(
            codeflowOptions,
            lastFlowsAfterRecreation,
            targetRepo,
            headBranchExisted,
            cancellationToken);

        return result with
        {
            ConflictedFiles = mergeResult.ConflictedFiles,
            DependencyUpdates = mergeResult.DependencyUpdates,
            HadUpdates = result.HadUpdates || mergeResult.DependencyUpdates.Count > 0 || mergeResult.HasToolsetUpdates,
            RepoPath = targetRepo.Path,
        };
    }

    /// <summary>
    /// Detects submodule changes that happened in the VMR (via <c>darc vmr reset-submodule</c>) and stages them
    /// into the target repo during backflow. A submodule is considered changed when its SHA or URL in the current
    /// source manifest differs from the source manifest at the last flow. When the SHA changes, the submodule
    /// pointer in the git tree is updated; when the URL changes, the <c>.gitmodules</c> file is updated.
    /// </summary>
    private async Task TryBackflowSubmodulesAsync(
        CodeflowOptions codeflowOptions,
        LastFlows lastFlows,
        ILocalGitRepo targetRepo,
        CancellationToken cancellationToken)
    {
        var submodulePrefix = codeflowOptions.Mapping.Name + '/';

        var currentSubmodules = _sourceManifest.GetSubmodulesForMapping(codeflowOptions.Mapping.Name).ToList();

        if (currentSubmodules.Count == 0)
        {
            return;
        }

        var vmr = _localGitRepoFactory.Create(_vmrInfo.VmrPath);
        string? previousManifestContents = await vmr.GetFileFromGitAsync(
            VmrInfo.DefaultRelativeSourceManifestPath,
            lastFlows.LastFlow.VmrSha);
        SourceManifest previousManifest = previousManifestContents == null
            ? new SourceManifest([], [])
            : SourceManifest.FromJson(previousManifestContents);
        var updatedSubmodules = GetUpdatedSubmodules(
            _sourceManifest,
            previousManifest,
            codeflowOptions.Mapping.Name);

        if (updatedSubmodules.Count == 0)
        {
            return;
        }

        var previousSubmodules = previousManifest
            .GetSubmodulesForMapping(codeflowOptions.Mapping.Name)
            .ToDictionary(submodule => submodule.Path, StringComparer.Ordinal);
        List<GitSubmoduleInfo> targetSubmodules = await targetRepo.GetGitSubmodulesAsync("HEAD");

        foreach (var submodule in updatedSubmodules)
        {
            var repoRelativePath = submodule.Path.Substring(submodulePrefix.Length);
            previousSubmodules.TryGetValue(submodule.Path, out ISourceComponent? previous);
            var target = targetSubmodules.FirstOrDefault(s => s.Path == repoRelativePath);

            if (previous == null)
            {
                _logger.LogWarning(
                    "Submodule {path} was added in the VMR but backflowing new submodules is not supported - skipping",
                    submodule.Path);
                continue;
            }

            if (target == null)
            {
                _logger.LogWarning(
                    "Submodule {path} does not exist in the target repo but backflowing new submodules is not supported - skipping",
                    submodule.Path);
                continue;
            }

            // When the SHA changed, update the submodule pointer in the git tree
            if (previous.CommitSha != submodule.CommitSha)
            {
                _logger.LogInformation(
                    "Updating submodule {path} pointer from {oldSha} to {newSha}",
                    repoRelativePath,
                    previous.CommitSha,
                    submodule.CommitSha);

                await UpdateSubmodulePointerAsync(targetRepo, repoRelativePath, submodule.CommitSha, cancellationToken);
            }

            // When the URL changed, update the .gitmodules file
            if (previous.RemoteUri != submodule.RemoteUri)
            {
                _logger.LogInformation(
                    "Updating submodule {path} URL from {oldUrl} to {newUrl}",
                    repoRelativePath,
                    previous.RemoteUri,
                    submodule.RemoteUri);

                await UpdateSubmoduleUrlAsync(targetRepo, target.Name, submodule.RemoteUri, cancellationToken);
            }
        }
    }

    private static List<ISourceComponent> GetUpdatedSubmodules(
        ISourceManifest currentManifest,
        ISourceManifest previousManifest,
        string mappingName)
    {
        Dictionary<string, ISourceComponent> previousSubmodules = previousManifest
            .GetSubmodulesForMapping(mappingName)
            .ToDictionary(submodule => submodule.Path, StringComparer.Ordinal);

        return currentManifest
            .GetSubmodulesForMapping(mappingName)
            .Where(submodule =>
                !previousSubmodules.TryGetValue(submodule.Path, out ISourceComponent? previousSubmodule)
                || previousSubmodule.CommitSha != submodule.CommitSha
                || previousSubmodule.RemoteUri != submodule.RemoteUri)
            .ToList();
    }

    /// <summary>
    /// Updates a submodule gitlink pointer in the target repo's index to the given SHA.
    /// </summary>
    private async Task UpdateSubmodulePointerAsync(
        ILocalGitRepo targetRepo,
        string repoRelativePath,
        string sha,
        CancellationToken cancellationToken)
    {
        // 160000 is the git mode for a gitlink (submodule) entry
        var result = await targetRepo.ExecuteGitCommand(
            ["update-index", "--cacheinfo", $"160000,{sha},{repoRelativePath}"],
            cancellationToken);
        result.ThrowIfFailed($"Failed to update submodule pointer for {repoRelativePath} to {sha}");
    }

    /// <summary>
    /// Updates the URL of a submodule in the target repo's .gitmodules file.
    /// </summary>
    private async Task UpdateSubmoduleUrlAsync(
        ILocalGitRepo targetRepo,
        string submoduleName,
        string url,
        CancellationToken cancellationToken)
    {
        var result = await targetRepo.ExecuteGitCommand(
            ["config", "--file", ".gitmodules", $"submodule.{submoduleName}.url", url],
            cancellationToken);
        result.ThrowIfFailed($"Failed to update URL of submodule {submoduleName} in .gitmodules");

        await targetRepo.StageAsync([".gitmodules"], cancellationToken);
    }

    protected override async Task<CodeFlowResult> SameDirectionFlowAsync(
        CodeflowOptions codeflowOptions,
        LastFlows lastFlows,
        ILocalGitRepo targetRepo,
        bool headBranchExisted,
        CancellationToken cancellationToken)
    {
        var lastFlownSha = lastFlows.LastFlow.VmrSha;
        var patchName = GetPatchName(codeflowOptions.Mapping, lastFlows, codeflowOptions.CurrentFlow);

        // When flowing from the VMR, ignore all submodules
        List<VmrIngestionPatch> patches = await _vmrPatchHandler.CreatePatches(
            patchName,
            lastFlownSha,
            codeflowOptions.CurrentFlow.VmrSha,
            path: null,
            filters: GetPatchExclusions(_sourceManifest, codeflowOptions.Mapping),
            relativePaths: true,
            workingDir: _vmrInfo.GetRepoSourcesPath(codeflowOptions.Mapping),
            applicationPath: null,
            ignoreLineEndings: false,
            cancellationToken);

        if (patches.Count > 0 && patches.Any(p => _fileSystem.GetFileInfo(p.Path).Length > 0))
        {
            _logger.LogDebug("Created {count} patch(es)", patches.Count);
        }

        IWorkBranch? workBranch = null;
        if (codeflowOptions.KeepConflicts || headBranchExisted)
        {
            await targetRepo.CheckoutAsync(lastFlows.LastFlow.RepoSha);

            workBranch = await _workBranchFactory.CreateWorkBranchAsync(
                targetRepo,
                codeflowOptions.CurrentFlow.GetBranchName(),
                codeflowOptions.HeadBranch);
        }

        CodeFlowResult result;
        if (codeflowOptions.UseRecreationFallback)
        {
            result = await ApplyChangesWithRecreationFallbackAsync(
                codeflowOptions,
                lastFlows,
                targetRepo,
                headBranchExisted,
                workBranch,
                async keepConflicts => await ApplyPatchesAndCommitAsync(
                    patches,
                    lastFlows,
                    targetRepo,
                    codeflowOptions,
                    keepConflicts,
                    flowSubmodules: true,
                    cancellationToken),
                cancellationToken);
        }
        else
        {
            result = await ApplyPatchesAndCommitAsync(
                patches,
                lastFlows,
                targetRepo,
                codeflowOptions,
                codeflowOptions.KeepConflicts,
                flowSubmodules: false,
                cancellationToken);
        }

        if (workBranch != null)
        {
            if (!result.HadUpdates)
            {
                await targetRepo.CheckoutAsync(codeflowOptions.HeadBranch);
                return result;
            }

            var commitMessage = (await targetRepo.RunGitCommandAsync(["log", "-1", "--pretty=%B"], cancellationToken)).StandardOutput;

            result = result with
            {
                ConflictedFiles = await MergeWorkBranchAsync(
                    codeflowOptions,
                    targetRepo,
                    workBranch,
                    headBranchExisted,
                    commitMessage,
                    cancellationToken)
            };
        }

        return result;
    }

    private async Task<CodeFlowResult> ApplyPatchesAndCommitAsync(
        List<VmrIngestionPatch> patches,
        LastFlows lastFlows,
        ILocalGitRepo targetRepo,
        CodeflowOptions codeflowOptions,
        bool keepConflicts,
        bool flowSubmodules,
        CancellationToken cancellationToken)
    {
        var conflicts = await _vmrPatchHandler.ApplyPatches(
            patches,
            targetRepo.Path,
            removePatchAfter: true,
            keepConflicts: keepConflicts,
            cancellationToken: cancellationToken);

        if (flowSubmodules)
        {
            await TryBackflowSubmodulesAsync(codeflowOptions, lastFlows, targetRepo, cancellationToken);
        }

        var indexDiff = await targetRepo.ExecuteGitCommand(["diff-index", "--quiet", "--cached", "HEAD", "--"], cancellationToken);
        bool hadUpdates = indexDiff.ExitCode != 0;

        // We need to commit because we are on the working branch
        if (conflicts.Count == 0 && hadUpdates)
        {
            await CommitBackflow(
                codeflowOptions.CurrentFlow,
                lastFlows,
                targetRepo,
                codeflowOptions.Build,
                cancellationToken);
        }

        if (!hadUpdates)
        {
            _logger.LogInformation("There are no new changes to flow from the VMR between {sha1} and {sha2}",
                lastFlows.LastFlow.VmrSha,
                codeflowOptions.CurrentFlow.VmrSha);
        }

        return new CodeFlowResult(hadUpdates, conflicts, targetRepo.Path, []);
    }

    protected override async Task<CodeFlowResult> OppositeDirectionFlowAsync(
        CodeflowOptions codeflowOptions,
        LastFlows lastFlows,
        ILocalGitRepo targetRepo,
        bool headBranchExisted,
        CancellationToken cancellationToken)
    {
        // If the target branch did not exist, checkout the last synchronization point
        // Otherwise, check out the last flow's commit in the PR branch
        await targetRepo.CheckoutAsync(headBranchExisted && !codeflowOptions.KeepConflicts
            ? lastFlows.LastBackFlow!.RepoSha
            : lastFlows.LastFlow.RepoSha);

        IWorkBranch workBranch = await _workBranchFactory.CreateWorkBranchAsync(
            targetRepo,
            codeflowOptions.CurrentFlow.GetBranchName(),
            codeflowOptions.HeadBranch);

        // We leave the inlined submodules in the VMR
        var exclusions = GetPatchExclusions(_sourceManifest, codeflowOptions.Mapping);
        var patchName = GetPatchName(codeflowOptions.Mapping, lastFlows, codeflowOptions.CurrentFlow);

        List<VmrIngestionPatch> patches = await _vmrPatchHandler.CreatePatches(
            patchName,
            Constants.EmptyGitObject,
            codeflowOptions.CurrentFlow.VmrSha,
            path: null,
            filters: exclusions,
            relativePaths: true,
            workingDir: _vmrInfo.GetRepoSourcesPath(codeflowOptions.Mapping),
            applicationPath: null,
            ignoreLineEndings: false,
            cancellationToken);

        _logger.LogDebug("Created {count} patch(es)", patches.Count);

        // We will remove everything not-cloaked and replace it with current contents of the source repo
        // When flowing to a repo, we remove all repo files but submodules and cloaked files
        List<string> removalFilters =
        [
            .. codeflowOptions.Mapping.Include.Select(VmrPatchHandler.GetInclusionRule),
            .. codeflowOptions.Mapping.Exclude.Select(VmrPatchHandler.GetExclusionRule),
            .. exclusions,
        ];

        string[] args = ["rm", "-r", "-q", "-f"];
        if (removalFilters.Count > 0)
        {
            args = [.. args, "--", .. removalFilters];
        }
        else
        {
            args = [.. args, "."];
        }

        ProcessExecutionResult result = await targetRepo.ExecuteGitCommand(args, cancellationToken);
        result.ThrowIfFailed($"Failed to remove files from {targetRepo}");

        // Now we insert the VMR files
        await _vmrPatchHandler.ApplyPatches(
            patches,
            targetRepo.Path,
            removePatchAfter: true,
            keepConflicts: false,
            cancellationToken: cancellationToken);

        await TryBackflowSubmodulesAsync(codeflowOptions, lastFlows, targetRepo, cancellationToken);

        // Check if there are any changes and only commit if there are
        result = await targetRepo.ExecuteGitCommand(["diff-index", "--quiet", "--cached", "HEAD", "--"], cancellationToken);

        if (result.ExitCode == 0)
        {
            // When no changes happened, we disregard the work branch and return back to the target branch
            await targetRepo.CheckoutAsync(codeflowOptions.HeadBranch);
            return new CodeFlowResult(false, [], targetRepo.Path, []);
        }

        var commitMessage = await CommitBackflow(
            codeflowOptions.CurrentFlow,
            lastFlows,
            targetRepo,
            codeflowOptions.Build,
            cancellationToken);

        var conflictedFiles = await MergeWorkBranchAsync(
            codeflowOptions,
            targetRepo,
            workBranch,
            headBranchExisted,
            commitMessage,
            cancellationToken);

        if (lastFlows.LastBackFlow != null)
        {
            var vmr = _localGitRepoFactory.Create(_vmrInfo.VmrPath);

            await RevertFalsePositiveChangesAsync(
                codeflowOptions.Mapping,
                lastFlows,
                targetRepo,
                vmr,
                lastFlows.LastBackFlow.VmrSha,
                codeflowOptions.CurrentFlow.VmrSha,
                cancellationToken);
        }

        return new CodeFlowResult(true, conflictedFiles, targetRepo.Path, []);
    }

    protected override async Task<Codeflow?> DetectCrossingFlow(
        Codeflow lastFlow,
        Backflow? lastBackFlow,
        ForwardFlow lastForwardFlow,
        ILocalGitRepo repo)
    {
        if (lastFlow is not ForwardFlow ff || lastBackFlow == null)
        {
            return null;
        }

        return await repo.IsAncestorCommit(ff.RepoSha, lastBackFlow.RepoSha)
            ? lastBackFlow
            : null;
    }

    protected async Task<(bool, SourceMapping, LastFlows, ILocalGitRepo)> PrepareVmrAndRepo(
        string mappingName,
        Build build,
        string targetBranch,
        string headBranch,
        NativePath? targetRepoPath,
        IReadOnlyList<string> additionalTargetRemotes,
        bool unsafeFlow,
        CancellationToken cancellationToken)
    {
        await _vmrCloneManager.PrepareVmrAsync([build.GetRepository()], [build.Commit], build.Commit, ShouldResetClones, cancellationToken);

        SourceMapping mapping = _dependencyTracker.GetMapping(mappingName);
        ISourceComponent repoInfo = _sourceManifest.GetRepoVersion(mappingName);

        string[] remotes = [.. additionalTargetRemotes, mapping.DefaultRemote, repoInfo.RemoteUri];
        remotes = remotes 
            .Distinct()
            .OrderRemotesByLocalPublicOther()
            .ToArray();

        ILocalGitRepo targetRepo;
        bool headBranchExisted = true;

        // Try to see if both base and target branch are available
        try
        {
            if (targetRepoPath == null)
            {
                targetRepo = await _repositoryCloneManager.PrepareCloneAsync(
                    mapping,
                    remotes,
                    [targetBranch, headBranch],
                    headBranch,
                    ShouldResetClones,
                    cancellationToken);
            }
            else
            {
                targetRepo = await _repositoryCloneManager.PrepareCloneAsync(
                    targetRepoPath,
                    remotes,
                    [targetBranch, headBranch],
                    headBranch,
                    ShouldResetClones,
                    cancellationToken);
            }

            LastFlows lastFlows = await GetLastFlowsAsync(mapping.Name, targetBranch, targetRepo, currentIsBackflow: true, ignoreNonLinearFlow: unsafeFlow, headBranchExisted);
            return (headBranchExisted, mapping, lastFlows, targetRepo);
        }
        catch (NotFoundException)
        {
            // If target branch does not exist, we create it off of the base branch
            headBranchExisted = false;
            try
            {
                if (targetRepoPath == null)
                {
                    targetRepo = await _repositoryCloneManager.PrepareCloneAsync(
                        mapping,
                        remotes,
                        [targetBranch],
                        targetBranch,
                        ShouldResetClones,
                        cancellationToken);
                }
                else
                {
                    targetRepo = await _repositoryCloneManager.PrepareCloneAsync(
                        targetRepoPath,
                        remotes,
                        [targetBranch],
                        targetBranch,
                        ShouldResetClones,
                        cancellationToken);
                }
            }
            catch (Exception e)
            {
                _logger.LogError(e, "Failed to find branch {branch} in {uri}", targetBranch, string.Join(", ", remotes));
                throw new TargetBranchNotFoundException($"Failed to find target branch {targetBranch} in {string.Join(", ", remotes)}", e);
            }

            LastFlows lastFlows = await GetLastFlowsAsync(mapping.Name, targetBranch, targetRepo, currentIsBackflow: true, ignoreNonLinearFlow: unsafeFlow, headBranchExisted);

            await targetRepo.CreateBranchAsync(headBranch, overwriteExistingBranch: true);

            return (headBranchExisted, mapping, lastFlows, targetRepo);
        }
    }

    internal static IReadOnlyCollection<string> GetPatchExclusions(ISourceManifest sourceManifest, SourceMapping mapping)
    {
        // Exclude all submodules that belong to the mapping
        var exclusions = sourceManifest
            .GetSubmodulesForMapping(mapping.Name)
            .Select(s => s.Path.Substring(mapping.Name.Length + 1));

        // Exclude version files as those will be handled manually
        exclusions = exclusions
            .Concat(DependencyFileManager.CodeflowDependencyFiles);

        // Exclude eng/common for non-arcade mappings (it will be copied separately based on the Arcade.Sdk package version)
        if (mapping.Name != VmrInfo.ArcadeMappingName)
        {
            exclusions = exclusions
                .Append(Constants.CommonScriptFilesPath);
        }

        return [.. exclusions.Select(VmrPatchHandler.GetExclusionRule)];
    }

    private NativePath GetPatchName(SourceMapping mapping, LastFlows lastFlows, Codeflow currentFlow)
        => _vmrInfo.TmpPath / $"{mapping.Name}-{Commit.GetShortSha(lastFlows.LastFlow.VmrSha)}-{Commit.GetShortSha(currentFlow.TargetSha)}.patch";

    protected override async Task<(Codeflow, LastFlows)> UnwindPreviousFlowAsync(
        SourceMapping mapping,
        ILocalGitRepo targetRepo,
        LastFlows previousFlows,
        string branchToCreate,
        string targetBranch,
        bool unsafeFlow,
        CancellationToken cancellationToken)
    {
        Backflow previousFlow = previousFlows.LastBackFlow
            ?? throw new DarcException("No more backflows found to recreate");

        await targetRepo.ForceCheckoutAsync(previousFlow.RepoSha);

        var previousFlowSha = await _localGitClient.BlameLineAsync(
            targetRepo.Path / VersionFiles.VersionDetailsXml,
            line => line.Contains(VersionDetailsParser.SourceElementName) && line.Contains(previousFlow.VmrSha),
            previousFlow.RepoSha);

        await targetRepo.ResetWorkingTree();
        await targetRepo.ForceCheckoutAsync(previousFlowSha);
        await _vmrCloneManager.PrepareVmrAsync(
            [_vmrInfo.VmrUri],
            [previousFlow.VmrSha],
            previousFlow.VmrSha,
            resetToRemote: false,
            cancellationToken);

        previousFlows = await GetLastFlowsAsync(mapping.Name, targetBranch, targetRepo, currentIsBackflow: true, ignoreNonLinearFlow: unsafeFlow, headBranchExisted: true);
        previousFlow = previousFlows.LastBackFlow
            ?? throw new DarcException($"No more backflows found to recreate from {previousFlowSha}");

        // Check out the repo before the flows we want to recreate
        await targetRepo.ForceCheckoutAsync(previousFlow.RepoSha);
        await targetRepo.CreateBranchAsync(branchToCreate, overwriteExistingBranch: true);

        return (previousFlow, previousFlows);
    }

    protected override async Task EnsureCodeflowLinearityAsync(ILocalGitRepo repo, Codeflow currentFlow, LastFlows lastFlows)
    {
        var lastBackFlowVmrSha = lastFlows.LastBackFlow?.VmrSha;

        if (lastBackFlowVmrSha == null)
        {
            return;
        }

        var vmr = _localGitRepoFactory.Create(_vmrInfo.VmrPath);

        if (!await vmr.IsAncestorCommit(lastBackFlowVmrSha, currentFlow.VmrSha))
        {
            _logger.LogInformation("Cannot safely flow commit {currentSha} as it's not a descendant of previously flown commit {previousSha}", currentFlow.VmrSha, lastBackFlowVmrSha);
            throw new NonLinearCodeflowException(await vmr.IsAncestorCommit(currentFlow.VmrSha, lastBackFlowVmrSha));
        }
    }

    private static async Task<string> CommitBackflow(
        Codeflow currentFlow,
        LastFlows lastFlows,
        ILocalGitRepo targetRepo,
        Build build,
        CancellationToken cancellationToken)
    {
        var commitMessage = $"""
            Backflow from {build.GetRepository()} / {Commit.GetShortSha(currentFlow.VmrSha)} build {build.Id}

            Diff: {build.GetRepository()}/compare/{lastFlows.LastFlow.VmrSha}..{currentFlow.VmrSha}

            From: {build.GetRepository()}/commit/{lastFlows.LastFlow.VmrSha}
            To: {build.GetRepository()}/commit/{currentFlow.VmrSha}

            {Constants.AUTOMATION_COMMIT_TAG}
            """;

        await targetRepo.CommitAsync(commitMessage, allowEmpty: false, cancellationToken: cancellationToken);
        await targetRepo.ResetWorkingTree();
        return commitMessage;
    }

    protected override NativePath GetEngCommonPath(NativePath sourceRepo) => sourceRepo / VmrInfo.ArcadeRepoDir / Constants.CommonScriptFilesPath;
    protected override bool TargetRepoIsVmr() => false;

    protected override string ToSourceRepoPath(string targetPath, SourceMapping mapping)
        => VmrInfo.GetRelativeRepoSourcesPath(mapping) / targetPath;

    // Backflows ignore submodules at the patch level (see GetPatchExclusions), so submodule
    // paths never make it into the diff being reverted here. Nothing to skip.
    protected override bool ShouldSkipRevertCheck(string targetPath, SourceMapping mapping) => false;

    // During backflow, we're flowing a specific VMR commit that the build was built from, so we should just check it out
    protected virtual bool ShouldResetClones => false;
}
