using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using static SolidWorksMcp.DesignReferences;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

internal static class DesignInspection
{
    internal static object Part(IModelDoc2 doc, PartInspection r)
    {
        var part = (IPartDoc)doc;
        var solids = (part.GetBodies2((int)swBodyType_e.swSolidBody, false) as object[] ?? []).Cast<IBody2>().ToArray();
        var sheets = (part.GetBodies2((int)swBodyType_e.swSheetBody, false) as object[] ?? []).Cast<IBody2>().ToArray();
        var bodies = solids.Length > 0 ? solids : sheets;
        RequireDesign(bodies.Length > 0, "Part has no solid or surface bodies.");
        object Resolve(Reference reference)
        {
            Select(doc, reference);
            return doc.ISelectionManager.GetSelectedObject6(1, -1);
        }
        double Extreme(int axis, int sign)
        {
            var points = bodies.Select(b =>
            {
                RequireDesign(b.GetExtremePoint(axis == 0 ? sign : 0, axis == 1 ? sign : 0, axis == 2 ? sign : 0, out var x, out var y, out var z),
                    "Could not measure solid extent.");
                return 1000 * (axis == 0 ? x : axis == 1 ? y : z);
            });
            return sign > 0 ? points.Max() : points.Min();
        }
        var dimensions = (r.Parameters ?? []).Select(name =>
        {
            var d = doc.IParameter(name) ?? throw new InvalidOperationException("Missing dimension " + name);
            var type = (swDimensionParamType_e)d.GetType();
            return type switch
            {
                swDimensionParamType_e.swDimensionParamTypeDoubleLinear => new { name, value = d.SystemValue * 1000, unit = "mm" },
                swDimensionParamType_e.swDimensionParamTypeDoubleAngular => new { name, value = d.SystemValue * 180 / Math.PI, unit = "deg" },
                _ => new { name, value = d.SystemValue, unit = type.ToString() }
            };
        }).ToArray();
        var cylinders = (r.Cylinders ?? []).Select(reference =>
        {
            var surface = (Resolve(reference) as IFace2)?.IGetSurface();
            RequireDesign(surface?.IsCylinder() == true, "Requested face is not cylindrical.");
            var c = (double[])surface!.CylinderParams;
            return new { reference.Name, diameterMm = c[6] * 2000, axisPointMm = new XYZ(c[0] * 1000, c[1] * 1000, c[2] * 1000), axis = new XYZ(c[3], c[4], c[5]) };
        }).ToArray();
        var gaps = (r.Gaps ?? []).ToDictionary(g => g.Name, g => Closest(doc, Resolve(g.A), Resolve(g.B)));
        var features = (r.Features ?? []).Select(name =>
        {
            var f = Feature(doc, name);
            var faces = (f.GetFaces() as object[] ?? []).Cast<IFace2>();
            return new
            {
                name,
                type = f.GetTypeName2(),
                error = f.GetErrorCode2(out bool warning),
                warning,
                sketchStatus = (f.GetSpecificFeature2() as ISketch)?.GetConstrainedStatus(),
                surfaceTypes = faces.Select(face => ((swSurfaceTypes_e)face.IGetSurface().Identity()).ToString()).ToArray(),
                thicknessMm = (f.GetDefinition() as IThickenFeatureData)?.Thickness * 1000
            };
        }).ToArray();
        return new
        {
            path = doc.GetPathName(),
            toolboxPartType = ((swToolBoxPartType_e)doc.Extension.ToolboxPartType).ToString(),
            configuration = doc.ConfigurationManager.ActiveConfiguration.Name,
            solidCount = solids.Length,
            sheetCount = sheets.Length,
            minMm = new XYZ(Extreme(0, -1), Extreme(1, -1), Extreme(2, -1)),
            maxMm = new XYZ(Extreme(0, 1), Extreme(1, 1), Extreme(2, 1)),
            dimensions,
            cylinders,
            minimumGapsMm = gaps,
            features
        };
    }

    internal static double Closest(IModelDoc2 doc, object a, object b)
    {
        double distance = doc.ClosestDistance(a, b, out var p1, out var p2);
        RequireDesign(distance >= 0 && p1 is double[] && p2 is double[], "Could not determine closest points.");
        return distance * 1000;
    }

