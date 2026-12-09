using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using ScadaGraphics.Core.Catalog;
using ScadaGraphics.Core.Export;
using ScadaGraphics.Core.Ir;
using ScadaGraphics.Core.Rtpu;
using ScadaGraphics.Core.SvgHmi;
using ScadaGraphics.Core.Themes;

namespace ScadaGraphics.Core.Vault;

/// <summary>
/// Manages Git-friendly directory-backed SCADA symbol vaults (<c>vault.json</c>, per-symbol JSON +
/// source <c>.svghmi</c>/<c>.svg</c>, custom themes, and project export packs under <c>packs/*.pack.json</c>).
/// </summary>
public static partial class SymbolVaultService
{
    public const string VaultIndexFileName = "vault.json";
    public const string SymbolsDirName = "symbols";
    public const string PacksDirName = "packs";
    public const string ThemesDirName = "themes";

    public static SymbolVault InitializeVault(
        string rootDirectory,
        string name = "SCADA Symbol Library",
        bool seedBuiltinCatalog = true,
        ScadaTheme? seedTheme = null)
    {
        string fullRoot = Path.GetFullPath(rootDirectory);
        Directory.CreateDirectory(fullRoot);
        Directory.CreateDirectory(Path.Combine(fullRoot, SymbolsDirName));
        Directory.CreateDirectory(Path.Combine(fullRoot, PacksDirName));
        Directory.CreateDirectory(Path.Combine(fullRoot, ThemesDirName));

        ScadaTheme theme = seedTheme ?? ScadaThemeRegistry.Isa101;
        var vault = new SymbolVault
        {
            RootDirectory = fullRoot,
            Index = new VaultIndex
            {
                Name = name,
                DefaultThemeId = theme.Id,
                UpdatedUtc = DateTime.UtcNow
            }
        };

        if (seedBuiltinCatalog)
        {
            foreach (SymbolDescriptor desc in SymbolCatalog.All)
            {
                ScadaSymbolDocument doc = SymbolCatalog.Generate(desc.Id, theme);
                string svghmi = SvgHmiCompiler.CompileWidget(doc);
                var entry = new VaultSymbolEntry
                {
                    Id = desc.Id,
                    Name = desc.Name,
                    DisplayName = desc.DisplayName,
                    Category = desc.Category.ToString(),
                    Standard = desc.Standard,
                    Version = "1.0.0",
                    Description = desc.Description,
                    Tags = [.. desc.Tags],
                    SourceKind = VaultSymbolSourceKind.Parametric,
                    GeneratorId = desc.Id,
                    SourceFileName = "source.svghmi"
                };
                WriteSymbolToDisk(vault, entry, svghmi);
                vault.Symbols.Add(entry);
            }

            var starterPack = new ProjectExportPack
            {
                PackId = "plant-standard",
                Name = "Plant Standard Equipment Pack",
                Description = "Starter project pack covering bulk handling, rotating drives, valves, and ISA-5.1 instrumentation.",
                Target = ScadaTarget.WinCcUnified,
                ThemeId = theme.Id,
                SymbolIds =
                [
                    "silo-conical", "bunker-hopper", "weigh-hopper", "bucket-elevator",
                    "screw-conveyor", "belt-conveyor", "centrifugal-pump", "centrifugal-fan",
                    "electric-motor", "motorized-slide-gate", "diverter-2way",
                    "control-valve-pneumatic", "isa-instrument-pressure", "isa-instrument-level"
                ]
            };
            SavePack(vault, starterPack);
        }

        SaveVaultIndex(vault);
        return vault;
    }

