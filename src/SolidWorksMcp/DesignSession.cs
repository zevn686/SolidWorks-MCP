using System.Text.Json;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksMcp;

internal sealed partial class SolidWorksSession
{
    internal static void RequireDesign(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private string DesignFolder(string name)
    {
        RequireDesign(!string.IsNullOrWhiteSpace(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && name == name.Trim() && !name.EndsWith('.') && name.Length <= 80, "Invalid case name.");
        foreach (var reserved in new[] { "CON", "PRN", "AUX", "NUL", "CONIN$", "CONOUT$" }.Concat(
            Enumerable.Range(1, 9).SelectMany(i => new[] { $"COM{i}", $"LPT{i}" })))
            RequireDesign(!name.Split('.')[0].Equals(reserved, StringComparison.OrdinalIgnoreCase), "Reserved file name.");
        string directory = workspace;
        foreach (string segment in new[] { "artifacts", "cases", $"{name}-{Guid.NewGuid():N}" })
        {
            directory = Path.Combine(directory, segment);
            RequireDesign(!Directory.CreateDirectory(directory).Attributes.HasFlag(FileAttributes.ReparsePoint),
                $"Output cannot traverse a link: {directory}");
        }
        return directory;
    }

    private string ModelPath(string value) => WorkspaceDocument(value);

    private string WorkspaceDocument(string value, string? extension = null)
    {
        string full = Path.GetFullPath(value, workspace);
        var relative = Path.GetRelativePath(workspace, full);
        string actual = Path.GetExtension(full).ToUpperInvariant();
        RequireDesign(!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar)
            && relative != ".." && File.Exists(full) && (extension == null ? actual is ".SLDPRT" or ".SLDASM" : actual == extension),
            $"Expected a SOLIDWORKS {extension ?? "model"} in this workspace: {value}");
        var path = workspace;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
        {
            path = Path.Combine(path, segment);
            RequireDesign(!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint), $"Linked model path: {path}");
        }
        return full;
    }

    private static void CheckEvidence(DrawingDimension[] rows, bool building)
    {
        RequireDesign(rows.Select(d => d.Parameter).Distinct(StringComparer.OrdinalIgnoreCase).Count() == rows.Length,
            "Duplicate dimension parameter.");
        foreach (var d in rows)
        {
            RequireDesign(!string.IsNullOrWhiteSpace(d.Parameter) && !string.IsNullOrWhiteSpace(d.Basis),
                "Each dimension needs a parameter and drawing location or derivation.");
            RequireDesign(d.Source == SourceKind.Pending || d.Value is { } v && double.IsFinite(v),
                $"Missing nominal value for {d.Parameter}.");
            if (building && d.FitCritical)
                RequireDesign(d.Source != SourceKind.Pending && (d.Source == SourceKind.Drawing || d.Confirmed),
                    $"Confirm the fit-critical dimension {d.Parameter} before building.");
        }
    }

    private static void WriteDesignJson<T>(string path, T value) =>
        File.WriteAllText(path, JsonSerializer.Serialize(value, new JsonSerializerOptions(McpServer.DesignJson) { WriteIndented = true }));

    public object RecordDimensions(DimensionPlan plan)
    {
        CheckEvidence(plan.Dimensions, false);
        var path = Path.Combine(DesignFolder(plan.Name), "dimensions.json");
        WriteDesignJson(path, plan);
        return new
        {
            artifact = path,
            pending = plan.Dimensions.Where(d => d.Source == SourceKind.Pending ||
            d.FitCritical && d.Source == SourceKind.Derived && !d.Confirmed).ToArray()
        };
    }

    public object CreateDesignPart(PartRequest r)
    {
        CheckEvidence(r.Dimensions ?? [], true);
        foreach (var config in r.Configurations ?? []) CheckEvidence(config.Dimensions, true);
        RequireDesign(r.Steps.Length > 0, "Supply part steps.");
        return NewDesign(r.Name, swDocumentTypes_e.swDocPART, [], r, (doc, _) =>
        {
            SetProperties(doc, r.Properties);
            return DesignPart.Build(doc, r);
        });
    }

