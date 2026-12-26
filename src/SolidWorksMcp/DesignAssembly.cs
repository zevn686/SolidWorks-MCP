using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using static SolidWorksMcp.DesignReferences;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

internal static class DesignAssembly
{
    internal sealed record Built(Dictionary<string, string> Components, string[] Mates, int ExplodeSteps,
        AssemblyMode Mode, AssemblyPlanner.Decision[] Decisions);

    internal static Built Build(IModelDoc2 doc, AssemblyRequest request, AssemblyPlanner.Plan plan, Func<string, IModelDoc2> model)
    {
        var view = doc.IActiveView;
        bool update = view != null && view.EnableGraphicsUpdate;
        try
        {
            if (update) view!.EnableGraphicsUpdate = false;
            return BuildComponents(doc,request,plan,model);
        }
        finally
        {
            if (update) view!.EnableGraphicsUpdate = true;
        }
    }

    private static Built BuildComponents(IModelDoc2 doc, AssemblyRequest request, AssemblyPlanner.Plan plan, Func<string, IModelDoc2> model)
    {
        var assembly = (IAssemblyDoc)doc;
        var instances = new Dictionary<string, IComponent2>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in plan.Components)
        {
            RequireDesign(!string.IsNullOrWhiteSpace(c.Id) && !instances.ContainsKey(c.Id), "Duplicate or blank component id: " + c.Id);
            var source = model(c.Path);
            var p = c.Position ?? new XYZ(0, 0, 0);
            var cfg = c.Configuration ?? source.ConfigurationManager.ActiveConfiguration.Name;
            RequireDesign(source.GetConfigurationByName(cfg) != null, "Missing source configuration " + cfg);
            var instance = assembly.AddComponent5(source.GetPathName(), (int)swAddComponentConfigOptions_e.swAddComponentConfigOptions_CurrentSelectedConfig,
                "", true, cfg, Mm(p.X), Mm(p.Y), Mm(p.Z)) ?? throw new InvalidOperationException("Could not insert " + c.Id);
            instances.Add(c.Id, instance);
            if (instance.ReferencedConfiguration != cfg) instance.ReferencedConfiguration = cfg;
            RequireDesign(instance.ReferencedConfiguration == cfg, "Component configuration mismatch: " + c.Id);
            if (plan.Mode != AssemblyMode.Manual || c.Rotation != null)
            {
                // AddComponent5 places the bounding-box centre approximately. Restore the actual part origin.
                if (instance.IsFixed())
                {
                    RequireDesign(instance.Select4(false,null,false), "Could not select " + c.Id);
                    assembly.UnfixComponent();
                    doc.ClearSelection2(true);
                }
                var pose = instance.Transform2;
                var values = (double[])pose.ArrayData;
                c.Rotation?.CopyTo(values,0);
                values[9] = Mm(p.X); values[10] = Mm(p.Y); values[11] = Mm(p.Z);
                pose.ArrayData = values;
                instance.Transform2 = pose;
            }
            if (c.ColorRgb is {} color)
                instance.MaterialPropertyValues = color.Concat(new double[] { .45,.7,.4,.45,0,0 }).ToArray();
            if (instance.IsFixed() != c.Fixed)
            {
                RequireDesign(instance.Select4(false, null, false), "Could not select " + c.Id);
                if (c.Fixed) assembly.FixComponent(); else assembly.UnfixComponent();
                RequireDesign(instance.IsFixed() == c.Fixed, "Component fixing failed: " + c.Id);
            }
        }
        RequireDesign(doc.EditRebuild3(), "Could not resolve component configurations.");
        foreach (var bond in plan.Bonds)
        {
            doc.ClearSelection2(true);
            var data = (ILockMateFeatureData)assembly.CreateMateData((int)swMateType_e.swMateLOCK);
            var selection = doc.ISelectionManager.CreateSelectData();
            selection.Mark = 1;
            RequireDesign(instances[bond.Parent].Select4(false, selection, false) &&
                instances[bond.Child].Select4(true, selection, false), "Cannot select pair for " + bond.Name);
            FinishMate(assembly, data, bond.Name);
        }
        foreach (var mate in plan.Mates) AddMate(doc, instances, mate);
        if (plan.Mode == AssemblyMode.Functional)
        {
            RequireDesign(doc.ForceRebuild3(false), "Functional assembly failed to solve.");
            foreach (var d in plan.Decisions)
            {
                var c = instances[d.Id];
                var status = (swConstrainedStatus_e)c.GetConstrainedStatus();
                RequireDesign(!c.IsSuppressed() && (d.Moving
                    ? !c.IsFixed() && status == swConstrainedStatus_e.swUnderConstrained
                    : status == swConstrainedStatus_e.swFullyConstrained),
                    $"Unexpected freedom for {d.Id} ({d.Role}): {status}, moving expected: {d.Moving}.");
            }
        }
        var baseConfiguration = doc.ConfigurationManager.ActiveConfiguration.Name;
        foreach (var variant in request.Configurations ?? [])
        {
            ModelSupport.Show(doc, baseConfiguration);
            RequireDesign(doc.ConfigurationManager.AddConfiguration2(variant.Name, "", "", 0, "", "", true) != null,
                "Could not create assembly configuration " + variant.Name);
            ModelSupport.Show(doc, variant.Name);
            foreach (var (id, config) in variant.ComponentConfigurations)
            {
                var component = InstanceByName(instances, id);
                var part = (IModelDoc2)component.GetModelDoc2();
                RequireDesign(part.GetConfigurationByName(config) != null, "Missing component configuration " + config);
                component.ReferencedConfiguration = config;
                RequireDesign(component.ReferencedConfiguration == config, "Cannot switch component " + id + " to " + config);
            }
            RequireDesign(doc.ForceRebuild3(false), "Assembly variant failed to rebuild: " + variant.Name);
        }
        ModelSupport.Show(doc, baseConfiguration);
        if (request.Explode is { Length: > 0 }) Explode(doc, instances, request.Explode);
        doc.ClearSelection2(true);
        if (request.Display is {} display)
        {
            var cfg = doc.ConfigurationManager.ActiveConfiguration;
            RequireDesign(cfg.CreateDisplayState(display.Name) && cfg.ApplyDisplayState(display.Name),
                "Cannot create viewing state " + display.Name);
            foreach (var id in display.Hide)
                InstanceByName(instances,id).Visible = (int)swComponentVisibilityState_e.swComponentHidden;
        }
        doc.ShowNamedView2("", (int)swStandardViews_e.swIsometricView);
        doc.ViewZoomtofit2();
        return new Built(instances.ToDictionary(i => i.Key, i => i.Value.Name2),
            plan.Bonds.Select(b => b.Name).Concat(plan.Mates.Select(m => m.Name)).ToArray(),
            request.Explode?.Length ?? 0, plan.Mode, plan.Decisions);
    }

    private static IComponent2 InstanceByName(Dictionary<string, IComponent2> instances, string id) =>
        instances.TryGetValue(id, out var found) ? found : throw new InvalidOperationException("Unknown component: " + id);

    private static void PickPair(IModelDoc2 doc, Dictionary<string, IComponent2> instances, Endpoint a, Endpoint b, int mark)
    {
        doc.ClearSelection2(true);
        InComponent(doc, InstanceByName(instances, a.Component), a.Reference, false, mark);
        InComponent(doc, InstanceByName(instances, b.Component), b.Reference, true, mark);
        RequireDesign(doc.ISelectionManager.GetSelectedObjectCount2(mark) == 2, "Expected two distinct references.");
    }

    private static void AddMate(IModelDoc2 doc, Dictionary<string, IComponent2> instances, Mate m)
    {
        var assembly = (IAssemblyDoc)doc;
        bool limit = m.Type is MateKind.LimitAngle or MateKind.LimitDistance;
        bool angular = m.Type is MateKind.Angle or MateKind.LimitAngle;
        bool dimensioned = angular || m.Type is MateKind.Distance or MateKind.LimitDistance;
        RequireDesign(dimensioned == m.Value.HasValue && (limit ? m.Min.HasValue && m.Max.HasValue &&
            m.Min < m.Max && m.Min <= m.Value && m.Value <= m.Max : m.Min is null && m.Max is null), "Invalid mate value or limits: " + m.Name);
        RequireDesign(!m.LockRotation || m.Type == MateKind.Concentric, "Rotation lock requires a concentric mate.");
        RequireDesign(!m.Flip || dimensioned, "Flip applies to dimensioned mates.");
        RequireDesign((m.Type == MateKind.Gear ? m.TeethA > 0 && m.TeethB > 0 : m.TeethA == null && m.TeethB == null) &&
            (m.Type == MateKind.Screw ? m.LeadMm > 0 : m.LeadMm == null) &&
            (m.Type == MateKind.RackPinion ? m.PitchDiameterMm > 0 : m.PitchDiameterMm == null) &&
            (!m.Reverse || m.Type is MateKind.Screw or MateKind.RackPinion or MateKind.Gear),
            "Check teethA/B, pitchDiameterMm, leadMm or reverse on " + m.Name);
        var type = m.Type switch
        {
            MateKind.Coincident => swMateType_e.swMateCOINCIDENT,
            MateKind.Concentric => swMateType_e.swMateCONCENTRIC,
            MateKind.Perpendicular => swMateType_e.swMatePERPENDICULAR,
            MateKind.Parallel => swMateType_e.swMatePARALLEL,
            MateKind.Angle or MateKind.LimitAngle => swMateType_e.swMateANGLE,
            MateKind.Distance or MateKind.LimitDistance => swMateType_e.swMateDISTANCE,
            MateKind.Gear => swMateType_e.swMateGEAR,
            MateKind.RackPinion => swMateType_e.swMateRACKPINION,
            MateKind.Screw => swMateType_e.swMateSCREW,
            _ => throw new InvalidOperationException("Unsupported mate: " + m.Name)
        };
        var data = assembly.CreateMateData((int)type) ?? throw new InvalidOperationException("Cannot create mate data: " + m.Name);
        PickPair(doc, instances, m.A, m.B, 1);
        object[] entities = [doc.ISelectionManager.GetSelectedObject6(1, 1), doc.ISelectionManager.GetSelectedObject6(2, 1)];
        switch (data)
        {
            case IGearMateFeatureData a:
                a.EntitiesToMate = entities;
                a.GearRatioNumerator = m.TeethA!.Value;
                a.GearRatioDenominator = m.TeethB!.Value;
                a.Reverse = m.Reverse;
                break;
            case IRackPinionMateFeatureData a:
                a.set_EntitiesToMate((int)swRackPinionMateEntityType_e.swRackPinionMateEntityType_Rack,entities[0]);
                a.set_EntitiesToMate((int)swRackPinionMateEntityType_e.swRackPinionMateEntityType_Pinion,entities[1]);
                a.DiameterType = (int)swRackPinionMateDistanceOptions_e.swPinionPitchDiameter;
                a.DiameterVal = Mm(m.PitchDiameterMm!.Value);
                a.Reverse = m.Reverse;
                break;
            case IScrewMateFeatureData a:
                a.EntitiesToMate = entities;
                a.MateAlignment = (int)m.Alignment;
                a.RevolutionType = (int)swScrewMateDistanceOptions_e.swDistancePerRevolution;
                a.RevolutionVal = Mm(m.LeadMm!.Value);
                a.Reverse = m.Reverse;
                break;
            case ICoincidentMateFeatureData a:
                a.EntitiesToMate = entities; a.MateAlignment = (int)m.Alignment; break;
            case IConcentricMateFeatureData a:
                a.EntitiesToMate = entities; a.MateAlignment = (int)m.Alignment; a.LockRotation = m.LockRotation; break;
            case IParallelMateFeatureData a:
                a.EntitiesToMate = entities; a.MateAlignment = (int)m.Alignment; break;
            case IPerpendicularMateFeatureData a:
                a.EntitiesToMate = entities; break;
            case IDistanceMateFeatureData a:
                a.EntitiesToMate = entities; a.IsAdvancedMate = limit; a.MateAlignment = (int)m.Alignment;
                if (limit) { a.MaximumDistance = Mm(m.Max!.Value); a.MinimumDistance = Mm(m.Min!.Value); }
                a.Distance = Mm(m.Value!.Value); a.FlipDimension = m.Flip; break;
            case IAngleMateFeatureData a:
                a.EntitiesToMate = entities; a.IsAdvancedMate = limit; a.MateAlignment = (int)m.Alignment;
                if (limit) { a.MaximumAngle = Rad(m.Max!.Value); a.MinimumAngle = Rad(m.Min!.Value); }
                a.Angle = Rad(m.Value!.Value); a.FlipDimension = m.Flip; break;
            default: throw new InvalidOperationException("Unexpected mate data: " + m.Type);
        }
        FinishMate(assembly, data, m.Name);
    }

    private static void FinishMate(IAssemblyDoc assembly, object data, string name)
    {
        var feature = assembly.CreateMate(data) as IFeature ?? throw new InvalidOperationException("Mate failed: " + name);
        feature.Name = name;
        RequireDesign(feature.Name == name && feature.GetErrorCode2(out _) == 0, "Invalid mate: " + name);
    }

    private static void Explode(IModelDoc2 doc, Dictionary<string, IComponent2> instances, ExplodeMove[] moves)
    {
        var a = (IAssemblyDoc)doc;
        var cfg = doc.ConfigurationManager.ActiveConfiguration;
        var before = (a.GetExplodedViewNames2(cfg.Name) as string[]) ?? [];
        doc.ClearSelection2(true);
        RequireDesign(a.CreateExplodedView(), "Could not create exploded view.");
        var name = ((string[])a.GetExplodedViewNames2(cfg.Name)).Except(before).Single();
        RequireDesign(a.ShowExploded2(true, name), "Could not activate exploded view.");
        var seededSteps = Enumerable.Range(0, cfg.GetNumberOfExplodeSteps())
            .Select(index => cfg.IGetExplodeStep(index).Name).ToArray();
        foreach (var move in moves)
        {
            doc.ClearSelection2(true);
            RequireDesign(move.Components.Length > 0, "Empty explode step.");
            var data = doc.ISelectionManager.CreateSelectData();
            data.Mark = 1;
            for (int i = 0; i < move.Components.Length; i++)
                RequireDesign(InstanceByName(instances, move.Components[i]).Select4(i > 0, data, false), "Could not select explode component.");
            var step = cfg.AddExplodeStep2(Mm(Positive(move.DistanceMm)), (int)move.Direction, move.Reverse, 0, 0, false, false, false, out int error);
            RequireDesign(step != null && error == (int)swCreateExplodeStepError_e.swCreateExplodeStepError_Successful &&
                doc.EditRebuild3(), "Could not create explode step, error " + error);
        }
        // SOLIDWORKS can seed a new view with a chain that moves even the fixed component.
        // In a recipe-driven view, every requested offset starts from the assembled pose.
        foreach (var seeded in seededSteps.Reverse()) cfg.DeleteExplodeStep(seeded);
        RequireDesign(cfg.GetNumberOfExplodeSteps() == moves.Length && doc.EditRebuild3(),
            "Could not remove automatically seeded explode steps.");
        RequireDesign(a.ShowExploded2(false, name), "Could not collapse the assembly.");
    }

    internal static object Inspect(IModelDoc2 doc, Gap[] gaps, bool includePoses = false)
    {
        var components = ((((IAssemblyDoc)doc).GetComponents(false) as object[]) ?? []).Cast<IComponent2>()
            .ToDictionary(c => c.Name2, StringComparer.OrdinalIgnoreCase);
        var mates = new List<object>();
        for (var group = doc.IFirstFeature(); group != null; group = group.IGetNextFeature())
        {
            if (group.GetTypeName2() != "MateGroup") continue;
            for (var f = group.IGetFirstSubFeature(); f != null; f = f.IGetNextSubFeature())
                if (f.GetSpecificFeature2() is IMate2 mate)
                    mates.Add(new
                    {
                        name = f.Name,
                        participants = Enumerable.Range(0,mate.GetMateEntityCount())
                            .Select(i => mate.MateEntity(i)?.ReferenceComponent?.Name2).ToArray(),
                        type = ((swMateType_e)mate.Type).ToString(),
                        gear = mate.Type == (int)swMateType_e.swMateGEAR && f.GetDefinition() is IGearMateFeatureData gear
                            ? new { gear.GearRatioNumerator, gear.GearRatioDenominator, gear.Reverse } : null,
                        lockRotation = mate.Type == (int)swMateType_e.swMateCONCENTRIC && f.GetDefinition() is IConcentricMateFeatureData concentric
                            ? (bool?)concentric.LockRotation : null,
                        error = f.GetErrorCode2(out var warning),
                        warning,
                        suppressed = f.IsSuppressed(),
                        references = mate.GetMateEntityCount()
                    });
        }
        var distances = new Dictionary<string, double>();
        foreach (var gap in gaps)
        {
            PickPair(doc, components, gap.A, gap.B, 0);
            distances.Add(gap.Name, DesignInspection.Closest(doc, doc.ISelectionManager.GetSelectedObject6(1, 0),
                doc.ISelectionManager.GetSelectedObject6(2, 0)));
        }
        return new
        {
            artifact = doc.GetPathName(),
            configuration = doc.ConfigurationManager.ActiveConfiguration.Name,
            displayStates = doc.ConfigurationManager.ActiveConfiguration.GetDisplayStates(),
            mates,
            components = components.Values.Select(c => new
            {
                name = c.Name2,
                path = c.GetPathName(),
                toolboxPartType = c.GetModelDoc2() is IModelDoc2 model && model.GetType() == (int)swDocumentTypes_e.swDocPART
                    ? ((swToolBoxPartType_e)model.Extension.ToolboxPartType).ToString() : null,
                configuration = c.ReferencedConfiguration,
                fixedComponent = c.IsFixed(),
                hidden = c.IsHidden(false),
                pose = includePoses && !c.IsSuppressed() ? Pose(c) : null,
                suppressed = c.IsSuppressed(),
                constraint = ((swConstrainedStatus_e)c.GetConstrainedStatus()).ToString()
            }).ToArray(),
            minimumGapsMm = distances,
            interferences = ModelSupport.Interferences(doc)
        };
    }

    private static object Pose(IComponent2 c)
    {
        var v = (double[])c.Transform2.ArrayData;
        return new { rotation = v[..9], position = new XYZ(1000*v[9],1000*v[10],1000*v[11]) };
    }

    internal static object[] InspectExploded(IModelDoc2 doc)
    {
        var assembly = (IAssemblyDoc)doc;
        var configuration = doc.ConfigurationManager.ActiveConfiguration;
        var components = (assembly.GetComponents(true) as object[] ?? []).Cast<IComponent2>().ToArray();
        var names = assembly.GetExplodedViewNames2(configuration.Name) as string[] ?? [];
        var results = new List<object>();
        foreach (var name in names)
        {
            RequireDesign(assembly.ShowExploded2(true, name), "Could not open exploded view " + name);
            try
            {
                var steps = Enumerable.Range(0, configuration.GetNumberOfExplodeSteps()).Select(index =>
                {
                    var step = configuration.IGetExplodeStep(index) ??
                        throw new InvalidOperationException($"Could not read explode step {index} in {name}.");
                    step.GetExplodeDirection(out int direction);
                    return new
                    {
                        step.Name,
                        distanceMm = step.ExplodeDistance * 1000,
                        direction = ((swExplodeDirectionIndex_e)direction).ToString(),
                        reverse = step.ReverseTranslationDirection,
                        components = (step.GetComponents() as object[] ?? []).Cast<IComponent2>().Select(c => c.Name2).ToArray()
                    };
                }).ToArray();
                var moves = components.Select(c =>
                {
                    var initial = (double[])((IMathTransform)c.GetSpecificTransform(true)).ArrayData;
                    var exploded = (double[])((IMathTransform)c.GetSpecificTransform(false)).ArrayData;
                    return new { name = c.Name2, translationMm = new XYZ(1000 * (exploded[9] - initial[9]),
                        1000 * (exploded[10] - initial[10]), 1000 * (exploded[11] - initial[11])) };
                }).ToArray();
                results.Add(new { name, steps, moves });
            }
            finally { RequireDesign(assembly.ShowExploded2(false, name), "Could not collapse " + name); }
        }
        return results.ToArray();
    }
}