    public static SymbolVault OpenVault(string rootDirectory)
    {
        string fullRoot = Path.GetFullPath(rootDirectory);
        string indexPath = Path.Combine(fullRoot, VaultIndexFileName);
        if (!File.Exists(indexPath))
            throw new FileNotFoundException($"No '{VaultIndexFileName}' found in '{fullRoot}'. Initialize a vault first.", indexPath);

        VaultIndex index = JsonSerializer.Deserialize<VaultIndex>(File.ReadAllText(indexPath), SymbolVault.JsonOptions)
            ?? new VaultIndex();

        var vault = new SymbolVault
        {
            RootDirectory = fullRoot,
            Index = index
        };

        string symbolsDir = Path.Combine(fullRoot, SymbolsDirName);
        if (Directory.Exists(symbolsDir))
        {
            foreach (string symDir in Directory.GetDirectories(symbolsDir).OrderBy(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string metaPath = Path.Combine(symDir, "symbol.json");
                if (!File.Exists(metaPath)) continue;
                var entry = JsonSerializer.Deserialize<VaultSymbolEntry>(File.ReadAllText(metaPath), SymbolVault.JsonOptions);
                if (entry is not null && !string.IsNullOrWhiteSpace(entry.Id))
                    vault.Symbols.Add(entry);
            }
        }

        string packsDir = Path.Combine(fullRoot, PacksDirName);
        if (Directory.Exists(packsDir))
        {
            foreach (string packFile in Directory.GetFiles(packsDir, "*.pack.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var pack = JsonSerializer.Deserialize<ProjectExportPack>(File.ReadAllText(packFile), SymbolVault.JsonOptions);
                if (pack is not null && !string.IsNullOrWhiteSpace(pack.PackId))
                    vault.Packs.Add(pack);
            }
        }

        string themesDir = Path.Combine(fullRoot, ThemesDirName);
        if (Directory.Exists(themesDir))
        {
            foreach (string themeFile in Directory.GetFiles(themesDir, "*.theme.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    vault.CustomThemes.Add(ScadaTheme.LoadFromFile(themeFile));
                }
                catch
                {
                    // Skip malformed custom theme files rather than crashing vault load
                }
            }
        }

        return vault;
    }

    public static void SaveVaultIndex(SymbolVault vault)
    {
        vault.Index.UpdatedUtc = DateTime.UtcNow;
        vault.Index.Symbols = vault.Symbols
            .OrderBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .Select(s => s.ToSummary())
            .ToList();

        string indexPath = Path.Combine(vault.RootDirectory, VaultIndexFileName);
        File.WriteAllText(indexPath, JsonSerializer.Serialize(vault.Index, SymbolVault.JsonOptions));
    }

    public static IReadOnlyList<VaultSymbolEntry> Search(
        SymbolVault vault,
        string? query = null,
        string? category = null,
        string? standard = null,
        string? tag = null)
    {
        IEnumerable<VaultSymbolEntry> q = vault.Symbols;

        if (!string.IsNullOrWhiteSpace(category) && !category.Equals("All", StringComparison.OrdinalIgnoreCase))
            q = q.Where(s => s.Category.Equals(category.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(standard) && !standard.Equals("All", StringComparison.OrdinalIgnoreCase))
            q = q.Where(s => s.Standard.Equals(standard.Trim(), StringComparison.OrdinalIgnoreCase));

        if (!string.IsNullOrWhiteSpace(tag))
            q = q.Where(s => s.Tags.Any(t => t.Equals(tag.Trim(), StringComparison.OrdinalIgnoreCase)));

        if (!string.IsNullOrWhiteSpace(query))
        {
            string term = query.Trim();
            q = q.Where(s =>
                s.Id.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Description.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Category.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Standard.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                s.Tags.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        return q.OrderBy(s => s.Category, StringComparer.OrdinalIgnoreCase)
                .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToList();
    }

    public static string GetSymbolSourcePath(SymbolVault vault, VaultSymbolEntry entry) =>
        Path.Combine(vault.RootDirectory, SymbolsDirName, entry.Id, entry.SourceFileName);

    /// <summary>
    /// Resolves the live <c>.svghmi</c> (or <c>.svg</c>) XML for a vault symbol.
    /// For parametric symbols, regenerates using the active <paramref name="theme"/> and applies any saved parameter overrides.
    /// For imported or custom-edited symbols, reads the stored source XML from disk.
    /// </summary>
    public static string ResolveSymbolXml(
        SymbolVault vault,
        VaultSymbolEntry entry,
        ScadaTheme theme,
        SvgHmiDtdVersion dtdVersion = SvgHmiDtdVersion.Svg14)
    {
        if (entry.SourceKind == VaultSymbolSourceKind.Parametric &&
            !string.IsNullOrWhiteSpace(entry.GeneratorId) &&
            SymbolCatalog.TryGetGenerator(entry.GeneratorId, out ISymbolGenerator gen))
        {
            ScadaSymbolDocument doc = gen.Generate(theme, entry.DefaultLabel);
            doc.Id = entry.Id;
            doc.Name = entry.Name;
            doc.DisplayName = entry.DisplayName;
            doc.Version = entry.Version;

            foreach (var kv in entry.ParameterOverrides)
            {
                HmiParamDef? existing = doc.Parameters.FirstOrDefault(p => p.Name.Equals(kv.Key, StringComparison.Ordinal));
                if (existing is not null)
                    existing.DefaultValue = kv.Value;
                else
                    doc.Parameters.Add(new HmiParamDef { Name = kv.Key, Type = "string", DefaultValue = kv.Value });
            }

            return SvgHmiCompiler.CompileWidget(doc, dtdVersion);
        }

        string path = GetSymbolSourcePath(vault, entry);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Symbol source file not found for '{entry.Id}'.", path);

        return File.ReadAllText(path);
    }

    public static (VaultSymbolEntry Entry, SanitizeResult? SanitizeResult) ImportExternalFile(
        SymbolVault vault,
        string filePath,
        string? customId = null,
        string category = "Imported",
        IEnumerable<string>? tags = null,
        bool autoSanitize = true,
        bool wrapAsWidget = true)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("External SVG/SVGHMI file not found.", filePath);

        string rawXml = File.ReadAllText(filePath);
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string baseName = Path.GetFileNameWithoutExtension(filePath);
        string id = SanitizeId(string.IsNullOrWhiteSpace(customId) ? baseName : customId);

        // Ensure unique ID if collision
        string uniqueId = id;
        int suffix = 2;
        while (vault.Symbols.Any(s => s.Id.Equals(uniqueId, StringComparison.OrdinalIgnoreCase)))
        {
            uniqueId = $"{id}-{suffix++}";
        }

        SanitizeResult? sanitizeResult = null;
        string finalXml = rawXml;
        bool isWidget = wrapAsWidget || ext == ".svghmi";

        if (autoSanitize)
        {
            sanitizeResult = SvgHmiSanitizer.Sanitize(rawXml, wrapAsWidget: isWidget, widgetName: baseName);
            finalXml = sanitizeResult.SanitizedXml;
        }

        var entry = new VaultSymbolEntry
        {
            Id = uniqueId,
            Name = baseName,
            DisplayName = baseName,
            Category = string.IsNullOrWhiteSpace(category) ? "Imported" : category.Trim(),
            Standard = "Custom",
            Version = "1.0.0",
            Description = $"Imported from {Path.GetFileName(filePath)}.",
            Tags = tags is not null ? [.. tags.Distinct(StringComparer.OrdinalIgnoreCase)] : ["imported"],
            SourceKind = isWidget ? VaultSymbolSourceKind.ImportedSvgHmi : VaultSymbolSourceKind.ImportedSvg,
            SourceFileName = isWidget ? "source.svghmi" : "source.svg",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        };

        WriteSymbolToDisk(vault, entry, finalXml);
        vault.Symbols.Add(entry);
        SaveVaultIndex(vault);
        return (entry, sanitizeResult);
    }

    public static (VaultSymbolEntry Entry, SanitizeResult? SanitizeResult) ImportXmlContent(
        SymbolVault vault,
        string xmlContent,
        string displayName,
        string? customId = null,
        string category = "Imported",
        string description = "",
        IEnumerable<string>? tags = null,
        VaultSymbolSourceKind sourceKind = VaultSymbolSourceKind.ImportedSvgHmi,
        bool autoSanitize = true,
        bool wrapAsWidget = true)
    {
        if (string.IsNullOrWhiteSpace(xmlContent))
            throw new ArgumentException("SVG/SVGHMI content cannot be empty.", nameof(xmlContent));

        string baseName = string.IsNullOrWhiteSpace(displayName) ? "ImportedSymbol" : displayName.Trim();
        string id = SanitizeId(string.IsNullOrWhiteSpace(customId) ? baseName : customId);

        string uniqueId = id;
        int suffix = 2;
        while (vault.Symbols.Any(s => s.Id.Equals(uniqueId, StringComparison.OrdinalIgnoreCase)))
        {
            uniqueId = $"{id}-{suffix++}";
        }

        SanitizeResult? sanitizeResult = null;
        string finalXml = xmlContent;
        if (autoSanitize)
        {
            sanitizeResult = SvgHmiSanitizer.Sanitize(xmlContent, wrapAsWidget: wrapAsWidget, widgetName: baseName);
            finalXml = sanitizeResult.SanitizedXml;
        }

        bool isWidgetFile = wrapAsWidget || sourceKind == VaultSymbolSourceKind.ImportedSvgHmi ||
            finalXml.Contains("<hmi:self", StringComparison.OrdinalIgnoreCase);
        var entry = new VaultSymbolEntry
        {
            Id = uniqueId,
            Name = baseName.Replace(" ", string.Empty),
            DisplayName = baseName,
            Category = string.IsNullOrWhiteSpace(category) ? "Imported" : category.Trim(),
            Standard = sourceKind == VaultSymbolSourceKind.ImportedCad ? "CAD" : "Custom",
            Version = "1.0.0",
            Description = string.IsNullOrWhiteSpace(description) ? $"Imported symbol '{baseName}'." : description,
            Tags = tags is not null ? [.. tags.Distinct(StringComparer.OrdinalIgnoreCase)] : ["imported"],
            SourceKind = sourceKind,
            SourceFileName = isWidgetFile ? "source.svghmi" : "source.svg",
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        };

        WriteSymbolToDisk(vault, entry, finalXml);
        vault.Symbols.Add(entry);
        SaveVaultIndex(vault);
        return (entry, sanitizeResult);
    }

    public static VaultSymbolEntry CloneVariant(
        SymbolVault vault,
        string sourceSymbolId,
        string newId,
        string newDisplayName,
        IReadOnlyDictionary<string, string>? paramOverrides = null,
        IEnumerable<string>? extraTags = null)
    {
        VaultSymbolEntry source = vault.Symbols.FirstOrDefault(s => s.Id.Equals(sourceSymbolId, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Source symbol '{sourceSymbolId}' not found in vault.");

        string cleanId = SanitizeId(newId);
        if (vault.Symbols.Any(s => s.Id.Equals(cleanId, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException($"Symbol ID '{cleanId}' already exists in vault.");

        var clone = new VaultSymbolEntry
        {
            Id = cleanId,
            Name = newDisplayName.Replace(" ", ""),
            DisplayName = newDisplayName,
            Category = source.Category,
            Standard = source.Standard,
            Version = "1.0.0",
            Description = $"Variant of '{source.DisplayName}'. {source.Description}".Trim(),
            Tags = [.. source.Tags.Concat(extraTags ?? []).Distinct(StringComparer.OrdinalIgnoreCase)],
            SourceKind = source.SourceKind,
            GeneratorId = source.GeneratorId,
            VariantOf = source.Id,
            DefaultLabel = source.DefaultLabel,
            SourceFileName = source.SourceFileName,
            ParameterOverrides = new Dictionary<string, string>(source.ParameterOverrides, StringComparer.Ordinal),
            CreatedUtc = DateTime.UtcNow,
            UpdatedUtc = DateTime.UtcNow
        };

        if (paramOverrides is not null)
        {
            foreach (var kv in paramOverrides)
                clone.ParameterOverrides[kv.Key] = kv.Value;
        }

        string sourceXml;
        if (source.SourceKind == VaultSymbolSourceKind.Parametric &&
            !string.IsNullOrWhiteSpace(source.GeneratorId) &&
            SymbolCatalog.TryGetGenerator(source.GeneratorId, out _))
        {
            sourceXml = ResolveSymbolXml(vault, clone, ScadaThemeRegistry.Resolve(vault.Index.DefaultThemeId));
        }
        else
        {
            string rawSource = ResolveSymbolXml(vault, source, ScadaThemeRegistry.Resolve(vault.Index.DefaultThemeId));
            sourceXml = ApplyMetadataAndOverridesToXml(rawSource, clone);
        }

        WriteSymbolToDisk(vault, clone, sourceXml);
        vault.Symbols.Add(clone);
        SaveVaultIndex(vault);
        return clone;
    }

    private static string ApplyMetadataAndOverridesToXml(string xml, VaultSymbolEntry entry)
    {
        try
        {
            XDocument doc = RtpuSvgSimulator.ParseXmlSafely(xml);
            XElement? selfEl = doc.Root?.Element(SvgHmiNamespaces.Hmi + "self");
            if (selfEl is not null)
            {
                selfEl.SetAttributeValue("name", entry.Name);
                selfEl.SetAttributeValue("displayName", entry.DisplayName);

                foreach (var kv in entry.ParameterOverrides)
                {
                    XElement? p = selfEl.Elements(SvgHmiNamespaces.Hmi + "paramDef")
                        .FirstOrDefault(e => string.Equals(e.Attribute("name")?.Value, kv.Key, StringComparison.Ordinal));
                    if (p is not null)
                        p.SetAttributeValue("default", kv.Value);
                }
            }

            return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + doc.ToString(SaveOptions.None);
        }
        catch
        {
            return xml;
        }
    }

    public static void UpdateSymbolSourceXml(SymbolVault vault, string symbolId, string updatedXml, bool detachFromParametric = true)
    {
        VaultSymbolEntry entry = vault.Symbols.FirstOrDefault(s => s.Id.Equals(symbolId, StringComparison.OrdinalIgnoreCase))
            ?? throw new KeyNotFoundException($"Symbol '{symbolId}' not found in vault.");

        if (detachFromParametric && entry.SourceKind == VaultSymbolSourceKind.Parametric)
            entry.SourceKind = VaultSymbolSourceKind.ImportedSvgHmi;

        entry.UpdatedUtc = DateTime.UtcNow;
        WriteSymbolToDisk(vault, entry, updatedXml);
        SaveVaultIndex(vault);
    }

    public static void UpdateSymbolParameters(SymbolVault vault, VaultSymbolEntry entry, ScadaTheme theme)
    {
        entry.UpdatedUtc = DateTime.UtcNow;
        string xml = ResolveSymbolXml(vault, entry, theme);
        WriteSymbolToDisk(vault, entry, xml);
        SaveVaultIndex(vault);
    }

    public static bool DeleteSymbol(SymbolVault vault, string symbolId)
    {
        VaultSymbolEntry? entry = vault.Symbols.FirstOrDefault(s => s.Id.Equals(symbolId, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return false;

        vault.Symbols.Remove(entry);
        string dir = Path.Combine(vault.RootDirectory, SymbolsDirName, entry.Id);
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);

        SaveVaultIndex(vault);
        return true;
    }

    public static void SavePack(SymbolVault vault, ProjectExportPack pack)
    {
        pack.PackId = SanitizeId(pack.PackId);
        string packsDir = Path.Combine(vault.RootDirectory, PacksDirName);
        Directory.CreateDirectory(packsDir);
        string path = Path.Combine(packsDir, $"{pack.PackId}.pack.json");
        File.WriteAllText(path, JsonSerializer.Serialize(pack, SymbolVault.JsonOptions));

        int existingIdx = vault.Packs.FindIndex(p => p.PackId.Equals(pack.PackId, StringComparison.OrdinalIgnoreCase));
        if (existingIdx >= 0) vault.Packs[existingIdx] = pack;
        else vault.Packs.Add(pack);
    }

    public static bool DeletePack(SymbolVault vault, string packId)
    {
        int idx = vault.Packs.FindIndex(p => p.PackId.Equals(packId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return false;
        string path = Path.Combine(vault.RootDirectory, PacksDirName, $"{vault.Packs[idx].PackId}.pack.json");
        if (File.Exists(path)) File.Delete(path);
        vault.Packs.RemoveAt(idx);
        return true;
    }

    public static List<HmiParamDef> ExtractParametersFromXml(string xml)
    {
        var list = new List<HmiParamDef>();
        try
        {
            XDocument doc = RtpuSvgSimulator.ParseXmlSafely(xml);
            if (doc.Root is null) return list;
            foreach (XElement p in doc.Root.Descendants(SvgHmiNamespaces.Hmi + "paramDef"))
            {
                string? name = p.Attribute("name")?.Value;
                if (string.IsNullOrWhiteSpace(name)) continue;
                list.Add(new HmiParamDef
                {
                    Name = name,
                    Type = p.Attribute("type")?.Value ?? "string",
                    DefaultValue = p.Attribute("default")?.Value ?? string.Empty
                });
            }
        }
        catch
        {
            // Return empty parameter list for malformed XML
        }
        return list;
    }

    private static void WriteSymbolToDisk(SymbolVault vault, VaultSymbolEntry entry, string xmlContent)
    {
        string symDir = Path.Combine(vault.RootDirectory, SymbolsDirName, entry.Id);
        Directory.CreateDirectory(symDir);
        File.WriteAllText(Path.Combine(symDir, "symbol.json"), JsonSerializer.Serialize(entry, SymbolVault.JsonOptions));
        File.WriteAllText(Path.Combine(symDir, entry.SourceFileName), xmlContent);
    }

    public static string SanitizeId(string raw)
    {
        string lower = raw.Trim().ToLowerInvariant();
        string cleaned = InvalidIdCharsRegex().Replace(lower, "-").Trim('-');
        return string.IsNullOrWhiteSpace(cleaned) ? "symbol" : cleaned;
    }

    [GeneratedRegex(@"[^a-z0-9\-_]+")]
    private static partial Regex InvalidIdCharsRegex();
}
