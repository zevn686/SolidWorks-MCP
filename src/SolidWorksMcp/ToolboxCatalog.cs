using System.Globalization;
using System.Text.RegularExpressions;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using static SolidWorksMcp.SolidWorksSession;
using Row = SolidWorksMcp.ToolboxDatabase.Row;

namespace SolidWorksMcp;

internal sealed record ToolboxSearch(string Query = "", string Standard = "GB", string? Size = null,
    bool SizingOnly = false, int Offset = 0, int Limit = 25);
internal sealed record ToolboxPart(string ItemId, string Standard = "GB", string? Size = null,
    double? LengthMm = null, string? Grade = null, string? Configuration = null);
internal sealed record ToolboxItem(string ItemId, string Title, string Master, string Data, string Rules)
{
    // Only enable size generation for families with known controller relationships.
    public bool CanSize => Data is "GB_DATA_Fastener_BOLT_STBAB" or "GB_DATA_Fastener_BOLT_SB"
        or "GB_DATA_Fastener_SCREWS_HSHCS" or "GB_DATA_Fastener_SCREWS_HSCHS" or "GB_DATA_Fastener_NUT_SNAB1"
        or "GB_DATA_Fastener_WASHER_PWNA" or "GB_DATA_Fastener_WASHER_SWCA" or "GB_DATA_Fastener_WASHER_SW"
        or "GB_DATA_Connecting_Piece_PIN_PPUS" or "GB_DATA_Connecting_Piece_PIN_DP" or "GB_DATA_BEARINGS_DGB";
}
internal sealed record ToolboxSpec(string Configuration, string PartNumber, Dictionary<string, double> DimensionsMm,
    string[] Suppress, string[] Unsuppress);

internal sealed partial class ToolboxCatalog : IDisposable
{
    private readonly ToolboxDatabase db;
    private readonly string browser;
    private readonly ISldWorks app;
    private readonly Dictionary<string, ToolboxItem[]> installed = new();
    internal string Root { get; }
    internal bool HasGB => Standards().Any(row => row["Name"] == "GB");

    internal ToolboxCatalog(ISldWorks app)
    {
        this.app = app;
        Compatibility.RequireToolbox(app.RevisionNumber());
        var path = Compatibility.Setting("SW_MCP_TOOLBOX") ?? app.GetUserPreferenceStringValue((int)swUserPreferenceStringValue_e.swHoleWizardToolBoxFolder);
        RequireDesign(Path.IsPathFullyQualified(path), "Set the Hole Wizard/Toolbox folder in SOLIDWORKS.");
        // This preference can point directly to lang\english in SW 2024.
        var location = new DirectoryInfo(path);
        bool languageFolder = location.Parent?.Name.Equals("lang", StringComparison.OrdinalIgnoreCase) == true;
        Root = languageFolder ? location.Parent!.Parent!.FullName : location.FullName;
        browser = Path.Combine(Root, "browser");
        var file = Path.Combine(languageFolder ? location.FullName : Path.Combine(Root, "lang", "english"), "swbrowser.sldedb");
        RequireDesign(Directory.Exists(browser) && File.Exists(file), "Missing Toolbox browser or database in " + Root);
        db = new ToolboxDatabase(file);
    }

    public void Dispose() => db.Dispose();
    private static string Key(string text) => text.Replace("®", "").Replace(" ", "").ToUpperInvariant();
    private Row[] Standards() => db.Rows("Standards").Where(r => r["Installed"] == "1" && r["IsToolbox"] == "1").ToArray();

    private IEnumerable<ToolboxItem> Items(string standard)
    {
        // Lifetime is one request. Do not rescan the entire browser for every repeated hole.
        string key = Key(standard);
        if (!installed.TryGetValue(key, out var items))
            installed[key] = items = ReadItems(standard).ToArray();
        return items;
    }

