using System;
using System.IO;
using System.Text;
using UniversalModConverter.Core;
using Dalamud.Plugin.Services;

namespace UniversalModConverter.Services;

/// <summary>
/// Plans, applies and verifies conversions of a Penumbra mod.
/// Gear (equipment, accessories, facewear) goes through the game-path based
/// <see cref="GearConversionPlanner"/>; hair, face, tail and ear roots go through the
/// <see cref="CustomizationPlanner"/>, except texture fan-outs, which go through the
/// <see cref="TextureFanOutPlanner"/>. All publish through a staged copy so a failure never
/// leaves a half-converted mod behind.
/// </summary>
public sealed partial class ModConverterService
{
    private readonly IPluginLog           _log;
    private readonly IGameFileProvider    _gameFiles;
    private readonly GameDataService      _gameData;
    private readonly Configuration        _configuration;
    private readonly CustomizationPlanner _customizationPlanner;
    private readonly IAnimationRetargeter _retargeter;

    /// <summary>The game's race tree, read once whichever thread asks first: planning and the window both do.</summary>
    private readonly Lazy<HumanPbd?> _pbd;

    /// <summary>The game's PAP load table, read once whichever thread asks first.</summary>
    private readonly Lazy<PapLoadTable?> _loadTable;

    public ModConverterService(IPluginLog log, GameDataService gameData, IFramework framework,
        IAnimationRetargeter retargeter, Configuration configuration)
    {
        _log           = log;
        _gameData      = gameData;
        _retargeter    = retargeter;
        _configuration = configuration;
        _gameFiles     = gameData;
        _pbd           = new Lazy<HumanPbd?>(ReadRaceTree);
        _loadTable     = new Lazy<PapLoadTable?>(ReadLoadTable);
        var skeletonFiles = framework == null ? null : new Animations.HavokSkeletonFiles(framework);
        var skeletons = gameData == null || skeletonFiles == null
            ? null
            : new SkeletonHierarchyService(gameData, skeletonFiles, (ex, message) => log.Warning(ex, "[UMC] {0}", message));
        _customizationPlanner = new CustomizationPlanner(gameData, message => log.Information("[UMC] {0}", message), skeletons, skeletonFiles);
    }

    /// <summary>Validates that <paramref name="modDir"/> holds a readable Penumbra mod (any format).</summary>
    public (bool ok, string error) ValidateModDirectory(string modDir)
    {
        if (!PenumbraMod.IsModDirectory(modDir, out var error)) return (false, error);
        try
        {
            _ = PenumbraMod.Load(modDir);
        }
        catch (OutdatedModFormatException ex)
        {
            return (false, ex.Message);
        }
        catch (Exception ex)
        {
            return (false, $"The mod definition cannot be read: {ex.Message}");
        }

        return (true, string.Empty);
    }

    /// <summary>Recursively copies <paramref name="sourceDir"/> to <paramref name="destDir"/>.</summary>
    private static void CopyDirectory(string sourceDir, string destDir)
    {
        Directory.CreateDirectory(destDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir, "*", SearchOption.AllDirectories))
        {
            var rel      = Path.GetRelativePath(sourceDir, file);
            var destFile = Path.Combine(destDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(destFile)!);
            WritableFiles.Copy(file, destFile);
        }
    }

    public static string RelativePath(string basePath, string fullPath)
    {
        try { return Path.GetRelativePath(basePath, fullPath).Replace('\\', '/'); }
        catch { return fullPath; }
    }

    // Asked for on every frame the new mod's name is shown; the framework copies the array each call.
    private static readonly char[] InvalidNameChars = Path.GetInvalidFileNameChars();

    /// <summary>
    /// Returns a version of <paramref name="name"/> safe for use as a directory name
    /// by replacing any characters forbidden in Windows file names with underscores.
    /// </summary>
    public static string SanitizeFolderName(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var c in name)
            sb.Append(Array.IndexOf(InvalidNameChars, c) >= 0 ? '_' : c);
        return sb.ToString().Trim(' ', '.').TrimEnd();
    }
}
