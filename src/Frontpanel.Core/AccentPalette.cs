namespace Frontpanel.Core;

// The default pair preserves the appearance and serialized form of earlier designs.
public sealed record AccentPalette(string? Id, string Name, string Light, string Dark)
{
    public static IReadOnlyList<AccentPalette> All { get; } = Array.AsReadOnly<AccentPalette>(
    [
        new(null, "Default", "#3855e5", "#78e7c4"),
        new("violet", "Violet", "#7939be", "#cf9aff"),
        new("rose", "Rose", "#bb2b61", "#ff8ab8"),
        new("orange", "Orange", "#a94b0d", "#ffb174"),
        new("blue", "Blue", "#0066a8", "#8eaeff")
    ]);

    public static AccentPalette Get(string? id) => All.FirstOrDefault(p => p.Id == id)
        ?? throw new ProjectValidationException("$.accent", "Choose a supported accent colour.");
}
