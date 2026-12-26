using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using static SolidWorksMcp.DesignReferences;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

internal sealed class DesignDrawing(IModelDoc2 doc, IModelDoc2 model)
{
    private IDrawingDoc Drawing => (IDrawingDoc)doc;
    private readonly Dictionary<string, IView> views = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IBomFeature> boms = new(StringComparer.OrdinalIgnoreCase);

    internal static object Build(IModelDoc2 doc, IModelDoc2 model, DrawingRequest request)
    {
        var builder = new DesignDrawing(doc, model);
        var drawing = builder.Drawing;
        bool a3 = request.Paper == DrawingPaper.A3Landscape;
        bool portrait = request.Paper == DrawingPaper.A4Portrait;
        double width = a3 ? 0.420 : portrait ? 0.210 : 0.297;
        double height = a3 || portrait ? 0.297 : 0.210;
        var paper = a3 ? swDwgPaperSizes_e.swDwgPaperA3size : portrait ?
            swDwgPaperSizes_e.swDwgPaperA4sizeVertical : swDwgPaperSizes_e.swDwgPaperA4size;
        string format = Compatibility.SheetFormat(a3) ??
            throw new InvalidOperationException("Missing GB sheet format. Supply a GB formats folder containing a4 - gb.slddrt or a3 - gb.slddrt.");
        RequireDesign(drawing.SetupSheet5(drawing.IGetCurrentSheet().GetName(), (int)paper,
            (int)swDwgTemplates_e.swDwgTemplateCustom, 1, 1, true, format, width, height, "", true), "Could not configure drawing sheet.");
        var sheet = drawing.IGetCurrentSheet();
        sheet.SheetFormatVisible = true;
        double actualWidth = 0, actualHeight = 0;
        sheet.GetSize(ref actualWidth, ref actualHeight);
        RequireDesign(Math.Abs(actualWidth-width) < 1e-5 && Math.Abs(actualHeight-height) < 1e-5
            && ((double[])sheet.GetProperties2())[4] != 0 && sheet.SheetFormatVisible,
            $"The installed GB format is {actualWidth*1000:0} x {actualHeight*1000:0} mm. Select the matching paper (normally A4Portrait or A3Landscape) and first-angle format.");
        Compatibility.ApplyGB(doc);
        foreach (var step in request.Steps)
        {
            doc.ClearSelection2(true);
            try { builder.Execute(step); }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            { throw new InvalidOperationException($"Drawing step '{step}': {ex.Message}", ex); }
        }
        RequireDesign(builder.views.Count > 0, "Drawing needs a view.");
        RequireDesign(doc.EditRebuild3(), "Could not rebuild drawing views.");
        foreach (var (name, view) in builder.views)
        {
            var bounds = (double[])view.GetOutline();
            RequireDesign(bounds[0] >= 0 && bounds[1] >= 0 && bounds[2] <= width && bounds[3] <= height,
                "View outside GB sheet: " + name);
        }
        drawing.EditSheet();
        drawing.ActivateView("");
        if (request.Title is { } title)
            builder.DrawTitle(title, width, height);
        drawing.EditSheet();
        doc.ClearSelection2(true);
        doc.ViewZoomtofit2();
        return new { views = builder.views.Keys.ToArray(), bomViews = builder.boms.Keys.ToArray(),
            nativeViewNames = builder.views.ToDictionary(v => v.Key, v => v.Value.GetName2()) };
    }

    private void DrawTitle(DrawingTitle title, double width, double height)
    {
        // Keep the local GB border and title block intact. Use a separate heading
        // so custom property bindings in the sheet format stay editable.
        var props = doc.Extension.get_CustomPropertyManager("");
        foreach (var (field, value) in new[] { ("名称", title.Title), ("图号", title.Number),
            ("版次", title.Revision), ("图样名称", title.Title), ("图样代号", title.Number), ("图种", title.DocumentType) })
            props.Add3(field, (int)swCustomInfoType_e.swCustomInfoText, value,
                (int)swCustomPropertyAddOption_e.swCustomPropertyReplaceValue);
        Drawing.EditTemplate();
        try
        {
            for (var note = Drawing.IGetFirstView().IGetFirstNote(); note != null; note = note.IGetNext())
            {
                var key = note.GetText().Trim(' ', '"');
                if (key.Contains("图样名称")) key = "图样名称";
                if (key.Contains("图样代号")) key = "图样代号";
                if (key is "图样名称" or "图样代号") note.PropertyLinkedText = "$PRP:\"" + key + "\"";
            }
        }
        finally { Drawing.EditSheet(); Drawing.ActivateView(""); }
        DrawingSupport.Note(doc, $"{title.Number}  {title.Title}  {title.DocumentType}   版次 {title.Revision}",
            width > 0.4 ? 0.110 : 0.030, height - 0.015, 0.004, true);
    }

