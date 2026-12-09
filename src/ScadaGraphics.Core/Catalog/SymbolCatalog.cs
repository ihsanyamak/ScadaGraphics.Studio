using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Catalog;

/// <summary>
/// Built-in parametric industrial symbol catalog (46 original ISA-101 / ISA-5.1 / ISO-10628 / IEC-60617 / ET 200SP equipment generators).
/// </summary>
public static class SymbolCatalog
{
    private static readonly Dictionary<string, ISymbolGenerator> GeneratorsById;
    private static readonly IReadOnlyList<ISymbolGenerator> AllGenerators;

    static SymbolCatalog()
    {
        var list = new List<ISymbolGenerator>();
        list.AddRange(BulkProcessGenerators.All());
        list.AddRange(FluidMechanicalGenerators.All());
        list.AddRange(ThermalAndElectricalGenerators.All());
        list.AddRange(Et200SpIoGenerators.All());
        AllGenerators = list;
        GeneratorsById = list.ToDictionary(g => g.Descriptor.Id, StringComparer.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<SymbolDescriptor> All => AllGenerators.Select(g => g.Descriptor).ToList();

    public static bool TryGetGenerator(string id, out ISymbolGenerator generator) =>
        GeneratorsById.TryGetValue(id, out generator!);

    public static ISymbolGenerator GetGenerator(string id)
    {
        if (GeneratorsById.TryGetValue(id, out ISymbolGenerator? g))
            return g;
        throw new KeyNotFoundException($"Unknown parametric symbol generator '{id}'.");
    }

    public static ScadaSymbolDocument Generate(string id, ScadaTheme? theme = null, string? defaultLabel = null) =>
        GetGenerator(id).Generate(theme ?? ScadaThemeRegistry.Isa101, defaultLabel);

    public static IReadOnlyList<SymbolDescriptor> Search(string? query = null, SymbolCategory? category = null, string? standard = null)
    {
        IEnumerable<SymbolDescriptor> q = All;

        if (category.HasValue)
            q = q.Where(d => d.Category == category.Value);

        if (!string.IsNullOrWhiteSpace(standard))
            q = q.Where(d => d.Standard.Equals(standard.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(query))
        {
            string term = query.Trim();
            q = q.Where(d =>
                d.Id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.Description.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                d.Tags.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        return q.ToList();
    }
}
