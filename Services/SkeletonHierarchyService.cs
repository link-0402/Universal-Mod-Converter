using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;

namespace UniversalModConverter.Services;

internal readonly record struct EstOverrideKey(AssetKind Kind, ushort GenderRace, ushort SetId);

internal sealed record ModResourceIndex(
    IReadOnlyDictionary<string, string> Files,
    IReadOnlyDictionary<string, string> FileSwaps,
    IReadOnlyDictionary<EstOverrideKey, ushort> EstOverrides);

internal sealed record SkeletonResolution(
    IReadOnlyDictionary<ushort, BoneHierarchy> StepSkeletons,
    BoneHierarchy SourceSkeleton,
    IReadOnlyList<string> Warnings);

/// <summary>Resolves TexTools-compatible base and customization skeleton stacks.</summary>
/// <param name="warn">Told of a skeleton that could not be read.</param>
internal sealed class SkeletonHierarchyService(
    IGameFileProvider gameData,
    ISkeletonHierarchyReader hierarchyReader,
    Action<Exception, string>? warn = null)
{
    private const ushort MidlanderMale = 101;
    private readonly Dictionary<string, BoneHierarchy> _gameCache = new(StringComparer.OrdinalIgnoreCase);

    public SkeletonResolution Resolve(HumanPbd pbd, RacialDeformationPlan route,
        CustomizationPathEndpoint source, ModResourceIndex resources)
    {
        var warnings = new HashSet<string>(StringComparer.Ordinal);
        var midlander = TryLoad(PapPath.BaseSkeletonPath(MidlanderMale), resources, warnings);
        var stepSkeletons = new Dictionary<ushort, BoneHierarchy>();
        foreach (var race in route.Steps.Select(step => step.GenderRace).Distinct())
        {
            var racial = TryLoad(PapPath.BaseSkeletonPath(race), resources, warnings);
            stepSkeletons[race] = racial switch
            {
                not null when midlander != null && race != MidlanderMale => racial.MergeMissing(midlander),
                not null => racial,
                null when midlander != null => midlander,
                _ => BoneHierarchy.Empty,
            };
        }

        var sourceBase = TryLoad(PapPath.BaseSkeletonPath(source.GenderRace), resources, warnings)
            ?? midlander ?? BoneHierarchy.Empty;
        var extraPath = ResolveExtraSkeletonPath(pbd, source, resources, warnings);
        var extra = extraPath == null ? null : TryLoad(extraPath, resources, warnings);
        var sourceHierarchy = extra?.MergeMissing(sourceBase) ?? sourceBase;

        return new SkeletonResolution(stepSkeletons, sourceHierarchy,
            warnings.OrderBy(value => value, StringComparer.Ordinal).ToArray());
    }

    private BoneHierarchy? TryLoad(string gamePath, ModResourceIndex resources, ISet<string> warnings)
    {
        try
        {
            var (loadedPath, localPath) = Loaded(gamePath, resources);
            byte[]? bytes;
            if (localPath != null)
            {
                if (!File.Exists(localPath))
                    throw new FileNotFoundException("Mapped SKLB file does not exist.", localPath);
                bytes = File.ReadAllBytes(localPath);
            }
            else
            {
                if (_gameCache.TryGetValue(loadedPath, out var cached)) return cached;
                bytes = gameData.ReadFile(loadedPath);
                if (bytes == null) throw new FileNotFoundException("Game SKLB file was not found.", loadedPath);
            }

            var hierarchy = hierarchyReader.Read(bytes);
            if (localPath == null) _gameCache[loadedPath] = hierarchy;
            return hierarchy;
        }
        catch (Exception ex)
        {
            var warning = $"Skeleton '{gamePath}' could not be read; unresolved bones will remain unchanged. {ex.Message}";
            warnings.Add(warning);
            warn?.Invoke(ex, warning);
            return null;
        }
    }

    private string? ResolveExtraSkeletonPath(HumanPbd pbd, CustomizationPathEndpoint source,
        ModResourceIndex resources, ISet<string> warnings)
    {
        if (ExtraSkeletons.Of(source.Kind) is not { } extra) return null;

        // Viera ears hang off the race's face skeleton. The game has no skeleton f0001 for them: the
        // face table maps the faces to skeletons 2-5, so ask it for face 1 like any face.
        var kind = source.Kind == AssetKind.VieraEar ? AssetKind.Face : source.Kind;
        var modelId = source.Kind == AssetKind.VieraEar ? (ushort)1 : source.ModelId;
        var estPath = extra.Table;
        byte[]? estBytes = null;
        try
        {
            var (loadedPath, localPath) = Loaded(estPath, resources);
            estBytes = localPath != null ? File.ReadAllBytes(localPath) : gameData.ReadFile(loadedPath);
        }
        catch (Exception ex)
        {
            warnings.Add($"Extra-skeleton table '{estPath}' could not be read. {ex.Message}");
        }

        var race = (ushort?)source.GenderRace;
        var seen = new HashSet<ushort>();
        while (race is { } current && seen.Add(current))
        {
            ushort skeletonId = 0;
            var overridden = resources.EstOverrides.TryGetValue(
                new EstOverrideKey(kind, current, modelId), out skeletonId);
            try
            {
                if (!overridden && estBytes != null)
                    _ = ExtraSkeletonTable.TryGet(estBytes, current, modelId, out skeletonId);
            }
            catch (Exception ex)
            {
                warnings.Add($"Extra-skeleton table '{estPath}' is invalid. {ex.Message}");
                estBytes = null;
            }

            if (skeletonId != 0)
            {
                // An entry naming a skeleton nobody has (entry 1, mostly) means none.
                var path = extra.Skeleton(current, skeletonId);
                var (loadedPath, localPath) = Loaded(path, resources);
                return localPath != null || gameData.FileExists(loadedPath) ? path : null;
            }
            race = pbd.GetParentRace(current);
        }
        return null;
    }

    /// <summary>
    /// What the game loads at <paramref name="gamePath"/>: the mod's file there (<c>Local</c>), or the game's own at
    /// <c>Path</c>. Penumbra looks a path up once, so a swap loads the game's file, whatever the mod has at that path. Where
    /// one option has a file and another a swap, the swap counts.
    /// </summary>
    private static (string Path, string? Local) Loaded(string gamePath, ModResourceIndex resources)
    {
        var path = Normalize(gamePath);
        return resources.FileSwaps.TryGetValue(path, out var swapped)
            ? (Normalize(swapped), null)
            : (path, resources.Files.GetValueOrDefault(path));
    }

    internal static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');
}