    public BuiltDesign CreateDesignAssembly(AssemblyRequest r)
    {
        var plan = AssemblyPlanner.Resolve(r);
        return NewDesign(r.Name, swDocumentTypes_e.swDocASSEMBLY, r.Components.Select(c => c.Path), r, (doc, models) =>
        {
            SetProperties(doc, r.Properties);
            return DesignAssembly.Build(doc, r, plan, p => models[ModelPath(p)]);
        });
    }

    private static void SetProperties(IModelDoc2 doc, Dictionary<string, string>? properties)
    {
        if (properties is null) return;
        var manager = doc.Extension.get_CustomPropertyManager("");
        foreach (var (key, value) in properties)
        {
            RequireDesign(!string.IsNullOrWhiteSpace(key) && value != null, "Invalid custom property.");
            int result = manager.Add3(key, (int)swCustomInfoType_e.swCustomInfoText, value,
                (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
            RequireDesign(result == (int)swCustomInfoAddResult_e.swCustomInfoAddResult_AddedOrChanged,
                $"Could not set custom property {key}: {result}.");
        }
    }

    public object CreateDesignDrawing(DrawingRequest r) =>
        NewDesign(r.Name, swDocumentTypes_e.swDocDRAWING, [r.Model], r,
            (doc, models) => DesignDrawing.Build(doc, models[ModelPath(r.Model)], r), r.Pdf, r.Preview);

    internal sealed record BuiltDesign(string Artifact, string Recipe, string? Pdf, string? Preview, int SaveWarnings, object Details);

    private BuiltDesign NewDesign<T>(string name, swDocumentTypes_e type, IEnumerable<string> references, T request,
        Func<IModelDoc2, Dictionary<string, IModelDoc2>, object> build, bool pdf = false, bool preview = false)
    {
        var paths = references.Select(ModelPath).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var app = Attach();
        var original = app.IActiveDoc2;
        var state = Describe(original);
        var models = new Dictionary<string, IModelDoc2>(StringComparer.OrdinalIgnoreCase);
        var owned = new List<IModelDoc2>();
        var prompt = (int)swUserPreferenceToggle_e.swInputDimValOnCreate;
        bool changePrompt = type == swDocumentTypes_e.swDocPART && app.GetUserPreferenceToggle(prompt);
        var (pref, ext) = type switch
        {
            swDocumentTypes_e.swDocPART => (swUserPreferenceStringValue_e.swDefaultTemplatePart, ".SLDPRT"),
            swDocumentTypes_e.swDocASSEMBLY => (swUserPreferenceStringValue_e.swDefaultTemplateAssembly, ".SLDASM"),
            _ => (swUserPreferenceStringValue_e.swDefaultTemplateDrawing, ".SLDDRW")
        };
        bool a3 = request is DrawingRequest { Paper: DrawingPaper.A3Landscape };
        var template = ReadTemplate(app, pref, a3);
        RequireDesign(template.Exists, "Missing GB template " + Path.GetFileName(template.Path) + ". Supply a GB template directory at installation.");
        bool batch = type == swDocumentTypes_e.swDocASSEMBLY && !app.CommandInProgress;
        try
        {
            if (batch) app.CommandInProgress = true;
            // Opening many part windows can exhaust SOLIDWORKS graphics resources.
            const int partType = (int)swDocumentTypes_e.swDocPART;
            bool hideParts = type == swDocumentTypes_e.swDocASSEMBLY && paths.Length > 1
                && paths.All(p=>Path.GetExtension(p).Equals(".SLDPRT",StringComparison.OrdinalIgnoreCase)) && app.GetDocumentVisible(partType);
            IModelDoc2 NewModel()
            {
                var prior = OpenDocuments(app).ToArray();
                var paper = a3 ? swDwgPaperSizes_e.swDwgPaperA3size :
                    request is DrawingRequest { Paper: DrawingPaper.A4Portrait }
                    ? swDwgPaperSizes_e.swDwgPaperA4sizeVertical : swDwgPaperSizes_e.swDwgPaperA4size;
                var created = app.NewDocument(template.Path, (int)paper,0,0) as IModelDoc2;
                RequireDesign(created != null && !prior.Contains(created) && created.GetType() == (int)type &&
                    string.IsNullOrEmpty(created.GetPathName()), $"Could not create {type} from {template.Path}.");
                owned.Add(created!);
                return created!;
            }
            var doc = hideParts ? NewModel() : null;
            try
            {
                if (hideParts) app.DocumentVisible(false,partType);
                foreach (var source in paths) models.Add(source, LoadDesignModel(app, source, owned));
            }
            finally
            {
                if (hideParts) app.DocumentVisible(true,partType);
            }
            if (doc == null) doc = NewModel();
            else
            {
                owned.Remove(doc);
                owned.Add(doc);
                RequireDesign(ReferenceEquals(app.IActiveDoc2,doc),"Lost the new assembly while loading its parts.");
            }
            if (changePrompt) app.SetUserPreferenceToggle(prompt, false);
            Compatibility.ApplyGB(doc!);
            var details = build(doc!, models);
            RequireDesign(doc!.ForceRebuild3(false), "Design rebuild failed.");
            var folder = DesignFolder(name);
            var path = Path.Combine(folder, name + "-" + Path.GetFileName(folder)[^8..] + ext);
            WriteDesignJson(Path.Combine(folder, "design.json"), request);
            int saveWarnings = SaveNewDocument(doc, path);
            string? pdfPath = null, previewPath = null;
            if (pdf || preview)
            {
                try
                {
                    CloseOwnedDocument(app, doc);
                    owned.Remove(doc);
                    var printable = ReopenDocument(app, path, swDocumentTypes_e.swDocDRAWING, true, out _);
                    owned.Add(printable);
                    if (!ReferenceEquals(app.IActiveDoc2, printable))
                    {
                        int errors = 0;
                        app.ActivateDoc3(printable.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref errors);
                        RequireDesign(errors == 0 && ReferenceEquals(app.IActiveDoc2, printable), "Could not activate drawing for PDF export.");
                    }
                    ((IDrawingDoc)printable).EditSheet();
                    RequireDesign(printable.ForceRebuild3(false), "The reopened drawing failed to rebuild.");
                    printable.GraphicsRedraw2();
                    if (preview)
                    {
                        previewPath = Path.ChangeExtension(path, ".png");
                        DesignDrawing.ExportPreview(app, printable, previewPath);
                    }
                    if (pdf)
                    {
                        pdfPath = Path.ChangeExtension(path, ".pdf");
                        DesignDrawing.ExportPdf(app, printable, pdfPath);
                    }
                }
                catch (Exception ex) { throw new InvalidOperationException($"Native drawing saved at {path}. Sheet export failed: {ex.Message}", ex); }
            }
            return new BuiltDesign(path, Path.Combine(folder, "design.json"), pdfPath, previewPath, saveWarnings, details);
        }
        finally
        {
            try
            {
                if (batch) app.CommandInProgress = false;
                if (changePrompt) app.SetUserPreferenceToggle(prompt, true);
            }
            finally
            {
                try { CloseOwned(app, owned); }
                finally { RestoreOriginal(app, original, state); }
            }
        }
    }

    private static void CloseOwned(ISldWorks app, List<IModelDoc2> docs)
    {
        for (int i = docs.Count - 1; i >= 0; i--) CloseOwnedDocument(app, docs[i]);
    }

    private static IModelDoc2 LoadDesignModel(ISldWorks app, string path, List<IModelDoc2> owned)
    {
        var open = OpenDocuments(app).ToArray();
        var model = open.SingleOrDefault(d => string.Equals(d.GetPathName(), path, StringComparison.OrdinalIgnoreCase));
        if (model is not null)
        {
            RequireDesign(!model.GetSaveFlag(), "Source has unsaved changes: " + path);
            return model;
        }
        RequireDesign(!open.Any(d => string.Equals(Path.GetFileNameWithoutExtension(d.GetTitle()),
            Path.GetFileNameWithoutExtension(path), StringComparison.OrdinalIgnoreCase)), "An open model has the same name: " + path);
        var type = Path.GetExtension(path).ToUpperInvariant() switch
        {
            ".SLDPRT" => swDocumentTypes_e.swDocPART,
            ".SLDASM" => swDocumentTypes_e.swDocASSEMBLY,
            _ => swDocumentTypes_e.swDocDRAWING
        };
        model = ReopenDocument(app, path, type, true, out _);
        owned.Add(model);
        return model;
    }

    public object InspectDesignPart(PartInspection r) => InspectModel(r.Path, ".SLDPRT", r.Configuration, false,
        (_, doc) => DesignInspection.Part(doc, r));

    public object InspectDesignAssembly(AssemblyInspection r) => InspectModel(r.Path, ".SLDASM", r.Configuration,
        r.Motions is { Length: > 0 } || r.InspectExploded, (app, doc) => new
        {
            motions = (r.Motions ?? []).Select(m => DesignInspection.Move(app.IGetMathUtility(), doc, m)).ToArray(),
            assembly = DesignAssembly.Inspect(doc, r.Gaps ?? [], r.IncludePoses),
            explodedViews = r.InspectExploded ? DesignAssembly.InspectExploded(doc) : null
        });

    public object InspectDesignDrawing(DrawingInspection r) => InspectModel(r.Path, ".SLDDRW", null,
        r.Probes is { Length: > 0 }, (_, doc) => DesignDrawing.Inspect(doc, r.Probes ?? []));

    public object CheckpointDrawing(ActiveDrawingCheckpoint request)
    {
        string source = WorkspaceDocument(request.Drawing, ".SLDDRW");
        string resume = ModelPath(request.Resume);
        var app = Attach();
        var active = app.IActiveDoc2;
        RequireDesign(active != null && active.GetPathName().Equals(source, StringComparison.OrdinalIgnoreCase),
            "The active drawing changed before the checkpoint.");
        var target = OpenDocuments(app).SingleOrDefault(d => d.GetPathName().Equals(resume, StringComparison.OrdinalIgnoreCase));
        RequireDesign(target != null && !target.GetSaveFlag(), "The resume model must already be open and saved.");
        string path = Path.Combine(DesignFolder(request.Name), Path.GetFileName(source));
        int errors = 0, warnings = 0;
        RequireDesign(active!.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
            (int)(swSaveAsOptions_e.swSaveAsOptions_Copy | swSaveAsOptions_e.swSaveAsOptions_Silent), null, ref errors, ref warnings)
            && errors == 0 && File.Exists(path) && active.GetPathName().Equals(source, StringComparison.OrdinalIgnoreCase),
            $"Could not create a drawing checkpoint (errors {errors}, warnings {warnings}).");
        app.ActivateDoc3(target!.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref errors);
        RequireDesign(errors == 0 && ReferenceEquals(app.IActiveDoc2, target) && !target.GetSaveFlag(),
            $"Drawing checkpoint saved at {path}. The resume model could not be activated.");
        return new { checkpoint = path, original = source, active = resume, saveWarnings = warnings };
    }

    private object InspectModel(string input, string extension, string? configuration, bool privateCopy,
        Func<ISldWorks, IModelDoc2, object> inspect)
    {
        var path = WorkspaceDocument(input, extension);
        var app = Attach();
        var original = app.IActiveDoc2;
        var state = Describe(original);
        var owned = new List<IModelDoc2>();
        var batch = privateCopy && extension == ".SLDASM" && !app.CommandInProgress;
        try
        {
            if (batch) app.CommandInProgress = true;
            var model = LoadDesignModel(app, path, owned);
            RequireDesign(!privateCopy || owned.Contains(model), "Close the document before requesting a private probe.");
            if (!ReferenceEquals(app.IActiveDoc2, model))
            {
                int errors = 0;
                app.ActivateDoc3(model.GetTitle(), false, (int)swRebuildOnActivation_e.swDontRebuildActiveDoc, ref errors);
                RequireDesign(errors == 0 && ReferenceEquals(app.IActiveDoc2, model), "Could not activate model for inspection.");
            }
            if (configuration is { } cfg && model.ConfigurationManager.ActiveConfiguration.Name != cfg)
            {
                RequireDesign(owned.Contains(model), "Close the model or activate the requested configuration before inspecting.");
                ModelSupport.Show(model, cfg);
            }
            if (privateCopy && extension == ".SLDASM") return inspect(app,model);
            var selections = model.ISelectionManager;
            selections.SuspendSelectionList();
            try { return inspect(app, model); }
            finally { selections.ResumeSelectionList2(false); }
        }
        finally
        {
            try { CloseOwned(app, owned); }
            finally
            {
                if (batch) app.CommandInProgress = false;
                RestoreOriginal(app, original, state);
            }
        }
    }
}
