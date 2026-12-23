using System.Text.Json.Nodes;

namespace UniversalModConverter.Core;

/// <summary>
/// Checks a converted mod the way the game would load the target item: every target model's
/// materials must resolve for every IMC material folder in use, and every material's
/// textures must exist in the mod or the game.
/// </summary>
public static class GearConversionVerifier
{
    /// <param name="convertedRace">A race conversion: the race whose model the conversion made, which the mod must provide.</param>
    public static List<VerificationIssue> Verify(string modDirectory, GearItem target, GearItem? source,
        IGameFileProvider game, ushort? convertedRace = null)
    {
        var issues = new List<VerificationIssue>();
        var mod = PenumbraMod.Load(modDirectory);
        var folder = new ModFolder(modDirectory);
        var files = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var swaps = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var container in mod.Containers)
        {
            foreach (var (key, local) in container.FileEntries())
            {
                var path = GamePath.Normalize(key);
                if (!files.TryGetValue(path, out var list)) files[path] = list = [];
                list.Add(local);
            }
            foreach (var (key, value) in container.SwapEntries()) swaps.TryAdd(GamePath.Normalize(key), GamePath.Normalize(value));
        }

        // A swap loads the game's file at its target, never the mod's own one there.
        string InGame(string path) => swaps.GetValueOrDefault(path, path);

        bool Exists(string path) => files.ContainsKey(path) || game.FileExists(InGame(path));

        IEnumerable<byte[]> Contents(string path)
        {
            if (files.TryGetValue(path, out var locals))
                foreach (var local in locals)
                {
                    var full = folder.Resolve(GamePath.ToLocal(local));
                    if (File.Exists(full)) yield return File.ReadAllBytes(full);
                    else issues.Add(new VerificationIssue(true, $"{local} (for {path}) does not exist."));
                }
            else if (game.ReadFile(InGame(path)) is { } vanilla)
                yield return vanilla;
        }

        // Material folders the target's variants resolve to: the game's IMC entries, with the mod's on
        // top. Default's always apply, and an option's apply while it is on, which is whenever the
        // model it loads is (the converted item's own option holds both, say). IMC groups win over
        // Default's too; between groups the higher priority wins, then the later one.
        var vanilla = GameMetadata.ReadImcRows(game.ReadFile(GearSlots.ImcFile(target)), target.Slot);
        SortedSet<int> Folders(ModContainer? holder)
        {
            var imc = vanilla.ToDictionary(v => v.Key, v => new HashSet<int> { v.Value.MaterialId });
            Apply(mod.Default);
            foreach (var group in mod.Groups.OrderBy(g => Json.GetInt(g.Node["Priority"], 0)))
                if (group.IsImc) ApplyGroup(group);
                else if (holder != null && group == holder.Group) Apply(holder);
            var folders = new SortedSet<int>(imc.Values.SelectMany(f => f).Where(m => m > 0));
            if (folders.Count == 0) folders.Add(1);
            return folders;

            void Apply(ModContainer container)
            {
                foreach (var manipulation in container.ManipulationEntries())
                    if (GearManipulations.ImcEntryFor(manipulation, target, null) is { } entry)
                        imc[(ushort)Json.GetInt(manipulation["Manipulation"]!["Variant"], 0)] = [entry.MaterialId];
            }

            void ApplyGroup(ModGroup group)
            {
                var own = (ushort)Json.GetInt(group.Node["Identifier"]?["Variant"], 0);
                if (!GearManipulations.ImcGroupMatches(group.Node, target, own)) return;
                // Switched off, it leaves what it covers in use. One that works with the model's option is on with it.
                var canBeOff = group.Node["Condition"] is { } condition && !IsOn(condition) ||
                               group.Options.Any(o => Json.TryGetBool(o["IsDisableSubMod"], out var off) && off);
                var all = Json.TryGetBool(group.Node["AllVariants"], out var every) && every && vanilla.Count > 0;
                foreach (var variant in all ? vanilla.Keys.ToArray() : [own])
                {
                    if (GearManipulations.ImcGroupEntry(group.Node, vanilla.TryGetValue(variant, out var row) ? row : null) is not { } entry)
                        return;
                    if (canBeOff && imc.TryGetValue(variant, out var covered)) covered.Add(entry.MaterialId);
                    else imc[variant] = [entry.MaterialId];
                }
            }

            bool IsOn(JsonNode condition)
                => holder != null && Json.StringEquals(condition["Type"], "Setting") &&
                   Json.GetString(holder.Node["Id"]) is { } option && Json.StringEquals(condition["Setting"], option);
        }

        var checkedMaterials = new HashSet<string>(StringComparer.Ordinal);
        var models = 0;
        foreach (var race in GenderRaces.Playable)
        {
            var model = GamePath.Normalize(GearSlots.ModelPath(target, race));
            if (!files.ContainsKey(model) && !swaps.ContainsKey(model)) continue;
            models++;
            // A swapped model has no option of its own to read metadata from: Default's apply.
            var holders = mod.Containers.Where(c => c.FileEntries().Any(e => GamePath.Normalize(e.Key) == model)).ToList();
            var folders = holders.Count == 0 ? Folders(null) : new SortedSet<int>(holders.SelectMany(h => Folders(h)));
            foreach (var bytes in Contents(model))
            foreach (var material in SafeRead(model, bytes, issues))
            {
                if (ResourceReferences.IsSkinMaterial(material)) continue;
                var candidates = ResourceReferences.IsShortName(material)
                    ? folders.Select(f => $"{GearSlots.MaterialFolder(target, f)}/{GamePath.Normalize(material)}")
                    : [GamePath.Normalize(material)];
                foreach (var path in candidates)
                {
                    if (!checkedMaterials.Add(path)) continue;
                    if (!Exists(path))
                    {
                        issues.Add(new VerificationIssue(true, $"{model} needs {path}, which exists neither in the mod nor in the game." + GearConversionExecutor.MergeHint));
                        continue;
                    }

                    foreach (var materialBytes in Contents(path))
                    foreach (var texture in SafeRead(path, materialBytes, issues))
                        if (!Exists(GamePath.Normalize(texture)))
                            issues.Add(new VerificationIssue(true, $"{path} needs {texture}, which exists neither in the mod nor in the game." + GearConversionExecutor.MergeHint));
                }
            }
        }

        if (models == 0)
            issues.Add(new VerificationIssue(true, $"The mod provides no model for {target.Root} ({target.Slot})."));
        else if (convertedRace is { } converted &&GamePath.Normalize(GearSlots.ModelPath(target, converted)) is var own &&
                 !files.ContainsKey(own))
            issues.Add(new VerificationIssue(true, $"The mod provides no {RaceNames.Name(converted)} model for {target.Root} ({own})."));

        if (source is { } s)
        {
            var token = $"{s.PathEndpoint.Token}_{s.Slot.Suffix()}";
            foreach (var path in files.Keys.Concat(swaps.Keys)
                         .Where(p => p.StartsWith(s.Root + "/", StringComparison.Ordinal) && Path.GetFileName(p).Contains(token)))
                issues.Add(new VerificationIssue(false, $"The mod still redirects {path}."));
        }

        return issues;
    }

    private static IReadOnlyList<string> SafeRead(string path, byte[] bytes, List<VerificationIssue> issues)
    {
        try { return ResourceReferences.Read(path, bytes); }
        catch (Exception ex)
        {
            issues.Add(new VerificationIssue(true, $"{path} cannot be parsed: {ex.Message}"));
            return [];
        }
    }
}
