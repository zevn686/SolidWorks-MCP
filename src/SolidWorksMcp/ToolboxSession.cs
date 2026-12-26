using System.Security.Cryptography;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;

namespace SolidWorksMcp;

internal sealed partial class SolidWorksSession
{
    public object SearchToolbox(ToolboxSearch request)
    {
        using var catalog = new ToolboxCatalog(Attach());
        return catalog.Search(request);
    }

    public object CreateToolboxPart(ToolboxPart request) => CreateToolboxPart(request, out _);

    private object CreateToolboxPart(ToolboxPart request, out Instance component)
    {
        var app = Attach();
        ToolboxItem item;
        ToolboxSpec spec;
        using (var catalog = new ToolboxCatalog(app))
        {
            item = catalog.Find(request);
            spec = catalog.Resolve(item, request);
        }

        // Only open a new private copy for editing. Never give OpenDoc6 the library path.
        var name = "Toolbox-" + spec.PartNumber.Replace("/", "-").Replace(" ", "_");
        var folder = DesignFolder(name);
        var path = Path.Combine(folder, name + "-" + folder[^8..] + ".SLDPRT");
        var recipe = Path.Combine(folder, "design.json");
        using var master = File.Open(item.Master, FileMode.Open, FileAccess.Read, FileShare.Read);
        var sha256 = Convert.ToHexString(SHA256.HashData(master));
        master.Position = 0;
        using (var output = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) master.CopyTo(output);

        var original = app.IActiveDoc2;
        var state = Describe(original);
        IModelDoc2? doc = null;
        try
        {
            doc = ReopenDocument(app, path, swDocumentTypes_e.swDocPART, false, out int firstOpenWarnings);
            var sourceType = (swToolBoxPartType_e)doc.Extension.ToolboxPartType;
            RequireDesign(sourceType == swToolBoxPartType_e.swToolboxStandardPart, "Source is not a native Toolbox master.");
            var config = doc.ConfigurationManager;
            if (doc.GetConfigurationByName(spec.Configuration) == null)
            {
                RequireDesign(request.Size != null && doc.GetConfigurationByName("Default") != null, "Missing Toolbox base configuration.");
                ModelSupport.Show(doc, "Default");
                RequireDesign(config.AddConfiguration2(spec.Configuration, "", spec.PartNumber,
                    (int)swConfigurationOptions2_e.swConfigOption_UseAlternateName, "", item.Title, true) != null,
                    "Cannot create native Toolbox configuration " + spec.Configuration);
            }
            ModelSupport.Show(doc, spec.Configuration);
            if (request.Size != null)
            {
                SetToolboxFeatures(doc, spec.Suppress, true);
                SetToolboxFeatures(doc, spec.Unsuppress, false);
                DesignPart.Apply(doc, spec.DimensionsMm.Select(d =>
                    new DrawingDimension(d.Key, SourceKind.Toolbox, item.Data, d.Value)).ToArray());
                config.ActiveConfiguration.AlternateName = spec.PartNumber;
                config.ActiveConfiguration.BOMPartNoSource = (int)swBOMPartNumberSource_e.swBOMPartNumber_UserSpecified;
                SetProperties(doc, new()
                {
                    ["PartNo"] = spec.PartNumber, ["Description"] = item.Title,
                    ["ToolboxItemID"] = item.ItemId, ["ToolboxSize"] = request.Size
                });
            }

            doc.Extension.ToolboxPartType = (int)swToolBoxPartType_e.swToolboxCopiedPart;
            VerifyToolbox(doc, spec);
            doc.ShowNamedView2("", (int)swStandardViews_e.swIsometricView);
            doc.ViewZoomtofit2();
            int errors = 0, saveWarnings = 0;
            RequireDesign(doc.Save3((int)swSaveAsOptions_e.swSaveAsOptions_Silent, ref errors, ref saveWarnings) && errors == 0,
                $"Cannot save Toolbox copy (errors={errors}, warnings={saveWarnings}).");
            CloseOwnedDocument(app, doc);
            doc = null;

            doc = ReopenDocument(app, path, swDocumentTypes_e.swDocPART, true, out int reopenWarnings);
            VerifyToolbox(doc, spec);
            var inspection = DesignInspection.Part(doc, new PartInspection(path, Parameters: spec.DimensionsMm.Keys.ToArray()));
            var result = new
            {
                artifact = path, recipe, spec.Configuration, spec.PartNumber, sourceType = sourceType.ToString(),
                item = new { item.ItemId, item.Title, item.CanSize }, masterSha256 = sha256, request, spec, firstOpenWarnings, saveWarnings, reopenWarnings, inspection,
                bomSource = ((swBOMPartNumberSource_e)doc.ConfigurationManager.ActiveConfiguration.BOMPartNoSource).ToString()
            };
            WriteDesignJson(recipe, result);
            component = new Instance("", path, spec.Configuration);
            return result;
        }
        finally
        {
            try { if (doc != null) CloseOwnedDocument(app, doc); }
            finally { RestoreOriginal(app, original, state); }
        }
    }

    private static void SetToolboxFeatures(IModelDoc2 doc, string[] names, bool suppress)
    {
        foreach (var name in names)
        {
            var feature = DesignReferences.Feature(doc, name);
            var action = suppress ? swFeatureSuppressionAction_e.swSuppressFeature : swFeatureSuppressionAction_e.swUnSuppressFeature;
            if (feature.IsSuppressed() != suppress)
                RequireDesign(feature.SetSuppression2((int)action, (int)swInConfigurationOpts_e.swThisConfiguration, null),
                    "Cannot set Toolbox feature state: " + name);
        }
    }

    private static void VerifyToolbox(IModelDoc2 doc, ToolboxSpec spec)
    {
        RequireDesign(doc.Extension.ToolboxPartType == (int)swToolBoxPartType_e.swToolboxCopiedPart, "Toolbox copy lost its native type.");
        var active = doc.ConfigurationManager.ActiveConfiguration;
        RequireDesign(active.Name == spec.Configuration && doc.ForceRebuild3(false), "Toolbox configuration or rebuild failed.");
        if (spec.DimensionsMm.Count > 0)
            RequireDesign(active.AlternateName == spec.PartNumber, "Unexpected alternate name: " + active.AlternateName);
        foreach (var (name, mm) in spec.DimensionsMm)
            RequireDesign(doc.IParameter(name) is { } dim && Math.Abs(dim.SystemValue * 1000 - mm) < 1e-5,
                "Toolbox dimension disagrees with database: " + name);
        foreach (var name in spec.Suppress.Concat(spec.Unsuppress))
            RequireDesign(DesignReferences.Feature(doc, name).IsSuppressed() == spec.Suppress.Contains(name),
                "Incorrect thread feature state: " + name);
        RequireDesign(((IPartDoc)doc).GetBodies2((int)swBodyType_e.swSolidBody, false) is object[] { Length: > 0 },
            "No solid in Toolbox copy.");
        for (var feature = doc.IFirstFeature(); feature != null; feature = feature.IGetNextFeature())
        {
            int code = feature.GetErrorCode2(out bool warning);
            RequireDesign(code == 0 || warning, $"Toolbox feature failed: {feature.Name} ({code}).");
        }
    }
}