    internal static void ExportPdf(ISldWorks app, IModelDoc2 doc, string path)
    {
        var data = app.GetExportFileData((int)swExportDataFileType_e.swExportPdfData) as IExportPdfData;
        if (data != null) data.ViewPdfAfterSaving = false;
        doc.ClearSelection2(true);
        int errors = 0, warnings = 0;
        var export = Path.ChangeExtension(path, ".export.pdf");
        bool saved = doc.Extension.SaveAs3(export, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
            (int)swSaveAsOptions_e.swSaveAsOptions_Silent, data, null, ref errors, ref warnings);
        if (saved && errors == 0 && File.Exists(export) && new FileInfo(export).Length > 8)
        {
            File.Move(export, path);
            return;
        }

        if (File.Exists(export)) File.Delete(export);
        // Some workstations expose the SOLIDWORKS export interface without a working PDF translator.
        Console.Error.WriteLine($"Native PDF export unavailable (errors {errors}, warnings {warnings}). Printing the sheet to PDF.");
        DrawingSupport.PrintPdf(doc, path, scaleToFit: true);
        // The virtual driver can report success for its empty-page stub.
        if (new FileInfo(path).Length < 1024)
        {
            var contents = System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(path));
            if (contents.Contains("/Producer (Microsoft: Print To PDF)") &&
                System.Text.RegularExpressions.Regex.IsMatch(contents, @"<<\s*>>\s*endobj"))
            {
                File.Delete(path);
                throw new InvalidOperationException("Microsoft Print to PDF returned an empty sheet.");
            }
        }
    }

    internal static void ExportPreview(ISldWorks app, IModelDoc2 doc, string path)
    {
        var integers = new[]
        {
            (Pref: (int)swUserPreferenceIntegerValue_e.swTiffScreenOrPrintCapture, Value: 1),
            (Pref: (int)swUserPreferenceIntegerValue_e.swTiffPrintDPI, Value: 300),
            (Pref: (int)swUserPreferenceIntegerValue_e.swTiffImageType, Value: (int)swTiffImageType_e.swTiffImageRGB)
        };
        var toggles = new[]
        {
            (Pref: (int)swUserPreferenceToggle_e.swTiffPrintUseSheetSize, Value: true),
            (Pref: (int)swUserPreferenceToggle_e.swTiffPrintAllSheets, Value: false),
            (Pref: (int)swUserPreferenceToggle_e.swTIFExportIncludeDrawingsPaperColor, Value: false)
        };
        var previousIntegers = integers.Select(p => (p.Pref, Value: app.GetUserPreferenceIntegerValue(p.Pref))).ToArray();
        var previousToggles = toggles.Select(p => (p.Pref, Value: app.GetUserPreferenceToggle(p.Pref))).ToArray();
        try
        {
            foreach (var p in integers) app.SetUserPreferenceIntegerValue(p.Pref, p.Value);
            foreach (var p in toggles) app.SetUserPreferenceToggle(p.Pref, p.Value);
            int errors = 0, warnings = 0;
            RequireDesign(doc.Extension.SaveAs(path, (int)swSaveAsVersion_e.swSaveAsCurrentVersion,
                (int)swSaveAsOptions_e.swSaveAsOptions_Silent, null, ref errors, ref warnings) &&
                errors == 0 && File.Exists(path), $"Sheet image export failed (errors {errors}, warnings {warnings}).");
        }
        finally
        {
            foreach (var p in previousToggles) app.SetUserPreferenceToggle(p.Pref, p.Value);
            foreach (var p in previousIntegers) app.SetUserPreferenceIntegerValue(p.Pref, p.Value);
        }
    }

    private IView Activate(string name)
    {
        RequireDesign(views.TryGetValue(name, out var v) && Drawing.ActivateView(v.GetName2()), "Unknown drawing view: " + name);
        return v!;
    }

    private void Add(string name, IView? v, bool derived = false)
    {
        RequireDesign(v != null, "SOLIDWORKS did not create view: " + name);
        // Section and detail views can retain names derived from their cutting labels.
        if (!derived)
            RequireDesign(v!.GetName2() == name || v.SetName2(name), "Could not name view: " + name);
        views.Add(name, v!);
    }

    private void CenterView(IView view, XY position)
    {
        RequireDesign(doc.EditRebuild3(), "Could not update derived view bounds.");
        var bounds = (double[])view.GetOutline();
        var current = (double[])view.Position;
        view.Position = new[]
        {
            current[0] + Mm(position.X) - (bounds[0] + bounds[2]) / 2,
            current[1] + Mm(position.Y) - (bounds[1] + bounds[3]) / 2
        };
    }

    private void Edge(IView view, DrawingEdge input, bool append)
    {
        if (input.At is { } point)
        {
            RequireDesign(input.Name == null && input.Component == null && input.ModelAt == null, "Specify only one edge locator.");
            RequireDesign(doc.Extension.SelectByID2("", "EDGE", Mm(point.X), Mm(point.Y), 0, append, 0, null, 0),
                $"No drawing edge at sheet pick ({point.X}, {point.Y}) in {view.GetName2()}.");
            var selection = doc.ISelectionManager;
            var owner = selection.GetSelectedObjectsDrawingView2(selection.GetSelectedObjectCount2(-1), -1);
            RequireDesign(owner?.GetName2() == view.GetName2(), "Selected edge belongs to a different view.");
            return;
        }
        if (input.ModelAt is { } modelPoint)
        {
            RequireDesign(input.Name == null && (model is IAssemblyDoc) == (input.Component != null),
                "Model picks need a component name in assembly views.");
            var components = (view.GetVisibleComponents() as object[] ?? []).Cast<IComponent2>();
            if (input.Component is { } name)
                components = components.Where(c => string.Equals(c.Name2.Split('/').Last(), name, StringComparison.OrdinalIgnoreCase));
            var matches = components.SelectMany(component =>
                (view.GetVisibleEntities2((Component2)component, (int)swViewEntityType_e.swViewEntityType_Edge) as object[] ?? []).Cast<IEdge>())
                .Where(edge =>
                {
                    var p = edge.GetClosestPointOn(Mm(modelPoint.X), Mm(modelPoint.Y), Mm(modelPoint.Z)) as double[];
                    return p is { Length: >= 3 } && Math.Abs(p[0] - Mm(modelPoint.X)) < 1e-6 &&
                        Math.Abs(p[1] - Mm(modelPoint.Y)) < 1e-6 && Math.Abs(p[2] - Mm(modelPoint.Z)) < 1e-6;
                }).ToArray();
            RequireDesign(matches.Length == 1 && view.SelectEntity(matches[0], append),
                $"Expected one visible edge at model pick {modelPoint} in {view.GetName2()}, found {matches.Length}.");
            return;
        }
        RequireDesign(!string.IsNullOrWhiteSpace(input.Name), "Supply a named edge or sheet pick.");
        IComponent2? c = null;
        IModelDoc2? source = model;
        if (model is IAssemblyDoc assembly)
        {
            c = ((assembly.GetComponents(false) as object[]) ?? []).Cast<IComponent2>()
                .SingleOrDefault(i => string.Equals(i.Name2, input.Component, StringComparison.OrdinalIgnoreCase));
            source = c?.GetModelDoc2() as IModelDoc2;
        }
        else RequireDesign(input.Component == null, "Part view edges have no component.");
        var edge = (source as IPartDoc)?.IGetEntityByName(input.Name!, (int)swSelectType_e.swSelEDGES);
        object? entity = c != null && edge != null ? c.GetCorrespondingEntity(edge) : edge;
        RequireDesign(entity != null && view.SelectEntity(entity, append), "Could not select drawing edge " + input.Name);
    }

    private void Execute(DrawingStep s)
    {
        switch (s)
        {
            case ModelView p:
                string orientation = ((string[])model.GetModelViewNames())[(int)p.Orientation];
                var v = Drawing.CreateDrawViewFromModelView3(model.GetPathName(), orientation, Mm(p.Position.X), Mm(p.Position.Y), 0);
                Add(p.Name, v);
                if (views.Count == 1)
                    RequireDesign(Drawing.IGetCurrentSheet().SetScale(1, 1, false, false), "Could not restore the declared sheet scale.");
                if (p.Configuration != null)
                {
                    RequireDesign(model.GetConfigurationByName(p.Configuration) != null, "Unknown view configuration: " + p.Configuration);
                    v.ReferencedConfiguration = p.Configuration;
                    RequireDesign(v.ReferencedConfiguration == p.Configuration, "Drawing rejected configuration " + p.Configuration);
                }
                v.UseSheetScale = 0;
                v.ScaleDecimal = Positive(p.Scale);
                v.Position = new double[] { Mm(p.Position.X), Mm(p.Position.Y) };
                v.SetDisplayMode3(false, (int)swDisplayMode_e.swHIDDEN, false, true);
                if (p.Exploded)
                {
                    RequireDesign(v.ShowExploded(true) && v.IsExploded(), "Model configuration has no usable exploded view.");
                    CenterView(v, p.Position);
                }
                break;
            case Section p:
                RequireDesign(doc.EditRebuild3(), "Could not update source view geometry.");
                Activate(p.Parent);
                var line = doc.SketchManager.CreateLine(Mm(p.Start.X), Mm(p.Start.Y), 0, Mm(p.End.X), Mm(p.End.Y), 0);
                RequireDesign(line?.Select4(false, null) == true, "Could not select section cutting line.");
                int options = (p.Aligned ? 0 : (int)swCreateSectionViewAtOptions_e.swCreateSectionView_NotAligned)
                    | (p.Reverse ? (int)swCreateSectionViewAtOptions_e.swCreateSectionView_ChangeDirection : 0);
                var section = Drawing.CreateSectionViewAt5(Mm(p.Position.X), Mm(p.Position.Y), 0, p.Label, options, null, 0);
                Add(p.Name, section, derived: true);
                RequireDesign(section!.IGetSection() != null, "Created view has no section definition.");
                if (!p.Aligned) CenterView(section!, p.Position);
                break;
            case Detail p:
                Activate(p.Parent);
                var circle = doc.SketchManager.CreateCircleByRadius(Mm(p.Center.X), Mm(p.Center.Y), 0, Mm(Positive(p.RadiusMm)));
                RequireDesign(circle?.Select4(false, null) == true, "Could not select detail boundary.");
                Add(p.Name, Drawing.CreateDetailViewAt4(Mm(p.Position.X), Mm(p.Position.Y), 0, (int)swDetViewStyle_e.swDetViewSTANDARD,
                    Positive(p.Scale), 1, p.Label, (int)swDetCircleShowType_e.swDetCircleCIRCLE, true, false, false, 5) as IView, derived: true);
                break;
            case HoleNote p:
                Edge(Activate(p.View), p.Edge, false);
                RequireDesign(Drawing.IAddHoleCallout2(Mm(p.Position.X), Mm(p.Position.Y), 0) != null, "Could not attach hole callout.");
                break;
            case CenterMark p:
                Edge(Activate(p.View), p.Edge, false);
                RequireDesign(Drawing.InsertCenterMark(true, 0, true, 0) != null, "Could not attach center mark.");
                break;
            case CenterLine p:
                RequireDesign(p.Edges.Length is 1 or 2, "Select one or two edges for the centerline.");
                var owner = Activate(p.View);
                for (int i = 0; i < p.Edges.Length; i++) Edge(owner, p.Edges[i], i > 0);
                RequireDesign(Drawing.InsertCenterLine2() != null, "Could not attach centerline.");
                break;
            case LinkedDimension p:
                RequireDesign(p.Edges.Length is 1 or 2, "Select one or two edges to dimension.");
                var dimensionView = Activate(p.View);
                for (int i = 0; i < p.Edges.Length; i++) Edge(dimensionView, p.Edges[i], i > 0);
                double x = Mm(p.Position.X), y = Mm(p.Position.Y);
                var dim = p.Kind switch
                {
                    DimensionKind.Horizontal => doc.IAddHorizontalDimension2(x, y, 0),
                    DimensionKind.Vertical => doc.IAddVerticalDimension2(x, y, 0),
                    DimensionKind.Radius => doc.IAddRadialDimension2(x, y, 0),
                    DimensionKind.Diameter => doc.IAddDiameterDimension2(x, y, 0),
                    _ => doc.IAddDimension2(x, y, 0)
                };
                var annotation = dim?.IGetAnnotation();
                RequireDesign(annotation?.IsDangling() == false && annotation.SetPosition2(x, y, 0), "Could not attach or position model dimension.");
                var parameter = dim!.GetDimension2(0);
                if (p.ExpectedMm is { } expected)
                    RequireDesign(parameter.GetType() == (int)swDimensionParamType_e.swDimensionParamTypeDoubleLinear &&
                        Math.Abs(parameter.SystemValue * 1000 - expected) < 1e-4,
                        $"Expected {expected} mm, selected geometry gave {parameter.SystemValue * 1000} mm.");
                if (p.Prefix != null) dim.SetText((int)swDimensionTextParts_e.swDimensionTextPrefix, p.Prefix);
                if (p.Suffix != null) dim.SetText((int)swDimensionTextParts_e.swDimensionTextSuffix, p.Suffix);
                if (p.Tolerance is { } limits)
                {
                    RequireDesign(parameter.GetType() == (int)swDimensionParamType_e.swDimensionParamTypeDoubleLinear &&
                        double.IsFinite(limits.LowerMm) && double.IsFinite(limits.UpperMm) &&
                        limits.LowerMm <= 0 && limits.UpperMm >= 0 && limits.LowerMm < limits.UpperMm,
                        "Invalid bilateral tolerance.");
                    var tolerance = parameter.Tolerance;
                    tolerance.Type = (int)swTolType_e.swTolBILAT;
                    RequireDesign(tolerance.SetValues(Mm(limits.LowerMm), Mm(limits.UpperMm)),
                        "Could not set bilateral tolerance.");
                }
                break;
            case PartsList p:
                var bv = Activate(p.View);
                RequireDesign(model is IAssemblyDoc, "BOM requires an assembly.");
                var table = bv.InsertBomTable4(false, Mm(p.Position.X), Mm(p.Position.Y), (int)swBOMConfigurationAnchorType_e.swBOMConfigurationAnchor_TopLeft,
                    (int)p.Type, bv.ReferencedConfiguration, "", false, 0, false);
                RequireDesign(table?.BomFeature != null, "Could not insert BOM.");
                if (p.PartNumberProperty is { } property)
                {
                    var bomTable = (ITableAnnotation)table!;
                    int column = Enumerable.Range(0, bomTable.ColumnCount).Single(i =>
                        bomTable.GetColumnType2(i, false) == (int)swTableColumnTypes_e.swBomTableColumnType_PartNumber);
                    bomTable.SetColumnType3(column, (int)swTableColumnTypes_e.swBomTableColumnType_CustomProperty, false, property);
                    RequireDesign(table!.GetColumnCustomProperty(column) == property ||
                        table.SetColumnCustomProperty(column, property), "Cannot link BOM property " + property);
                    bomTable.SetColumnTitle2(column, "代号及规格", false);
                    bomTable.SetColumnWidth(column, Mm(64), 0);
                }
                boms.Add(p.View, table!.BomFeature);
                break;
            case Balloons p:
                var balloonView = Activate(p.View);
                RequireDesign(boms.TryGetValue(p.BomView, out var bom), "Create a BOM for the requested view first.");
                RequireDesign(views[p.BomView].ReferencedConfiguration == balloonView.ReferencedConfiguration &&
                    balloonView.SetKeepLinkedToBOM(true, bom!.GetFeature().Name), "Could not link view to matching BOM.");
                RequireDesign(doc.Extension.SelectByID2(balloonView.GetName2(), "DRAWINGVIEW", 0, 0, 0, false, 0, null, 0), "Could not select balloon view.");
                var opts = Drawing.CreateAutoBalloonOptions();
                opts.IgnoreMultiple = true;
                opts.UpperTextContent = (int)swBalloonTextContent_e.swBalloonTextItemNumber;
                if (p.Layout.HasValue) opts.Layout = (int)p.Layout.Value;
                RequireDesign(Drawing.AutoBalloon5(opts) is Array { Length: > 0 }, "Could not attach item balloons.");
                break;
            case SheetNote p:
                Drawing.EditSheet();
                RequireDesign(Drawing.ActivateView(""), "Could not activate drawing sheet.");
                DrawingSupport.Note(doc, p.Text, Mm(p.Position.X), Mm(p.Position.Y), Mm(Positive(p.HeightMm)), p.Bold);
                break;
        }
    }

    private static object[] Dimensions(IView view)
    {
        var dims = new List<object>();
        for (var display = view.GetFirstDisplayDimension5(); display != null; display = display.GetNext5())
        {
            var dimension = display.GetDimension2(0);
            bool angle = dimension.GetType() == (int)swDimensionParamType_e.swDimensionParamTypeDoubleAngular;
            var tolerance = dimension.Tolerance;
            dims.Add(new
            {
                value = dimension.SystemValue * (angle ? 180 / Math.PI : 1000),
                unit = angle ? "deg" : "mm",
                dangling = display.IGetAnnotation().IsDangling(),
                toleranceType = ((swTolType_e)tolerance.Type).ToString(),
                lowerMm = angle ? (double?)null : tolerance.GetMinValue() * 1000,
                upperMm = angle ? (double?)null : tolerance.GetMaxValue() * 1000
            });
        }
        return dims.ToArray();
    }

    internal static object Inspect(IModelDoc2 doc, DrawingConfigurationProbe[] probes)
    {
        var drawing = (IDrawingDoc)doc;
        var sheet = drawing.IGetCurrentSheet();
        double width = 0, height = 0;
        sheet.GetSize(ref width, ref height);
        var views = new Dictionary<string, IView>();
        var tables = new List<object>();
        bool sheetView = true;
        for (var v = drawing.IGetFirstView(); v != null; v = v.IGetNextView())
        {
            if (!sheetView) views.Add(v.GetName2(), v);
            sheetView = false;
            for (var table = v.GetFirstTableAnnotation(); table != null; table = table.GetNext())
            {
                if (table is not IBomTableAnnotation bom) continue;
                tables.Add(new
                {
                    view = v.GetName2(),
                    rows = Enumerable.Range(0, table.RowCount).Select(row => new
                    {
                        cells = Enumerable.Range(0, table.ColumnCount).Select(col => table.get_DisplayedText2(row, col, false)).ToArray(),
                        count = bom.GetComponentsCount2(row, v.ReferencedConfiguration ?? "", out _, out _)
                    }).ToArray()
                });
            }
        }
        var viewDetails = views.Values.Select(v => new
        {
            name = v.GetName2(),
            model = v.ReferencedDocument?.GetPathName() ?? v.GetReferencedModelName(),
            resolved = v.ReferencedDocument != null,
            configuration = v.ReferencedConfiguration,
            parent = v.IGetBaseView()?.GetName2(),
            scale = v.ScaleDecimal,
            exploded = v.IsExploded(),
            outlineMm = ((double[])v.GetOutline()).Select(x => x * 1000).ToArray(),
            transform = (double[])v.ModelToViewTransform.ArrayData,
            dimensions = Dimensions(v),
            balloons = (v.GetNotes() as object[] ?? []).Cast<INote>().Where(n => n.IsBomBalloon()).Select(n => new
            {
                item = n.GetBomBalloonText(true),
                dangling = n.IGetAnnotation().IsDangling()
            }).ToArray()
        }).ToArray();
        var results = new List<object>();
        foreach (var probe in probes)
        {
            RequireDesign(views.TryGetValue(probe.View, out var view) &&
                view.ReferencedDocument.GetConfigurationByName(probe.Configuration) != null, "Unknown probe view or configuration.");
            var initial = view!.ReferencedConfiguration;
            void Switch(string configuration)
            {
                view.ReferencedConfiguration = configuration;
                RequireDesign(doc.ForceRebuild3(false) && view.ReferencedConfiguration == configuration, "Could not rebuild " + configuration);
            }
            try
            {
                Switch(probe.Configuration);
                results.Add(new { probe.View, configuration = probe.Configuration, dimensions = Dimensions(view) });
            }
            finally { Switch(initial); }
        }
        return new { path = doc.GetPathName(), sheet = sheet.GetName(), widthMm = width * 1000, heightMm = height * 1000,
            standard = Compatibility.Standard(doc), firstAngle = ((double[])sheet.GetProperties2())[4] != 0,
            formatVisible = sheet.SheetFormatVisible, format = Path.GetFileName(sheet.GetTemplateName()),
            views = viewDetails, boms = tables, probes = results };
    }
}
