using System.Runtime.InteropServices;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using static SolidWorksMcp.DesignReferences;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

internal static class DesignSketch
{
    internal static IFeature Create(IModelDoc2 doc, Profile recipe)
    {
        Select(doc, recipe.Support);
        var sm = doc.SketchManager;
        sm.InsertSketch(true);
        var sketch = sm.ActiveSketch ?? throw new InvalidOperationException("Sketch support was rejected.");
        var entities = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        var origin = (ISketch)Origin(doc).GetSpecificFeature2();
        entities.Add("$origin", ((object[])origin.GetSketchPoints2())[0]);
        bool oldAdd = sm.AddToDB;
        try
        {
            sm.AddToDB = true;
            RequireDesign(recipe.Curves.Length > 0, "Empty sketch.");
            foreach (var c in recipe.Curves)
            {
                var a = c.Start;
                var b = c.End ?? a;
                var o = c.Center ?? a;
                RequireDesign(c.Kind == CurveKind.Circle || c.End != null, "Line/arc needs an end point.");
                RequireDesign(c.Kind != CurveKind.Arc || c.Center != null, "Arc needs a center.");
                ISketchSegment? seg = c.Kind switch
                {
                    CurveKind.Circle => sm.CreateCircleByRadius(Mm(a.X), Mm(a.Y), 0, Mm(Positive(c.RadiusMm ?? 0))),
                    CurveKind.Arc => sm.CreateArc(Mm(o.X), Mm(o.Y), 0, Mm(a.X), Mm(a.Y), 0, Mm(b.X), Mm(b.Y), 0, (short)(c.Clockwise ? -1 : 1)),
                    CurveKind.Centerline => sm.CreateCenterLine(Mm(a.X), Mm(a.Y), 0, Mm(b.X), Mm(b.Y), 0),
                    _ => sm.CreateLine(Mm(a.X), Mm(a.Y), 0, Mm(b.X), Mm(b.Y), 0)
                };
                RequireDesign(seg is not null, "Invalid curve: " + c.Id);
                entities.Add(c.Id, seg!);
                if (seg is ISketchLine line)
                {
                    entities.Add(c.Id + ".start", line.IGetStartPoint2());
                    entities.Add(c.Id + ".end", line.IGetEndPoint2());
                }
                else if (seg is ISketchArc arc)
                {
                    entities.Add(c.Id + ".center", arc.IGetCenterPoint2());
                    if (c.Kind == CurveKind.Arc)
                    {
                        entities.Add(c.Id + ".start", arc.IGetStartPoint2());
                        entities.Add(c.Id + ".end", arc.IGetEndPoint2());
                    }
                }
            }
        }
        finally { sm.AddToDB = oldAdd; }
        object Lookup(string id) => entities.TryGetValue(id, out var item) ? item :
            throw new InvalidOperationException("Unknown sketch entity: " + id);
        foreach (var r in recipe.Relations ?? [])
        {
            // SOLIDWORKS expects a SAFEARRAY of IDispatch pointers, rather than variants.
            var dispatch = r.Entities.Select(id => new DispatchWrapper(Lookup(id))).ToArray();
            RequireDesign(sketch.RelationManager.AddRelation(dispatch, (int)r.Type) != null,
                "Could not add sketch relation " + r.Type);
        }
        foreach (var d in recipe.Dimensions ?? [])
        {
            doc.ClearSelection2(true);
            foreach (var id in d.Entities)
            {
                var obj = Lookup(id);
                bool append = doc.ISelectionManager.GetSelectedObjectCount2(-1) > 0;
                bool ok = obj is ISketchPoint pt ? pt.Select4(append, null) : ((ISketchSegment)obj).Select4(append, null);
                RequireDesign(ok, "Could not select " + id);
            }
            double x = Mm(d.Label.X), y = Mm(d.Label.Y);
            var display = d.Kind switch
            {
                DimensionKind.Horizontal => doc.IAddHorizontalDimension2(x, y, 0),
                DimensionKind.Vertical => doc.IAddVerticalDimension2(x, y, 0),
                DimensionKind.Diameter => doc.IAddDiameterDimension2(x, y, 0),
                DimensionKind.Radius => doc.IAddRadialDimension2(x, y, 0),
                _ => doc.IAddDimension2(x, y, 0)
            };
            var dim = display?.GetDimension2(0);
            RequireDesign(dim?.DrivenState == (int)swDimensionDrivenState_e.swDimensionDriving, "Could not create driving dimension " + d.Name);
            dim!.Name = d.Name;
            RequireDesign(dim.Name == d.Name, "Dimension name rejected: " + d.Name);
        }
        doc.ClearSelection2(true);
        sm.InsertSketch(true);
        return (IFeature)sketch;
    }

    private static IFeature Origin(IModelDoc2 doc)
    {
        for (var f = doc.IFirstFeature(); f != null; f = f.IGetNextFeature())
            if (f.GetTypeName2() == "OriginProfileFeature") return f;
        throw new InvalidOperationException("No sketch origin.");
    }
}
