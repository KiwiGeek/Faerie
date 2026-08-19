namespace Faerie.Presentation;

/// <summary>
/// A handle to a location illustration. The engine never loads pixels — it just tells the host
/// which picture to show. Specs are Avalonia resource URIs (<c>avares://…</c>) or filesystem paths.
/// An optional overlay (a chroma-keyed character sprite) is joined with
/// <see cref="OverlaySeparator"/> in <see cref="DisplaySpec"/> so hosts can composite.
/// </summary>
public sealed class RoomArt : IEquatable<RoomArt>
{
    /// <summary>Joins background and overlay in <see cref="DisplaySpec"/>.</summary>
    public const string OverlaySeparator = "||";

    public RoomArt(string spec, string? overlay = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(spec);
        Spec = spec;
        Overlay = string.IsNullOrWhiteSpace(overlay) ? null : overlay;
    }

    /// <summary>Host-resolved location of the background picture (URI or path).</summary>
    public string Spec { get; }

    /// <summary>Optional character-sprite URI composited over <see cref="Spec"/>.</summary>
    public string? Overlay { get; }

    /// <summary>
    /// What the terminal should paint: the background alone, or <c>background||overlay</c>.
    /// </summary>
    public string DisplaySpec => Overlay is null ? Spec : Spec + OverlaySeparator + Overlay;

    /// <summary>An image embedded in a game assembly (<c>avares://Assembly/Assets/…</c>).</summary>
    public static RoomArt Embedded(string avaresUri, string? overlay = null) => new(avaresUri, overlay);

    /// <summary>An image on disk.</summary>
    public static RoomArt File(string path, string? overlay = null) => new(path, overlay);

    /// <summary>Returns this still with a character sprite composited over it.</summary>
    public RoomArt WithOverlay(string overlay)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(overlay);
        return new RoomArt(Spec, overlay);
    }

    public bool Equals(RoomArt? other) =>
        other is not null && Spec == other.Spec && Overlay == other.Overlay;

    public override bool Equals(object? obj) => obj is RoomArt other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(
        StringComparer.Ordinal.GetHashCode(Spec),
        Overlay is null ? 0 : StringComparer.Ordinal.GetHashCode(Overlay));

    public override string ToString() => DisplaySpec;
}
