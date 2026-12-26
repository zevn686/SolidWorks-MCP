using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using static SolidWorksMcp.DesignReferences;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

internal sealed class DesignPart(IModelDoc2 doc)
{
    private IFeatureManager Manager => doc.FeatureManager;

    internal static object Build(IModelDoc2 doc, PartRequest recipe)
    {
        var builder = new DesignPart(doc);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in recipe.Steps)
        {
            RequireDesign(!string.IsNullOrWhiteSpace(s.Name) && names.Add(s.Name), "Empty or duplicate step name: " + s.Name);
            doc.ClearSelection2(true);
            try
            {
                if (s is NameEntity n)
                {
                    Select(doc, n.Target);
                    var entity = doc.ISelectionManager.GetSelectedObject6(1, -1);
                    RequireDesign(((IPartDoc)doc).SetEntityName(entity, n.Name), "Could not name entity " + n.Name);
                }
                else
                {
                    var f = builder.CreateFeature(s) ?? throw new InvalidOperationException("SOLIDWORKS returned no feature.");
                    f.Name = s.Name;
                    RequireDesign(f.Name == s.Name, "Feature name rejected: " + s.Name);
                    int error = f.GetErrorCode2(out bool warning);
                    RequireDesign(error == 0 || warning, "Feature error " + error);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException or ArgumentException)
            { throw new InvalidOperationException($"Part step '{s.Name}': {ex.Message}", ex); }
        }

        var baseConfig = doc.ConfigurationManager.ActiveConfiguration.Name;
        Apply(doc, recipe.Dimensions ?? []);
        foreach (var c in recipe.Configurations ?? [])
        {
            ModelSupport.Show(doc, baseConfig);
            RequireDesign(doc.ConfigurationManager.AddConfiguration2(c.Name, "", "", 0, "", "", true) != null,
                "Could not create configuration " + c.Name);
            ModelSupport.Show(doc, c.Name);
            Apply(doc, c.Dimensions);
        }
        ModelSupport.Show(doc, baseConfig);
        var part = (IPartDoc)doc;
        int solids = (part.GetBodies2((int)swBodyType_e.swSolidBody, false) as Array)?.Length ?? 0;
        int sheets = (part.GetBodies2((int)swBodyType_e.swSheetBody, false) as Array)?.Length ?? 0;
        RequireDesign(solids + sheets > 0, "Part has no solid or surface bodies.");
        doc.ClearSelection2(true);
        doc.ShowNamedView2("", (int)swStandardViews_e.swIsometricView);
        doc.ViewZoomtofit2();
        return new { features = recipe.Steps.Select(s => s.Name).ToArray(), activeConfiguration = baseConfig,
            solidCount = solids, sheetCount = sheets };
    }

    internal static void Apply(IModelDoc2 doc, DrawingDimension[] rows)
    {
        foreach (var d in rows.Where(d => d.Source != SourceKind.Pending))
        {
            var dim = doc.IParameter(d.Parameter) ?? throw new InvalidOperationException("Missing dimension " + d.Parameter);
            int type = dim.GetType();
            RequireDesign(type == (int)(d.Unit == Unit.Mm ? swDimensionParamType_e.swDimensionParamTypeDoubleLinear :
                swDimensionParamType_e.swDimensionParamTypeDoubleAngular), "Unit mismatch: " + d.Parameter);
            double value = d.Unit == Unit.Mm ? Mm(d.Value!.Value) : Rad(d.Value!.Value);
            RequireDesign(dim.SetSystemValue3(value, (int)swSetValueInConfiguration_e.swSetValue_InThisConfiguration, null)
                == (int)swSetValueReturnStatus_e.swSetValue_Successful, "Could not drive " + d.Parameter);
        }
        RequireDesign(doc.ForceRebuild3(false), "Dimension change failed to rebuild.");
        foreach (var d in rows.Where(d => d.Source != SourceKind.Pending))
        {
            var actual = doc.IParameter(d.Parameter)?.SystemValue;
            double expected = d.Unit == Unit.Mm ? Mm(d.Value!.Value) : Rad(d.Value!.Value);
            RequireDesign(actual.HasValue && Math.Abs(actual.Value - expected) < 1e-8, "Dimension readback mismatch: " + d.Parameter);
        }
    }

