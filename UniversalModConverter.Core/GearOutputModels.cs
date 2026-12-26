using System.Collections.Immutable;
using System.Text.RegularExpressions;

namespace UniversalModConverter.Core;

/// <summary>A model the output mod will ship for the target item.</summary>
/// <param name="Local">Mod-relative file path in the output mod.</param>
/// <param name="EditError">Why mesh groups of this model cannot be removed, or null.</param>
/// <param name="SourceFile">The mod file it was converted from, with the same parts; null for a game copy.</param>
/// <param name="SourceGamePaths">The source item's game paths it replaces, for the preview on a character.</param>
/// <param name="Conversion">
/// The conversion that produced it. A run of several conversions ships the models of all of them,
/// and each follows the rules of its own: whether it changes slots, whether it becomes an accessory.
/// Null for a hair, face, tail or ear model, which has no slot rules.
/// </param>
public sealed record GearOutputModel(string Local, ImmutableArray<string> GamePaths, ImmutableArray<string> Options,
    ushort? GenderRace, IReadOnlyList<MdlMeshGroup> Groups, string? EditError,
    string? SourceFile = null, ImmutableArray<string> SourceGamePaths = default, GearConversionRequest? Conversion = null)
{
    public bool Editable => EditError == null && Groups.Count > 0;

    /// <summary>
    /// Whether <paramref name="group"/> can never be kept: a body material (skin, bibo, pubes,
    /// piercings) on an accessory, on parts with geometry. Only equipment slots send those to the
    /// character's body; an accessory looks for them in its own folder and never finds them. A group
    /// without vertices draws nothing either way (accessory mods often carry such leftovers), so it
    /// does no harm.
    /// </summary>
    public bool IsForcedOff(int group)
        => Conversion?.Target.IsAccessory == true && IsSkin(group) && Groups[group].Vertices > 0;

    /// <summary>
    /// Whether <paramref name="group"/> starts switched off: a body material in a model that
    /// changes slots. Those are the old slot's body parts, which would show wherever the new item
    /// is worn. Unlike <see cref="IsForcedOff"/>, the user may keep it.
    /// </summary>
    public bool StartsOff(int group)
        => Conversion is { } conversion && conversion.Source.Slot != conversion.Target.Slot && IsSkin(group);

    private bool IsSkin(int group) => group >= 0 && group < Groups.Count && Groups[group].IsSkin;
}

/// <summary>Which of a conversion's models a character shows at each of the source item's game paths.</summary>
/// <param name="ByPath">The model at each path.</param>
/// <param name="Selected">Those of them that other options have another model for, and that the character loads.</param>
/// <param name="Guessed">Those that other options have another model for, where the character loads none of them.</param>
public sealed record PreviewModels(IReadOnlyDictionary<string, GearOutputModel> ByPath, IReadOnlyList<GearOutputModel> Selected,
    IReadOnlyList<GearOutputModel> Guessed)
{
    /// <summary>
    /// Options of a mod can each have a model of their own for one path, and only the selected one's is loaded.
    /// <paramref name="loaded"/> has the file the character loads at each path, where that is known.
    /// </summary>
    public static PreviewModels Choose(IEnumerable<GearOutputModel> models, IReadOnlyDictionary<string, string> loaded)
    {
        var byPath = new Dictionary<string, GearOutputModel>(StringComparer.Ordinal);
        var selected = new List<GearOutputModel>();
        var guessed = new List<GearOutputModel>();
        foreach (var path in models.Where(m => m.SourceFile != null && !m.SourceGamePaths.IsDefault)
                     .SelectMany(m => m.SourceGamePaths.Select(p => (Path: p, Model: m))).GroupBy(p => p.Path, p => p.Model))
        {
            var candidates = path.ToList();
            var match = candidates.Find(m => loaded.TryGetValue(path.Key, out var file) && SameFile(m.SourceFile!, file));
            byPath[path.Key] = match ?? candidates[0];
            if (candidates.Count == 1) continue;
            var among = match == null ? guessed : selected;
            if (!among.Contains(byPath[path.Key])) among.Add(byPath[path.Key]);
        }
        return new PreviewModels(byPath, selected, guessed);
    }

    private static bool SameFile(string one, string other)
        => string.Equals(one.Replace('/', '\\'), other.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);
}

public static partial class GearOutputModels
{
    [GeneratedRegex(@"c(?<race>\d{4})[ea]\d{4}_", RegexOptions.CultureInvariant)]
    private static partial Regex RaceRegex();

