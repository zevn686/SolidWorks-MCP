using Environment = System.Environment;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksMcp;

internal static class Compatibility
{
    // The installer checks the EXE and all three local PIAs before building.
    internal static readonly int Major = typeof(ISldWorks).Assembly.GetName().Version!.Major;
    internal static int Year => Major + 1992;
    internal static bool Matches(string revision) =>
        int.TryParse(revision.Split('.')[0], out int v) && v == Major && Major is >= 30 and <= 34;

    internal static void RequireMatch(string revision)
    {
        if (!Matches(revision))
            throw new InvalidOperationException($"Loaded Interop for {Year}, connected revision {revision}. Select the matching process or run Install again.");
    }

    internal static void RequireToolbox(string revision)
    {
        RequireMatch(revision);
        if (Year != 2024)
            throw new InvalidOperationException("Toolbox database automation is enabled only for the verified 2024 schema. Other modeling tools remain independent.");
    }

    internal static string ProgramData => Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.CommonApplicationData), "SOLIDWORKS", $"SOLIDWORKS {Year}");

    internal static string? Setting(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (!Path.IsPathFullyQualified(value)) throw new InvalidOperationException($"{name} requires an absolute directory.");
        return value;
    }

    internal static string? SheetFormat(bool a3)
    {
        string file = (a3 ? "a3" : "a4") + " - gb.slddrt";
        if (Setting("SW_MCP_GB_FORMATS") is string folder)
            return File.Exists(Path.Combine(folder, file)) ? Path.Combine(folder, file) : null;
        return new[] { "Chinese-Simplified", "english", "Chinese-Traditional" }
            .Select(lang => Path.Combine(ProgramData, "lang", lang, "sheetformat", file))
            .FirstOrDefault(File.Exists);
    }

    internal static string Standard(IModelDoc2 doc) =>
        ((swDetailingStandard_e)doc.Extension.GetUserPreferenceInteger(
            (int)swUserPreferenceIntegerValue_e.swDetailingDimensionStandard,
            (int)swUserPreferenceOption_e.swDetailingNoOptionSpecified)).ToString();

    internal static void ApplyGB(IModelDoc2 doc)
    {
        const int preference = (int)swUserPreferenceIntegerValue_e.swDetailingDimensionStandard;
        const int option = (int)swUserPreferenceOption_e.swDetailingNoOptionSpecified;
        const int gb = (int)swDetailingStandard_e.swDetailingStandardGB;
        if (doc.Extension.GetUserPreferenceInteger(preference, option) != gb)
            doc.Extension.SetUserPreferenceInteger(preference, option, gb);
        if (doc.Extension.GetUserPreferenceInteger(preference, option) != gb)
            throw new InvalidOperationException("Could not apply the GB detailing standard to the new document. Check the installed GB template.");
        doc.SetUnits((short)swLengthUnit_e.swMM, (short)swFractionDisplay_e.swDECIMAL, 0, 2, false);
    }
}

internal sealed partial class SolidWorksSession
{
    private static TemplateState ReadTemplate(ISldWorks app, swUserPreferenceStringValue_e preference, bool a3 = false)
    {
        string name = preference switch {
            swUserPreferenceStringValue_e.swDefaultTemplatePart => "gb_part.prtdot",
            swUserPreferenceStringValue_e.swDefaultTemplateAssembly => "gb_assembly.asmdot",
            _ => a3 ? "gb_a3.drwdot" : "gb_a4.drwdot"
        };
        if (Compatibility.Setting("SW_MCP_GB_TEMPLATES") is string manual)
        {
            var file = Path.Combine(manual, name);
            return new(file, File.Exists(file));
        }
        string current = app.GetUserPreferenceStringValue((int)preference) ?? "";
        if (Path.IsPathFullyQualified(current) && Path.GetDirectoryName(current) is string folder)
        {
            var file = Path.Combine(folder, name);
            if (File.Exists(file)) return new(file, true);
        }
        var path = Path.Combine(Compatibility.ProgramData, "templates", name);
        return new(path, File.Exists(path));
    }

    public object ReadStatus()
    {
        var app = Connect();
        string revision = app.RevisionNumber();
        bool match = Compatibility.Matches(revision);
        bool installed = false;
        string toolbox = "unverified-version";
        if (match && Compatibility.Year == 2024)
        {
            try
            {
                using var catalog = new ToolboxCatalog(app);
                installed = catalog.HasGB;
                toolbox = installed ? "ready" : "gb-unavailable";
            }
            catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException
                or ArgumentException or KeyNotFoundException or DllNotFoundException or System.Runtime.InteropServices.COMException)
            { toolbox = "unavailable"; }
        }
        bool Has(swUserPreferenceStringValue_e pref, bool a3 = false) => match && ReadTemplate(app, pref, a3).Exists;
        return new
        {
            revision, targetVersion = Compatibility.Year, matchesTargetVersion = match,
            experimental = Compatibility.Year != 2024, standard = "GB", units = "mm", projection = "firstAngle",
            hasActiveDocument = app.IActiveDoc2 != null, toolbox, toolboxGB = installed,
            defaultTemplates = new {
                part = Has(swUserPreferenceStringValue_e.swDefaultTemplatePart),
                assembly = Has(swUserPreferenceStringValue_e.swDefaultTemplateAssembly),
                drawing = Has(swUserPreferenceStringValue_e.swDefaultTemplateDrawing),
                drawingA3 = Has(swUserPreferenceStringValue_e.swDefaultTemplateDrawing, true),
                gbFormatA4 = Compatibility.SheetFormat(false) != null, gbFormatA3 = Compatibility.SheetFormat(true) != null
            }
        };
    }
}