    private void PickFeature(string name, int mark) =>
        RequireDesign(Feature(doc, name).Select2(false, mark), "Could not select feature " + name);

    private IFeature? CreateFeature(PartStep s)
    {
        switch (s)
        {
            case Profile p: return DesignSketch.Create(doc, p);
            case Extrude p:
                PickFeature(p.Sketch, 0);
                RequireDesign(!p.ThroughAll || p.Cut, "Through-all requires a cut.");
                int end = (int)(p.ThroughAll ? swEndConditions_e.swEndCondThroughAll : swEndConditions_e.swEndCondBlind);
                double depth = p.ThroughAll ? 0 : Mm(Positive(p.DepthMm));
                return p.Cut
                    ? Manager.FeatureCut4(true, false, p.Reverse, end, 0, depth, 0, false, false, false, false, 0, 0, false, false, false, false, false, true, true, false, false, false, 0, 0, false, false)
                    : Manager.FeatureExtrusion3(true, false, p.Reverse, end, 0, depth, 0, false, false, false, false, 0, 0, false, false, false, false, true, true, true, 0, 0, false);
            case Revolve p:
                var sketch = Feature(doc, p.Sketch);
                PickFeature(p.Sketch, 0);
                if (p.Axis != null) Select(doc, p.Axis, true, 16);
                else
                {
                    var lines = (((ISketch)sketch.GetSpecificFeature2()).GetSketchSegments() as object[] ?? [])
                        .OfType<ISketchSegment>().Where(g => g.ConstructionGeometry && g is ISketchLine).ToArray();
                    RequireDesign(lines.Length == 1, "Specify a reference axis or one sketch centerline.");
                    var data = doc.ISelectionManager.CreateSelectData();
                    data.Mark = 16;
                    RequireDesign(lines[0].Select4(true, data), "Could not select sketch revolve axis.");
                }
                RequireDesign(p.AngleDeg <= 360, "Revolve angle exceeds 360 degrees.");
                return Manager.FeatureRevolve2(true, true, false, p.Cut, p.Reverse, false, 0, 0, Rad(Positive(p.AngleDeg)), 0, false, false, 0, 0, 0, 0, 0, true, true, true);
            case SurfaceLoft p: return LoftSurface(p);
            case SurfaceThicken p: return ThickenSurface(p);
            case WizardHole p: return Hole(p);
            case EdgeRound p:
                Edges(p.Edges, 1);
                return Manager.FeatureFillet3((int)swFeatureFilletOptions_e.swFeatureFilletUniformRadius, Mm(Positive(p.RadiusMm)), 0, 0,
                    (int)swFeatureFilletType_e.swFeatureFilletType_Simple, 0, 0, null, null, null, null, null, null, null) as IFeature;
            case EdgeBevel p:
                Edges(p.Edges, 0);
                return Manager.InsertFeatureChamfer(0, (int)swChamferType_e.swChamferAngleDistance, Mm(Positive(p.WidthMm)),
                    Rad(Positive(p.AngleDeg)), 0, 0, 0, 0);
            case LinearCopies p:
                RequireDesign(p.Count >= 2, "Pattern needs at least two instances.");
                PickFeature(p.Seed, 4);
                Select(doc, p.Direction, true, 1);
                return Manager.FeatureLinearPattern3(p.Count, Mm(Positive(p.SpacingMm)), 1, 0, p.Reverse, false, "", "", false, false);
            case RadialCopies p:
                RequireDesign(p.Count >= 2 && p.TotalAngleDeg <= 360, "Invalid circular pattern.");
                PickFeature(p.Seed, 4);
                Select(doc, p.Axis, true, 1);
                return Manager.FeatureCircularPattern4(p.Count, Rad(Positive(p.TotalAngleDeg)), p.Reverse, "", false, true, false);
            case Mirror p:
                PickFeature(p.Seed, 1);
                Select(doc, p.Plane, true, 2);
                return Manager.InsertMirrorFeature2(false, false, false, false, (int)swFeatureScope_e.swFeatureScope_AllBodies);
            case OffsetPlane p:
                Select(doc, p.From);
                int constraint = (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_Distance;
                if (p.OffsetMm < 0) constraint |= (int)swRefPlaneReferenceConstraints_e.swRefPlaneReferenceConstraint_OptionFlip;
                return Manager.InsertRefPlane(constraint, Mm(Positive(Math.Abs(p.OffsetMm))), 0, 0, 0, 0) as IFeature;
            case ReferenceAxis p:
                for (int i = 0; i < p.From.Length; i++) Select(doc, p.From[i], i > 0);
                RequireDesign(p.From.Length > 0 && doc.InsertAxis2(true), "Could not create reference axis.");
                return doc.IFeatureByPositionReverse(0);
            default: throw new InvalidOperationException("Unknown part feature.");
        }
    }

    private IFeature LoftSurface(SurfaceLoft p)
    {
        RequireDesign(p.Sections.Length >= 2 && p.Sections.Distinct(StringComparer.OrdinalIgnoreCase).Count() == p.Sections.Length,
            "Surface loft requires at least two distinct ordered sections.");
        var before = doc.IFeatureByPositionReverse(0);
        for (int i = 0; i < p.Sections.Length; i++)
        {
            var section = Feature(doc, p.Sections[i]);
            RequireDesign(section.GetTypeName2() == "ProfileFeature" && section.Select2(i > 0, 1),
                "Could not select section sketch " + section.Name);
        }
        doc.InsertLoftRefSurface2(false, true, false, 1,
            (short)(p.StartNormal ? 1 : 0), (short)(p.EndNormal ? 1 : 0));
        var loft = doc.IFeatureByPositionReverse(0);
        RequireDesign(loft != null && loft.Name != before?.Name && (loft.GetFaces() as Array)?.Length > 0,
            "Surface loft did not produce a feature with faces.");
        return loft!;
    }

    private IFeature? ThickenSurface(SurfaceThicken p)
    {
        var faces = (Feature(doc, p.Surface).GetFaces() as object[] ?? []).Cast<IFace2>();
        var bodies = faces.Select(f => f.IGetBody()).Distinct().ToArray();
        RequireDesign(bodies.Length == 1 && bodies[0].GetType() == (int)swBodyType_e.swSheetBody,
            "Select a feature that owns one sheet body: " + p.Surface);
        var data = doc.ISelectionManager.CreateSelectData();
        data.Mark = 1;
        RequireDesign(bodies[0].Select2(false, data), "Could not select sheet body of " + p.Surface);
        return Manager.FeatureBossThicken(Mm(Positive(p.ThicknessMm)), (int)p.Side, 0, false, p.Merge, true, true);
    }

    private void Edges(Reference[] refs, int mark)
    {
        RequireDesign(refs.Length > 0 && refs.All(r => r.Kind == ReferenceKind.Edge), "Supply at least one edge.");
        for (int i = 0; i < refs.Length; i++) Select(doc, refs[i], i > 0, mark);
    }

    private IFeature? Hole(WizardHole p)
    {
        Select(doc, new Reference(ReferenceKind.Face, At: p.At));
        RequireDesign(Enum.TryParse<swWzdHoleStandardFastenerTypes_e>(p.Fastener, false, out var fastener) &&
            Enum.IsDefined(fastener), "Unknown Hole Wizard fastener: " + p.Fastener);
        double OptionalLength(double? v) => v.HasValue ? Mm(Positive(v.Value)) : -1;
        RequireDesign(p.Type is swWzdGeneralHoleTypes_e.swWzdHole or swWzdGeneralHoleTypes_e.swWzdCounterBore
            or swWzdGeneralHoleTypes_e.swWzdCounterSink or swWzdGeneralHoleTypes_e.swWzdTap or swWzdGeneralHoleTypes_e.swWzdPipeTap,
            "Supported Hole Wizard types: hole, counterbore, countersink, tap and pipe tap.");
        double v1 = -1, v2 = -1;
        if (p.Type is swWzdGeneralHoleTypes_e.swWzdCounterBore or swWzdGeneralHoleTypes_e.swWzdCounterSink)
        {
            v1 = OptionalLength(p.RecessDiameterMm);
            v2 = p.Type == swWzdGeneralHoleTypes_e.swWzdCounterBore ? OptionalLength(p.RecessDepthMm)
                : p.CountersinkAngleDeg.HasValue ? Rad(Positive(p.CountersinkAngleDeg.Value)) : -1;
        }
        bool tap = p.Type == swWzdGeneralHoleTypes_e.swWzdTap;
        bool supported = p.Standard == swWzdHoleStandards_e.swStandardGB && p.DiameterMm.HasValue &&
            (tap && fastener == swWzdHoleStandardFastenerTypes_e.swStandardGBTappedHole ||
             !p.DepthMm.HasValue && (p.Type == swWzdGeneralHoleTypes_e.swWzdHole &&
                fastener == swWzdHoleStandardFastenerTypes_e.swStandardGBScrewClearances ||
                p.Type is swWzdGeneralHoleTypes_e.swWzdCounterBore or swWzdGeneralHoleTypes_e.swWzdCounterSink));
        var condition = p.DepthMm.HasValue ? swEndConditions_e.swEndCondBlind : swEndConditions_e.swEndCondThroughAll;
        RequireDesign(p.ThreadDepthMm == null || supported && tap && p.DepthMm > p.ThreadDepthMm && p.ThreadDepthMm > 0,
            "Use threadDepthMm only for a GB blind tap with a deeper tap drill.");
        if (!supported)
            return Manager.HoleWizard5((int)p.Type, (int)p.Standard, (int)fastener, p.Size,
                (short)condition, OptionalLength(p.DiameterMm), OptionalLength(p.DepthMm), -1, v1, v2, -1, -1, -1, -1, -1, -1, -1, -1, -1, -1, p.ThreadClass,
                false, true, true, false, false, false);

        doc.ClearSelection2(true);
        var data = Manager.CreateDefinition((int)swFeatureNameID_e.swFmHoleWzd) as IWizardHoleFeatureData2
            ?? throw new InvalidOperationException("Cannot initialize a GB Hole Wizard feature.");
        data.InitializeHole((int)p.Type, (int)p.Standard, (int)fastener, p.Size, (int)condition);
        double diameter = Mm(Positive(p.DiameterMm!.Value));
        if (tap)
        {
            RequireDesign(p.DepthMm == null || p.ThreadDepthMm.HasValue, "Specify the usable blind thread depth.");
            if (p.DepthMm != null) data.TapDrillDepth = OptionalLength(p.DepthMm);
        }
        else
        {
            data.ThruHoleDiameter = diameter;
            if (p.Type == swWzdGeneralHoleTypes_e.swWzdCounterBore)
            {
                if (v1 > 0) data.CounterBoreDiameter = v1;
                if (v2 > 0) data.CounterBoreDepth = v2;
            }
            if (p.Type == swWzdGeneralHoleTypes_e.swWzdCounterSink)
            {
                if (v1 > 0) data.CounterSinkDiameter = v1;
                data.CounterSinkAngle = v2 > 0 ? v2 : Math.PI/2;
            }
        }
        Select(doc, new Reference(ReferenceKind.Face, At: p.At));
        var created = Manager.CreateFeature(data) as IFeature ?? throw new InvalidOperationException("Cannot create GB wizard hole.");
        if (tap)
        {
            // SW 2024 exposes the cosmetic thread controls only after the initial tap exists.
            var d = (IWizardHoleFeatureData2)created.GetDefinition();
            RequireDesign(d.AccessSelections(doc, null), "Cannot edit native tap.");
            try
            {
                d.Type = (int)(p.DepthMm.HasValue ? swWzdHoleTypes_e.swTapBlindCosmeticThread : swWzdHoleTypes_e.swTapThruThreadThru);
                d.CosmeticThreadType = (int)swWzdHoleCosmeticThreadTypes_e.swCosmeticThreadWithCallout;
                if (p.ThreadClass.Length > 0) d.ThreadClass = p.ThreadClass;
                if (p.DepthMm != null)
                {
                    d.TapDrillDepth = OptionalLength(p.DepthMm);
                    RequireDesign(p.DrillAngleDeg is > 0 and < 180, "Use a drill point angle between 0 and 180 degrees.");
                    d.DrillAngle = Rad(p.DrillAngleDeg);
                    d.ThreadDepth = OptionalLength(p.ThreadDepthMm);
                    d.TapDrillDiameter = diameter;
                }
                else
                {
                    d.ThreadEndCondition = (int)swWzdHoleThreadEndCondition_e.swEndThreadTypeTHROUGH_ALL;
                    d.ThruTapDrillDiameter = diameter;
                }
            }
            catch { d.ReleaseSelectionAccess(); throw; }
            RequireDesign(created.ModifyDefinition(d, doc, null) && doc.ForceRebuild3(false), "Cannot set native thread depth.");
        }
        // The wizard can snap a picked face to a display pixel. Drive its position
        // point in sketch space and verify the cylinder axis in model coordinates.
        var positioning = created?.IGetFirstSubFeature()?.GetSpecificFeature2() as ISketch;
        if (positioning?.GetSketchPoints2() is not object[] { Length: 1 } points)
            throw new InvalidOperationException("Expected one Hole Wizard position.");
        var matrix = (double[])positioning.ModelToSketchTransform.ArrayData;
        double Coordinate(int i) => Mm(p.At.X)*matrix[i] + Mm(p.At.Y)*matrix[i+3] + Mm(p.At.Z)*matrix[i+6] + matrix[i+9];
        var center = (ISketchPoint)points[0];
        if (Math.Abs(center.X - Coordinate(0)) + Math.Abs(center.Y - Coordinate(1)) > 1e-9)
        {
            doc.ClearSelection2(true);
            RequireDesign(((IFeature)positioning).Select2(false, 0), "Cannot select hole positions.");
            doc.EditSketch();
            var editing = doc.SketchManager.ActiveSketch ?? throw new InvalidOperationException("Cannot edit hole positions.");
            try
            {
                var editable = ((object[])editing.GetSketchPoints2()).Cast<ISketchPoint>().Single();
                editable.SetCoords(Coordinate(0), Coordinate(1), 0);
            }
            finally { doc.SketchManager.InsertSketch(true); }
            RequireDesign(doc.ForceRebuild3(false), "Cannot rebuild Hole Wizard center.");
        }
        bool CorrectCylinder(IFace2 face)
        {
            var surface = face.IGetSurface();
            if (!surface.IsCylinder()) return false;
            var c = (double[])surface.CylinderParams;
            double x = Mm(p.At.X) - c[0], y = Mm(p.At.Y) - c[1], z = Mm(p.At.Z) - c[2];
            var axial = x*c[3] + y*c[4] + z*c[5];
            return Math.Abs(c[6]*2000 - p.DiameterMm.Value) < 1e-5 && x*x+y*y+z*z-axial*axial < 1e-16;
        }
        RequireDesign(created?.GetDefinition() is IWizardHoleFeatureData2 saved && saved.FastenerSize == p.Size &&
            (!tap || (p.ThreadDepthMm != null ? Math.Abs(saved.ThreadDepth*1000-p.ThreadDepthMm.Value)<0.001 :
                saved.ThreadEndCondition == (int)swWzdHoleThreadEndCondition_e.swEndThreadTypeTHROUGH_ALL)) &&
            (created.GetFaces() as object[] ?? []).Cast<IFace2>().Any(CorrectCylinder),
            "Hole Wizard did not produce the requested size, thread depth or position.");
        return created;
    }
}
