namespace Bimwright.Ipt.Shared.Handlers.Export;

/// <summary>Host-free rules of <c>derive_envelope</c>.</summary>
internal static class DeriveEnvelopePolicy
{
    /// <summary>Why this Inventor year cannot run the request, or null. The oriented box came with Inventor 2024.</summary>
    internal static string? UnsupportedReason(bool orientedMinBoundingBox, int inventorYear)
        => orientedMinBoundingBox && inventorYear < 2024
            ? $"use_oriented_min_bounding_box needs Inventor 2024 or newer; this is Inventor {inventorYear}. Use bounding_box=true without it."
            : null;
}
