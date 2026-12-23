using System.Numerics;
using System.Text;
using UniversalModConverter.Core;

internal static class Assert
{
    public static void Equal<T>(T expected, T actual)
    {
        if (expected is System.Collections.IEnumerable e && actual is System.Collections.IEnumerable a && expected is not string)
        {
            var left = e.Cast<object?>().ToArray();
            var right = a.Cast<object?>().ToArray();
            if (left.SequenceEqual(right)) return;
            throw new Exception($"Expected [{string.Join(", ", left)}], got [{string.Join(", ", right)}].");
        }
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new Exception($"Expected {expected}, got {actual}.");
    }

    public static void True(bool value, string message = "Expected true.")
    {
        if (!value) throw new Exception(message);
    }

    public static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-4f)
    {
        if (!(Vector3.Distance(expected, actual) < tolerance)) throw new Exception($"Expected {expected}, got {actual}.");
    }

    /// <summary>Returns the exception so callers can assert on its message or exact type.</summary>
    public static T Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T caught) { return caught; }
        throw new Exception($"Expected {typeof(T).Name}.");
    }

    /// <summary>The plan can be written; if not, the failure says what it reports, after <paramref name="of"/>.</summary>
    public static void Unblocked(IModFilePlan plan, string? of = null)
        => True(!plan.HasBlockers, (of == null ? "" : of + ": ") + plan.Diagnostics.Messages());
}

internal static class DiagnosticText
{
    public static string Messages(this IEnumerable<PlanDiagnostic> diagnostics) => string.Join("; ", diagnostics.Select(d => d.Message));
}

/// <summary>A game that has the files a test gives it and nothing else.</summary>
internal sealed class FakeGame : IGameFileProvider
{
    public Dictionary<string, byte[]> Files { get; } = new(StringComparer.OrdinalIgnoreCase);
    public byte[] this[string gamePath] { set => Files[gamePath] = value; }
    public byte[]? ReadFile(string gamePath) => Files.GetValueOrDefault(GamePath.Normalize(gamePath));
}

/// <summary>A folder for one test, deleted with everything in it afterwards.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir(bool create = true)
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "umc-test-" + Guid.NewGuid().ToString("N"));
        if (create) Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public void Json(string relative, string text) => File(relative, Encoding.UTF8.GetBytes(text));

    public void File(string relative, byte[] bytes)
    {
        var full = System.IO.Path.Combine(Path, relative.Replace('/', System.IO.Path.DirectorySeparatorChar));
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllBytes(full, bytes);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch (IOException) { }
    }
}