    private IEnumerable<ToolboxItem> ReadItems(string standard)
    {
        var std = Standards().SingleOrDefault(r => Key(r["Name"]) == Key(standard))
            ?? throw new InvalidOperationException("Unknown or disabled Toolbox standard: " + standard);
        // Some standards (e.g. ISO) store the filename without its subtype folder.
        // Only accept a unique leaf in that standard. Never follow a directory link.
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        var files = Directory.EnumerateFiles(browser, "*.sldprt", options).ToLookup(
            f => Path.GetRelativePath(browser, f).Split('\\')[0] + "\\" + Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
        string Expand(string table) => table.StartsWith('+') ? std["TableNamePrefix"] + table[1..] : table;
        foreach (var table in db.Rows(std["CategoryID"]).Where(r => r["IsToolbox"] == "1").Select(r => r["TypeID"]).Distinct())
        foreach (var row in db.Rows(table))
        {
            var relative = row["Filename"];
            if (!relative.EndsWith(".sldprt", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(row["PartNumberID"])) continue;
            RequireDesign(!Path.IsPathRooted(relative) && !relative.Contains(':') &&
                relative.Split('\\','/').All(s => s is not ("" or "." or "..")), "Invalid Toolbox master path.");
            var candidates = files[relative.Split('\\','/')[0] + "\\" + Path.GetFileName(relative)].ToArray();
            var master = candidates.Length == 1 ? candidates[0] :
                candidates.SingleOrDefault(f => f.Equals(Path.GetFullPath(relative, browser), StringComparison.OrdinalIgnoreCase));
            if (master == null) continue;
            yield return new(row["PartNumberID"], row["Title"].Trim(), master, Expand(row["DataTable"]), Expand(row["ConfigurationTable"]));
        }
    }

    internal ToolboxItem Find(ToolboxPart request)
    {
        var matches = Items(request.Standard).Where(x => x.ItemId.Equals(request.ItemId, StringComparison.OrdinalIgnoreCase)).ToArray();
        RequireDesign(matches.Length == 1, "Supply one exact installed itemId from sw_toolbox_search.");
        return matches[0];
    }

    private string[] SavedConfigurations(ToolboxItem item) =>
        (app.GetConfigurationNames(item.Master) as string[] ?? [])
            .Where(n => !n.Equals("Default", StringComparison.OrdinalIgnoreCase) && !n.Equals("PreviewCfg", StringComparison.OrdinalIgnoreCase)).ToArray();

    internal object Search(ToolboxSearch request)
    {
        RequireDesign(request.Limit is > 0 and <= 100 && request.Offset >= 0, "Expected limit 1..100 and offset >= 0.");
        var query = Key(request.Query);
        var matches = Items(request.Standard).Where(x => (!request.SizingOnly || x.CanSize) &&
            (Key(x.ItemId).Contains(query) || Key(x.Title).Contains(query))).OrderByDescending(x => x.CanSize)
            .ThenBy(x => x.Title, StringComparer.OrdinalIgnoreCase).ToArray();
        var items = matches.Skip(request.Offset).Take(request.Limit).ToArray();
        var item = matches.Length == 1 ? matches[0] : null;
        RequireDesign(request.Size == null || item is { CanSize: true }, "For size options, search by one size-enabled itemId.");
        return new
        {
            standards = Standards().Select(s => s["Name"]).ToArray(), request.Standard, total = matches.Length,
            items = items.Select(x => new { x.ItemId, x.Title, x.CanSize }).ToArray(),
            configurations = item == null ? null : SavedConfigurations(item),
            sizes = item is { CanSize: true } ? Sizes(item).Select(s => s["Size"]).Distinct().ToArray() : null,
            lengths = request.Size == null ? null : Lengths(item!, Size(item!, request.Size))
                .Select(r => new { lengthMm = Number(r["Length"]), grade = r.GetValueOrDefault("Style") })
                .OrderBy(r => r.lengthMm).ToArray()
        };
    }

    private IEnumerable<Row> Sizes(ToolboxItem item)
    {
        if (item.Data != "GB_DATA_BEARINGS_DGB") return db.Rows(item.Data);
        var series = db.Rows(item.Data).Select(r => r["catena"]).ToHashSet();
        return db.Rows(item.Data + "_DATA").Where(r => series.Contains(r["catena"]));
    }

    private Row Size(ToolboxItem item, string input)
    {
        string size = Key(input);
        if (item.Data.StartsWith("GB_DATA_Fastener_WASHER_") && size.StartsWith('M')) size = size[1..];
        return Sizes(item).SingleOrDefault(s => Key(s["Size"]) == size)
            ?? throw new InvalidOperationException($"Unavailable Toolbox size {input} for {item.Title}.");
    }

    private static string? LengthTable(ToolboxItem item) => item.Data switch
    {
        "GB_DATA_Fastener_BOLT_STBAB" or "GB_DATA_Fastener_BOLT_SB" => item.Data + "_LD",
        "GB_DATA_Fastener_SCREWS_HSHCS" or "GB_DATA_Fastener_SCREWS_HSCHS" => item.Data + "_LENGTH",
        "GB_DATA_Connecting_Piece_PIN_PPUS" or "GB_DATA_Connecting_Piece_PIN_DP" => item.Data + "_L",
        _ => null
    };

    private IEnumerable<Row> Lengths(ToolboxItem item, Row size) => LengthTable(item) is { } table
        ? db.Rows(table).Where(r => r["Size"] == size["Size"]) : [];

    private static double Number(string value) =>
        double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) ? n
            : throw new InvalidOperationException("Invalid Toolbox numeric field: " + value);

    internal ToolboxSpec Resolve(ToolboxItem item, ToolboxPart request)
    {
        if (request.Configuration is { } saved)
        {
            RequireDesign(request.Size == null && request.LengthMm == null && request.Grade == null &&
                SavedConfigurations(item).Contains(saved), "Choose an existing named configuration alone, excluding default and preview.");
            return new(saved, saved, [], [], []);
        }
        RequireDesign(item.CanSize && request.Size != null, "Select a saved configuration or supply a size for a size-enabled item.");
        var size = Size(item, request.Size!);
        var sources = new Dictionary<string, Row>(StringComparer.OrdinalIgnoreCase) { [""] = size };
        var values = new Dictionary<int, string> { [1] = size["Size"], [2] = size["Size"] };
        if (item.Data == "GB_DATA_BEARINGS_DGB") sources[item.Data + "_DATA"] = size;
        if (LengthTable(item) is { } lengthTable)
        {
            var lengths = Lengths(item, size).Where(r => Number(r["Length"]) == request.LengthMm &&
                (request.Grade == null || r.GetValueOrDefault("STYLE") == request.Grade)).ToArray();
            RequireDesign(lengths.Length == 1, "Select an exact available lengthMm and product grade from sw_toolbox_search.");
            var length = sources[lengthTable] = lengths[0];
            values[20] = values[23] = values[100] = length["Length"];
            if (length.TryGetValue("STYLE", out var style))
            {
                values[60] = style;
                var head = item.Data + "_FZ";
                sources[head] = db.Rows(head).Single(r => r["Size"] == size["Size"] && r["STYLE"] == style);
            }
        }
        else RequireDesign(request.LengthMm == null && request.Grade == null, "This item has no length or product grade input.");

        string[] suppress = [], unsuppress = [];
        if (size.TryGetValue("Pitch", out var pitch))
        {
            sources["GB_DATA_THRD"] = db.Rows("GB_DATA_THRD").Single(r => r["Size"] == size["Size"] && Number(r["TPU"]) == Number(pitch));
            var thread = db.Rows("GB_DATA_SUPPRESSION").Single(r => r["Thread_Types"] == "SimCosSch" && r["Thread_Display"] == "Cosmetic");
            suppress = thread["OffFeatures"].Split(',', StringSplitOptions.RemoveEmptyEntries);
            unsuppress = thread["OnFeatures"].Split(',', StringSplitOptions.RemoveEmptyEntries);
            values[728] = thread["DescriptionPreFix"];
        }

        var rules = db.Rows(item.Rules).ToDictionary(r => r["Grid_Item_Number"]);
        var dimensions = new Dictionary<string, double>();
        foreach (var rule in rules.Values)
        {
            var parameter = rule["Dimension"];
            if (parameter is "" or "SUPPRESSION") continue;
            var field = Regex.Match(rule["ValueList"], @"^\{\[(\w+)\]\}$");
            RequireDesign(field.Success && rule["NoUnitConversion"] == "0", "Unsupported Toolbox dimension rule: " + parameter);
            var source = rule["AltDataSource"].Replace("+", "GB_");
            dimensions.Add(parameter, Number(sources[source][field.Groups[1].Value]));
        }
        RequireDesign(dimensions.Count > 0, "No driving Toolbox dimensions found.");
        string Format(string id) => Regex.Replace(rules[id]["ValueList"].Trim('{', '}').Trim(), @"<grid(\d+)>",
            match => values[int.Parse(match.Groups[1].Value)], RegexOptions.IgnoreCase);
        values[900] = item.Data == "GB_DATA_Fastener_NUT_SNAB1"
            ? (size["Grade"] == "B" ? "B " : "") + size["SIZE"] : Format("900");
        return new(Format("999"), Format("910"), dimensions, suppress, unsuppress);
    }
}
