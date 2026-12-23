using System;

namespace UniversalModConverter.Session;

public sealed record ModEntry(string Name, string Directory, string Folder);

public enum BannerKind
{
    Success,
    Info,
    Warning,
    Error,
}

/// <summary>The outcome of the last conversion or revert, shown above the plan.</summary>
public sealed record ResultBanner(
    BannerKind Kind,
    string Title,
    string Message,
    string? Path = null,
    Guid? RecordId = null,
    string? RetryActivationFolder = null,
    string? RetryActivationName = null,
    int Problems = 0);
