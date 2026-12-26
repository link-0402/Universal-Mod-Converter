using UniversalModConverter.Core;

namespace UniversalModConverter.Services;

internal sealed partial class CustomizationPlanner
{
    /// <summary>Decides how each redirected game path of a customization is retargeted.</summary>
    private sealed partial class KeyRules
    {
        [System.Text.RegularExpressions.GeneratedRegex(@"^v(?<v>\d{4})/(?<name>[^/]+)$")]
        private static partial System.Text.RegularExpressions.Regex VariantFolder();

        [System.Text.RegularExpressions.GeneratedRegex(@"(?<pre>[/\\]material[/\\]v)(?<v>\d{4})(?=[/\\])",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
        private static partial System.Text.RegularExpressions.Regex MaterialVariant();

        private readonly CustomizationPathEndpoint _source;
        private readonly CustomizationPathEndpoint _target;
        private readonly HashSet<string> _skipped = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Hair materials whose name for the target another one gets too: the file name each has instead, by its source path.</summary>
        private readonly Dictionary<string, string> _ownNames = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The other clan's root loading the target's model (Raen tail 3 for Xaela tail 103), or null.</summary>
        private readonly CustomizationPathEndpoint? _otherClan;

        /// <summary>Whether the game has a file at a game path.</summary>
        private readonly Func<string, bool> _inGame;

        /// <summary>Every path the mod redirects, in any of its options.</summary>
        private readonly HashSet<string> _inMod;

        /// <summary>Hair skeleton keys copied to the target race's folder (see <see cref="HairSkeletonCopies"/>).</summary>
        private readonly IReadOnlyDictionary<string, string> _skeletonKeys;

        /// <summary>The files rebuilt for the target race, by the hair skeleton key whose copy loads them.</summary>
        private readonly IReadOnlyDictionary<string, List<BuiltFile>> _builtFiles;

        /// <param name="loaded">The paths a hair's models load their materials from (see <see cref="LoadedMaterials"/>).</param>
        public KeyRules(CustomizationPathEndpoint source, CustomizationPathEndpoint target, ModResourceIndex resources,
            Func<string, bool> inGame, IReadOnlyDictionary<string, string> skeletonKeys,
            IReadOnlyDictionary<string, List<BuiltFile>> builtFiles, IReadOnlySet<string> loaded)
        {
            _source = source;
            _target = target;
            _inGame = inGame;
            _inMod = resources.Files.Keys.Concat(resources.FileSwaps.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
            _skeletonKeys = skeletonKeys;
            _builtFiles = builtFiles;
            _otherClan = CustomizationPaths.OtherClan(target);
            // The shared Midlander hair root may hold the source's own material (mt_c0201h0120_c0801_…) and
            // the one another race loads by the plain name (mt_c0201h0120_…). Both would get the target's one
            // name, so the material the source's models do not load stays out.
            if (source.Kind == AssetKind.Hair && CustomizationPaths.IsSharedMaterialRoot(CustomizationPaths.GetMaterialEndpoint(source)))
                foreach (var group in resources.Files.Keys.Concat(resources.FileSwaps.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
                             .Where(k => k.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                             .Select(k => (Key: k, Target: Target(k)))
                             .Where(k => k.Target != null)
                             .GroupBy(k => Normalize(k.Target!), k => k.Key, StringComparer.OrdinalIgnoreCase))
                    if (group.Any(loaded.Contains)) _skipped.UnionWith(group.Where(k => !loaded.Contains(k)));
            if (source.Kind == AssetKind.Hair) NameApart(loaded);
            // Hrothgar tails and skins keep the same material in up to five variant folders. A
            // target with a single folder receives one of them: the tail's own number when present.
            if (!CustomizationPaths.HasFurFolders(source) || CustomizationPaths.HasFurFolders(target)) return;
            var root = CustomizationPaths.GetMaterialEndpoint(source);
            var prefix = CustomizationKinds.Get(root.Kind).Root(root.GenderRace, root.ModelId) + "/material/";
            var candidates = resources.Files.Keys.Concat(resources.FileSwaps.Keys)
                .Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .Select(k => (Key: k, Match: VariantFolder().Match(k[prefix.Length..])))
                .Where(x => x.Match.Success)
                .GroupBy(x => x.Match.Groups["name"].Value, StringComparer.OrdinalIgnoreCase);
            foreach (var group in candidates)
            {
                var chosen = group.OrderBy(x => int.Parse(x.Match.Groups["v"].Value) == source.ModelId ? 0 : 1)
                    .ThenBy(x => x.Match.Groups["v"].Value, StringComparer.Ordinal).First();
                foreach (var other in group.Where(x => x.Key != chosen.Key)) _skipped.Add(other.Key);
            }
        }

        /// <summary>
        /// A hair's models may load both mt_c0201h0120_c0801_hir_a and mt_c0201h0120_hir_a, which convert to
        /// one name. The one naming the source's race gets it, and the others a free one of their own.
        /// </summary>
        private void NameApart(IReadOnlySet<string> loaded)
        {
            var groups = loaded.Where(path => path.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase))
                .Select(path => (Path: path, Target: Target(path)))
                .Where(m => m.Target != null)
                .GroupBy(m => Normalize(m.Target!), m => m.Path, StringComparer.OrdinalIgnoreCase)
                .ToList();
            var taken = groups.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
                foreach (var path in group.OrderBy(p => p.Contains($"_c{_source.GenderRace:D4}_", StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                             .ThenBy(p => p, StringComparer.OrdinalIgnoreCase).Skip(1))
                {
                    // Letters only, like the game's own names: _hir_a, _hir_ab, _hir_abb.
                    var name = group.Key[..^".mtrl".Length];
                    do name += "b";
                    while (_inGame($"{name}.mtrl") || _inMod.Contains($"{name}.mtrl") || !taken.Add($"{name}.mtrl"));
                    _ownNames[path] = $"{name[(name.LastIndexOf('/') + 1)..]}.mtrl";
                }
        }

        /// <summary>What a path inside one of the source's files becomes, in step with <see cref="Target"/>.</summary>
        public string Reference(string path)
        {
            var rewritten = CustomizationPaths.RewriteOwnedReference(path, _source, _target);
            return _ownNames.Count > 0 && path.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase) &&
                   CustomizationPaths.MaterialPaths(_source, path).Select(p => _ownNames.GetValueOrDefault(Normalize(p)))
                       .FirstOrDefault(n => n != null) is { } name
                ? WithFileName(rewritten, name)
                : rewritten;
        }

        private static string WithFileName(string path, string name) => path[..(path.LastIndexOfAny(['/', '\\']) + 1)] + name;

        /// <summary>The retargeted key, or null when this key stays unchanged.</summary>
        public string? Target(string key)
        {
            if (IsSkipped(key)) return null;
            if (_skeletonKeys.TryGetValue(Normalize(key), out var copy)) return copy;
            var rewritten = CustomizationPaths.Rewrite(key, _source, _target);
            if (_ownNames.TryGetValue(Normalize(key), out var name)) return WithFileName(rewritten, name);
            return string.Equals(rewritten, key, StringComparison.Ordinal) ? null : rewritten;
        }

        public bool IsSkipped(string key) => _skipped.Contains(Normalize(key));

        /// <summary>
        /// Whether the converted item loads what this key does: the keys that are retargeted, and the
        /// model's when both clans of a race load the same one (Raen face 1 to Xaela face 101).
        /// </summary>
        public bool LoadsTarget(string key)
            => Target(key) != null || CustomizationPaths.Owner(_source) == CustomizationPaths.Owner(_target) &&
               key.EndsWith(".mdl", StringComparison.OrdinalIgnoreCase) && CustomizationPaths.Owns(key, _target);

        /// <summary>Every path a container has once converted, with the source's own beside them.</summary>
        public IEnumerable<string> OutputKeys(ModContainer container)
            => container.FileEntries().Select(e => e.Key).Concat(container.SwapEntries().Select(e => e.Key))
                .SelectMany(key => Target(key) is { } moved ? ExtraTargetVariants(moved).Prepend(moved).Prepend(key) : [key]);

        /// <summary>
        /// The file made for the target that the copy of <paramref name="key"/> loads, as a path in the
        /// mod folder, when the key loads <paramref name="file"/>: the file it was made from. A file that
        /// could not be rebuilt is loaded as it is.
        /// </summary>
        public string? BuiltFor(string key, string file)
            => _builtFiles.GetValueOrDefault(Normalize(key))?
                .Find(b => string.Equals(b.Source, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase))?.Local;

        /// <summary>
        /// Whether this key is added rather than moved: material keys under a root other
        /// customizations also load, and a copied hair skeleton's (other hairs may name it too).
        /// </summary>
        public bool IsShared(string key)
            => _skeletonKeys.ContainsKey(Normalize(key)) || CustomizationPaths.IsSharedMaterial(key, _source);

        public bool IsSharedMaterialFile(string localPath) => IsShared(localPath);

        /// <summary>
        /// A Hrothgar tail or skin target may load any of v0001-v0005; the other folders get the same file.
        /// The other clan loading the target's model (Raen for Xaela tail 103) gets the same file
        /// where neither the game nor the mod has a material of its own there, so the model it now loads finds one.
        /// </summary>
        public IEnumerable<string> ExtraTargetVariants(string newKey)
        {
            if (!newKey.EndsWith(".mtrl", StringComparison.OrdinalIgnoreCase)) yield break;
            if (_otherClan is { } other && CustomizationPaths.Contains(newKey, _target) &&
                CustomizationPaths.Rewrite(newKey, _target, other) is var shared &&
                !_inGame(shared) && !_inMod.Contains(Normalize(shared)))
                yield return shared;
            if (!CustomizationPaths.HasFurFolders(_target)) yield break;
            var match = MaterialVariant().Match(newKey);
            if (!match.Success) yield break;
            var current = int.Parse(match.Groups["v"].Value);
            foreach (var variant in CustomizationPaths.MaterialVariants(_target).Where(v => v != current))
                yield return MaterialVariant().Replace(newKey, m => m.Groups["pre"].Value + variant.ToString("D4"), 1);
        }

        /// <summary>Source material candidates with the folder the source most likely loads first.</summary>
        public IReadOnlyList<string> OrderSourceMaterialPaths(IReadOnlyList<string> paths)
            => paths.OrderBy(p => MaterialVariant().Match(p) is { Success: true } m &&
                                  int.Parse(m.Groups["v"].Value) == _source.ModelId ? 0 : 1).ToArray();
    }
}