    internal static object Move(IMathUtility math, IModelDoc2 doc, Motion m)
    {
        doc.ClearSelection2(true);
        ((IAssemblyDoc)doc).ResolveAllLightWeightComponents(false);
        RequireDesign(doc.ForceRebuild3(false), "Assembly failed to rebuild before motion.");
        var components = (((IAssemblyDoc)doc).GetComponents(false) as object[] ?? []).Cast<IComponent2>()
            .Where(c => !c.IsSuppressed()).ToArray();
        var byName = components.ToDictionary(c=>c.Name2,StringComparer.OrdinalIgnoreCase);
        var instance = byName.GetValueOrDefault(m.Component) ??
            throw new InvalidOperationException("Unknown component " + m.Component);
        RequireDesign((m.Translation != null && m.AngleDeg == null && m.Axis == null && m.Pivot == null) ||
            (m.Translation == null && m.AngleDeg != null && m.Axis != null && m.Pivot != null), "Specify translation or axis rotation.");
        var start = instance.Transform2;
        var startData = (double[])start.ArrayData;
        RequireDesign(m.Steps is >= 1 and <= 720 && Math.Abs(m.AngleDeg ?? 0) <= 64800, "Use 1 to 720 motion steps and at most 180 turns.");
        int count = Math.Max(m.Steps, (int)Math.Ceiling(Math.Abs(m.AngleDeg ?? 0) / (m.Drive == null ? 90 : 45)));
        RequireDesign(count <= 720, "Motion needs more than 720 steps.");
        IMathTransform Delta(double fraction)
        {
            IMathTransform delta;
            if (m.Translation is { } p)
                delta = (IMathTransform)math.CreateTransform(new double[] { 1, 0, 0, 0, 1, 0, 0, 0, 1,
                    Mm(p.X)*fraction, Mm(p.Y)*fraction, Mm(p.Z)*fraction, 1, 0, 0, 0 });
            else
            {
                var axis = UnitVector(m.Axis!);
                var pivot = m.Pivot!;
                delta = (IMathTransform)math.CreateTransformRotateAxis(math.CreatePoint(new double[] { Mm(pivot.X), Mm(pivot.Y), Mm(pivot.Z) }),
                    math.CreateVector(new double[] { axis.X, axis.Y, axis.Z }), Rad(m.AngleDeg!.Value)*fraction);
            }
            return delta;
        }
        IMathTransform Goal(double fraction) => start.IMultiply((MathTransform)Delta(fraction));
        RequireDesign(m.Drive == null || m.Axis != null, "Angle drive requires an axis rotation.");
        // A solver can move other floating components. All motion probes run on a private read-only open.
        var prior = components.ToDictionary(c => c.Name2, c => (double[])c.Transform2.ArrayData, StringComparer.OrdinalIgnoreCase);
        var tracked = (m.Track ?? []).Select(t =>
        {
            var c = byName.GetValueOrDefault(t.Component)
                ?? throw new InvalidOperationException("Unknown or suppressed follower " + t.Component);
            return (Target:t, Part:c, Axis:UnitVector(t.Axis ?? m.Axis ?? new XYZ(0,0,1)));
        }).ToArray();
        var previous = tracked.Select(t => prior[t.Target.Component]).ToArray();
        var totals = new double[tracked.Length];
        var samples = new List<object>();
        bool solved = true, reached = true, verified = true;
        int attempted = 0;
        double driverAngle = 0;
        var prevDriver = startData;
        IFeature? driver = null;
        IDimension? angle = null;
        bool Solve(double fraction)
        {
            if (m.Drive is not {} drive)
                return instance.SetTransformAndSolve3((MathTransform)Goal(fraction),true) && doc.ForceRebuild3(false);
            double degrees = drive.InitialDeg + (drive.Reverse ? -1 : 1)*fraction*m.AngleDeg!.Value;
            degrees = (degrees % 360 + 360) % 360;
            angle!.SystemValue = Rad(degrees);
            return doc.EditRebuild3() && Math.Abs(angle.SystemValue-Rad(degrees)) < 1e-7;
        }
        try
        {
            if (m.Drive is {} drive)
            {
                var ground = byName.GetValueOrDefault(drive.Ground.Component);
                RequireDesign(ground != null && ground.IsFixed() && !instance.IsFixed() &&
                    drive.InitialDeg is >= 0 and < 360, "Select a fixed ground, floating driver and initial angle in [0,360).");
                InComponent(doc,ground!,drive.Ground.Reference,false,1);
                InComponent(doc,instance,drive.DriverPlane,true,1);
                double a = Rad(drive.InitialDeg);
                var added = ((IAssemblyDoc)doc).AddMate5((int)swMateType_e.swMateANGLE,
                    (int)swMateAlign_e.swMateAlignALIGNED,false,0,0,0,0,0,a,a,a,false,false,0,out int status);
                driver = added as IFeature ?? throw new InvalidOperationException("Temporary angular drive failed: "+(swAddMateError_e)status);
                doc.ClearSelection2(true);
                angle = doc.IParameter("D1@"+driver.Name) ?? throw new InvalidOperationException("Missing angle dimension.");
                RequireDesign(doc.EditRebuild3() && components.All(c=>SamePose(c,prior[c.Name2])),
                    "The initial drive angle does not match the saved pose.");
            }
            for (int step = 1; step <= count; step++)
            {
                double fraction = (double)step/count;
                var target = Goal(fraction);
                attempted = step;
                solved = Solve(fraction);
                reached &= solved && SamePose(instance,(double[])target.ArrayData);
                var poseNow = (double[])instance.Transform2.ArrayData;
                if (m.Axis != null) driverAngle += SignedTurn(prevDriver, poseNow, UnitVector(m.Axis));
                prevDriver = poseNow;
                var followers = tracked.Select((t,i) =>
                {
                    var pose = (double[])t.Part.Transform2.ArrayData;
                    var origin = prior[t.Target.Component];
                    totals[i] += SignedTurn(previous[i],pose,t.Axis);
                    previous[i] = pose;
                    var displacementMm = Displacement(origin,pose);
                    bool valid = (!t.Target.ExpectedDeg.HasValue || Math.Abs(totals[i]-fraction*t.Target.ExpectedDeg.Value)<0.001)
                        && (t.Target.ExpectedMm is not {} mm || (Math.Abs(displacementMm.X-fraction*mm.X)<0.001 &&
                            Math.Abs(displacementMm.Y-fraction*mm.Y)<0.001 && Math.Abs(displacementMm.Z-fraction*mm.Z)<0.001));
                    verified &= valid;
                    return new { t.Target.Component, signedDeg=totals[i], displacementMm, valid };
                }).ToArray();
                var hits = m.CheckInterference ? ModelSupport.Interferences(doc) : null;
                verified &= hits is not { Length: > 0 };
                samples.Add(new { step, driverDeg=driverAngle, followers, interferences=hits });
                if (!solved) break;
            }
            var end = (double[])instance.Transform2.ArrayData;
            var relative = (double[])start.IInverse().IMultiply(instance.Transform2).ArrayData;
            var rotation = Math.Acos(Math.Clamp((relative[0] + relative[4] + relative[8] - 1) / 2, -1, 1)) * 180 / Math.PI;
            return new
            {
                instance = m.Component,
                solved,
                reached,
                verified = reached && verified,
                signedDeg = driverAngle,
                samples,
                rotationDeg = rotation,
                displacementMm = Displacement(startData,end)
            };
        }
        finally
        {
            // A full-turn driver can be back at its start while its followers are not.
            for (int i = attempted-1; i >= 0; i--)
                if (!Solve((double)i/count)) break;
            if (driver != null)
            {
                doc.ClearSelection2(true);
                RequireDesign(driver.Select2(false,0) && doc.Extension.DeleteSelection2(0),
                    "Could not remove temporary angular drive. Discarding the read-only session.");
            }
            foreach (var c in components.Where(c => !c.IsFixed()))
            {
                var old = prior[c.Name2];
                if (!SamePose(c, old))
                    c.SetTransformAndSolve3((MathTransform)math.CreateTransform(old), true);
            }
            RequireDesign(doc.ForceRebuild3(false) && components.Where(c => !c.IsSuppressed()).All(c => SamePose(c, prior[c.Name2])),
                "Motion probe could not restore starting poses; discarding the read-only session.");
        }
    }

    private static XYZ UnitVector(XYZ v)
    {
        double d = Positive(Math.Sqrt(v.X*v.X+v.Y*v.Y+v.Z*v.Z));
        return new(v.X/d,v.Y/d,v.Z/d);
    }

    private static XYZ Displacement(double[] a, double[] b) =>
        new(1000*(b[9]-a[9]),1000*(b[10]-a[10]),1000*(b[11]-a[11]));

    // SOLIDWORKS stores local basis vectors as rows. A^T B is the increment in assembly axes.
    private static double SignedTurn(double[] a, double[] b, XYZ axis)
    {
        double R(int i,int j) => a[i]*b[j]+a[i+3]*b[j+3]+a[i+6]*b[j+6];
        double s = (R(1,2)-R(2,1))*axis.X+(R(2,0)-R(0,2))*axis.Y+(R(0,1)-R(1,0))*axis.Z;
        return Math.Atan2(s,R(0,0)+R(1,1)+R(2,2)-1)*180/Math.PI;
    }

    private static bool SamePose(IComponent2 c, double[] old) =>
        ((double[])c.Transform2.ArrayData).Take(13).Zip(old).All(t => Math.Abs(t.First - t.Second) < 1e-8);
}