    /// <summary>
    /// Lists the target models of the planned output with the bytes they will have, read
    /// from the planned operations (or the mod, for files an in-place plan leaves alone).
    /// </summary>
    public static List<GearOutputModel> Collect(GearConversionPlan plan, string modDirectory)
    {
        var prefix = plan.Request.Target.Root + "/model/";
        // Only the models this conversion produced: the mod may hold other items under the same
        // set (a top beside the converted gloves), and a run holds the other conversions' too.
        var produced = plan.GamePathMap.Values.Select(GamePath.Normalize)
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal) && p.EndsWith(".mdl", StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        var targets = new Dictionary<string, (List<string> Keys, List<string> Options, string Local)>(StringComparer.Ordinal);
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        var otherUses = new HashSet<string>(StringComparer.Ordinal);
        foreach (var container in plan.Result.Containers)
        foreach (var (key, local) in container.FileEntries())
        {
            var path = GamePath.Normalize(key);
            var normalized = GamePath.NormalizeLocal(local);
            if (!produced.Contains(path))
            {
                otherUses.Add(normalized);
                continue;
            }
            if (!targets.TryGetValue(normalized, out var entry))
                targets[normalized] = entry = (new List<string>(), new List<string>(), GamePath.ToLocal(local));
            entry.Keys.Add(path);
            if (!entry.Options.Contains(container.Label)) entry.Options.Add(container.Label);
            if (plan.ModelSources.TryGetValue((container.Address, path), out var source)) sources.TryAdd(normalized, source);
            // The only option of a new mod became its Default (see ModGroupPruning), noted under the option.
            else if (plan.Result.Groups.Count == 0 &&
                     plan.ModelSources.Where(s => s.Key.TargetPath == path).Select(s => s.Value).FirstOrDefault() is { } moved)
                sources.TryAdd(normalized, moved);
        }

        // The last operation for a destination decides its content.
        var operations = new Dictionary<string, PlannedFileOperation>(StringComparer.Ordinal);
        foreach (var operation in plan.Files)
            if (operation.Operation != LocalFileOperation.Delete)
                operations[GamePath.NormalizeLocal(operation.Destination)] = operation;

        var result = new List<GearOutputModel>();
        foreach (var (normalized, (keys, options, local)) in targets.OrderBy(t => t.Key, StringComparer.Ordinal))
        {
            var race = RaceRegex().Match(keys[0]) is { Success: true } m ? ushort.Parse(m.Groups["race"].Value) : (ushort?)null;
            var (groups, error) = MdlMeshGroups.TryDescribe(() => operations.TryGetValue(normalized, out var operation)
                ? operation.Content ?? File.ReadAllBytes(PathSafety.ResolveRelative(modDirectory, operation.Source!))
                : File.ReadAllBytes(PathSafety.ResolveRelative(modDirectory, local)));
            if (error == null && otherUses.Contains(normalized))
                error = "This file is also used for other items in the mod, so it cannot be edited here.";
            var sourcePaths = keys
                .SelectMany(k => plan.GamePathMap.Where(p => string.Equals(p.Value, k, StringComparison.Ordinal)).Select(p => p.Key))
                .Distinct(StringComparer.Ordinal)
                .ToImmutableArray();
            result.Add(new GearOutputModel(local, keys.ToImmutableArray(), options.ToImmutableArray(), race, groups, error,
                sources.GetValueOrDefault(normalized), sourcePaths, plan.Request));
        }
        return result;
    }

    /// <summary>Rewrites the models of a written (staged) output without the removed mesh groups.</summary>
    public static void ApplyRemovals(string outputDirectory, IReadOnlyDictionary<string, MeshRemoval> removals,
        Action<string>? log = null)
    {
        foreach (var (local, removal) in removals)
        {
            if (removal.Groups.IsDefaultOrEmpty && removal.PartsOrEmpty.IsEmpty) continue;
            var path = PathSafety.ResolveRelative(outputDirectory, local);
            File.WriteAllBytes(path, MdlMeshGroups.Remove(File.ReadAllBytes(path), removal));
            var what = new List<string>();
            if (!removal.Groups.IsDefaultOrEmpty) what.Add($"mesh group(s) {string.Join(", ", removal.Groups.Order())}");
            if (!removal.PartsOrEmpty.IsEmpty)
                what.Add($"part(s) {string.Join(", ", removal.PartsOrEmpty.Select(p => $"{p.Group}.{p.Part}"))}");
            log?.Invoke($"Removed {string.Join(" and ", what)} from {local}");
        }
    }
}
