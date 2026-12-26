using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

internal static class DesignReferences
{
    internal static double Mm(double value) => value / 1000;
    internal static double Rad(double value) => value * Math.PI / 180;
    internal static double Positive(double value)
    {
        RequireDesign(double.IsFinite(value) && value > 0, "Expected a positive finite length, scale or angle.");
        return value;
    }

    internal static IFeature Feature(IModelDoc2 doc, string name)
    {
        int index = name switch { "$front" => 0, "$top" => 1, "$right" => 2, _ => -1 };
        for (var f = doc.IFirstFeature(); f is not null; f = f.IGetNextFeature())
        {
            if (index >= 0 && f.GetTypeName2() == "RefPlane")
            {
                if (index-- == 0) return f;
            }
            else if (index < 0 && f.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) return f;
        }
        // Includes sketches absorbed by a feature.
        if (doc is IPartDoc part && part.IFeatureByName(name) is { } nested) return nested;
        throw new InvalidOperationException("Unknown feature: " + name);
    }

    internal static int EntityType(ReferenceKind kind) => (int)(kind switch
    {
        ReferenceKind.Face => swSelectType_e.swSelFACES,
        ReferenceKind.Edge => swSelectType_e.swSelEDGES,
        ReferenceKind.Vertex => swSelectType_e.swSelVERTICES,
        _ => throw new InvalidOperationException("Expected a face, edge or vertex.")
    });

    internal static void Select(IModelDoc2 doc, Reference r, bool append = false, int mark = 0)
    {
        if (r.Feature != null)
        {
            var data = doc.ISelectionManager.CreateSelectData();
            data.Mark = mark;
            RequireDesign(((IEntity)FeatureFace(doc, r)).Select4(append, data), "Could not select face of " + r.Feature);
            return;
        }
        RequireDesign(r.Surface == null, "Surface filtering requires a feature.");
        RequireDesign((r.Name is null) != (r.At is null), "Supply exactly one reference name or pick point.");
        bool selected;
        if (r.Kind is ReferenceKind.Plane or ReferenceKind.Axis)
        {
            var f = Feature(doc, r.Name ?? throw new InvalidOperationException("Plane/axis needs a feature name."));
            RequireDesign(f.GetTypeName2() == (r.Kind == ReferenceKind.Plane ? "RefPlane" : "RefAxis"), "Reference type mismatch.");
            selected = f.Select2(append, mark);
        }
        else if (r.At is { } p)
            selected = doc.Extension.SelectByID2("", r.Kind.ToString().ToUpperInvariant(), Mm(p.X), Mm(p.Y), Mm(p.Z), append, mark, null, 0);
        else
        {
            var data = doc.ISelectionManager.CreateSelectData();
            data.Mark = mark;
            selected = ((IPartDoc)doc).IGetEntityByName(r.Name!, EntityType(r.Kind))?.Select4(append, data) == true;
        }
        RequireDesign(selected, $"Could not select {r.Kind} {r.Name ?? r.At?.ToString()}.");
    }

    internal static void InComponent(IModelDoc2 assembly, IComponent2 component, Reference r, bool append, int mark)
    {
        if (r.Member != null)
        {
            foreach (string segment in r.Member.Split('/'))
            {
                var target = component.Name2 + "/" + segment;
                component = (component.GetChildren() as object[] ?? []).Cast<IComponent2>()
                    .SingleOrDefault(c => c.Name2.Equals(target, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException("Missing assembly member " + target);
            }
        }
        RequireDesign(r.Feature != null || (r.Name is not null && r.At is null && r.Surface is null), "Assembly references require a native name or a feature face.");
        RequireDesign(r.Feature == null || r.Kind == ReferenceKind.Face, "Feature-based selection requires a face.");
        var model = component.GetModelDoc2() as IModelDoc2 ?? throw new InvalidOperationException("Unresolved " + component.Name2);
        if (r.Kind is ReferenceKind.Plane or ReferenceKind.Axis)
        {
            var f = Feature(model, r.Name!);
            string type = r.Kind == ReferenceKind.Plane ? "PLANE" : "AXIS";
            RequireDesign(assembly.Extension.SelectByID2(f.Name + "@" + component.GetSelectByIDString(), type, 0, 0, 0, append, mark, null, 0),
                $"Could not select {component.Name2}/{f.Name}.");
            return;
        }
        var entity = r.Feature != null ? (IEntity)FeatureFace(model, r) : (model as IPartDoc)?.IGetEntityByName(r.Name!, EntityType(r.Kind));
        var instanceEntity = entity is null ? null : component.GetCorrespondingEntity(entity) as IEntity;
        var data = assembly.ISelectionManager.CreateSelectData();
        data.Mark = mark;
        RequireDesign(instanceEntity?.Select4(append, data) == true, $"Could not select {component.Name2}/{r.Name}.");
    }

    private static IFace2 FeatureFace(IModelDoc2 model, Reference r)
    {
        RequireDesign(r.Kind == ReferenceKind.Face && r.Name == null, "Specify a feature face without an entity name.");
        var matches = (Feature(model, r.Feature!).GetFaces() as object[] ?? []).Cast<IFace2>().Where(face =>
        {
            var surface = face.IGetSurface();
            bool eligible = r.Surface switch
            {
                SurfaceKind.Planar => surface.IsPlane(),
                SurfaceKind.Cylindrical => surface.IsCylinder(),
                SurfaceKind.Conical => surface.IsCone(),
                SurfaceKind.BSpline => surface.Identity() == (int)swSurfaceTypes_e.BSURF_TYPE,
                SurfaceKind.Offset => surface.IsOffset(),
                _ => true
            };
            if (!eligible || r.At is not { } p) return eligible;
            var q = face.GetClosestPointOn(Mm(p.X), Mm(p.Y), Mm(p.Z)) as double[];
            return q is { Length: >= 3 } && Math.Abs(q[0] - Mm(p.X)) < 1e-7 &&
                Math.Abs(q[1] - Mm(p.Y)) < 1e-7 && Math.Abs(q[2] - Mm(p.Z)) < 1e-7;
        }).ToArray();
        RequireDesign(matches.Length == 1, $"Expected one face on {r.Feature}; matched {matches.Length}.");
        return matches[0];
    }
}
