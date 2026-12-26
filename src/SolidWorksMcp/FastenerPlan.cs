using System.ComponentModel;
using SolidWorks.Interop.sldworks;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swcommands;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

internal enum ClearanceFit { Normal, Close, Loose, Auto }
internal sealed record FastenerRequest(string Path, string? Configuration = null, ClearanceFit Fit = ClearanceFit.Normal,
    [property: Description("Optional direction from head to tip in model axes. Filters out non-parallel bores and reversed recesses or taps.")] XYZ? Direction = null,
    [property: Description("Minimum complete pitches protruding beyond the nut, 0..10.")] int MinimumThreads = 2,
    bool WizardOnly = false, string[]? Sizes = null,
    [property: Description("Tapped joints only. Minimum estimated usable thread engagement, default one nominal diameter.")] double? MinimumEngagementMm = null,
    [property: Description("Blind taps only. Minimum unused drill depth, default one pitch.")] double? BottomClearanceMm = null);
internal sealed record SkippedBore(string? Member, string Feature, XYZ PointMm, double DiameterMm, string Reason,
    bool NeedsReview = true, ThreadCandidate[]? PossibleThreads = null, ClearanceCandidate[]? NearbyClearances = null);
internal sealed record ThreadCandidate(string Size, double PitchMm);
internal sealed record ClearanceCandidate(string Size, double NormalDiameterMm, double DifferenceMm);
internal sealed record TapInfo(string Size, string? Member, string Feature, bool Blind, double DrillMm,
    double DepthMm, double ThreadDepthMm);
internal sealed record RecessInfo(string Kind, double DiameterMm, double DepthMm, double? AngleDeg);
internal sealed record JointInfo(string Head, RecessInfo? Recess, TapInfo? Tap, Reference? Cone,
    double HeadDiameterMm, double TopInsetMm, double TipFromEntryMm, double ThreadLengthMm,
    double? PenetrationMm, double? EffectiveEngagementMm, double? RequiredEngagementMm,
    double? BottomGapMm, double? RequiredBottomGapMm, double? ThreadRemainingMm);
internal sealed record FastenerSet(string Id, XYZ EntryMm, XYZ ExitMm, double GripMm, double[] DiametersMm,
    string Size, double NominalMm, double LengthMm, double PitchMm, double ProtrusionMm, double WasherMm,
    double WasherBoreMm, double NutMm, double NutBoreMm, double HeadMm, double HeadBearingMm,
    string[] HoleFeatures, Reference Entry, Reference? Exit, Reference[] Walls, ToolboxPart Bolt, ToolboxPart? Nut, ToolboxPart? Washer,
    JointInfo Joint);
internal sealed record FastenerPlan(string Path, string Configuration, FastenerRequest Request, FastenerSet[] Sets,
    SkippedBore[] Skipped, bool NativeCommandEnabled)
{
    public int ReviewCount => Skipped.Count(s => s.NeedsReview);
}

internal sealed partial class ToolboxCatalog
{
    internal const string BoltId = "GB_Fastener_Bolts_TYPE_15", NutId = "GB_NUT_TYPE05", WasherId = "GB_WASHER_TYPE_15";

    // Suggestions are deliberately separate from assembly decisions. A matching tap
    // drill is not evidence that the hole was threaded.
    internal SkippedBore[] Review(List<SkippedBore> skipped)
    {
        if (!skipped.Any(s => s.NeedsReview)) return skipped.ToArray();
        var threads = db.Rows("GB_DATA_THRD").Where(r => !string.IsNullOrEmpty(r["TAP_DRILL"])).ToArray();
        var clearances = db.Rows("GB_DATA_HW_ScrewClearances").Where(r => !string.IsNullOrEmpty(r["Normal_Fit"])).ToArray();
        return skipped.Select(s => !s.NeedsReview ? s : s with
        {
            PossibleThreads = s.Reason is "No exact GB clearance match" or "Blind, recessed or non-planar opening without verified thread"
                ? threads.Where(r => Math.Abs(Number(r["TAP_DRILL"])-s.DiameterMm) <= 0.01)
                    .Select(r => new ThreadCandidate(r["THD_DESC"],Number(r["TPU"]))).Distinct().ToArray() : null,
            NearbyClearances = s.Reason is "No exact GB clearance match" or "Ambiguous clearance diameter"
                ? clearances.Select(r => new ClearanceCandidate(r["SIZE"],Number(r["Normal_Fit"]),
                    Math.Round(s.DiameterMm-Number(r["Normal_Fit"]),4)))
                .Where(c => Math.Abs(c.DifferenceMm) <= 0.5).OrderBy(c => Math.Abs(c.DifferenceMm)).Take(2).ToArray() : null
        }).ToArray();
    }

    internal string Match(double diameter, ClearanceFit fit)
    {
        var table = Standards().Single(s => s["Name"] == "GB")["ScrewClearancesTable"];
        string[] columns = fit == ClearanceFit.Auto ? ["Close_Fit", "Normal_Fit", "Loose_Fit"] : [fit + "_Fit"];
        var matches = db.Rows(table).Where(row => columns.Any(k => !string.IsNullOrEmpty(row[k]) &&
            Math.Abs(Number(row[k]) - diameter) <= 0.01)).Select(r => r["SIZE"]).Distinct().ToArray();
        RequireDesign(matches.Length == 1, matches.Length == 0 ? "No exact GB clearance match" : "Ambiguous clearance diameter");
        return matches[0];
    }

    internal sealed record Hardware(ToolboxPart Bolt, ToolboxPart? Nut, ToolboxPart? Washer, double Pitch,
        double NutHeight, double NutBore, double Thickness, double WasherBore, double WasherOD,
        double Head, double Bearing, double Nominal, double Protrusion, JointInfo Joint);

    internal Hardware SelectSet(string size, double grip, FastenerRequest request, RecessInfo? recess, TapInfo? tap,
        Reference? cone, double bore)
    {
        const double tol = 1e-6;
        bool socket = recess?.Kind == "Counterbore", flat = recess?.Kind == "Countersink";
        var bolt = new ToolboxPart(socket ? "GB_SCREWS_TYPE01" : flat ? "GB_SCREWS_TYPE03" : BoltId, Size:size);
        var item = Find(bolt);
        var row = Size(item, size);
        double pitch = Number(row["Pitch"]), d = Number(row["Diameter"]);
        if (tap != null)
        {
            var thread = db.Rows("GB_DATA_HW_TappedHole").SingleOrDefault(r => Key(r["SIZE"]) == Key(tap.Size));
            RequireDesign(thread != null && Number(thread["Diameter"]) == d && Number(thread["Pitch"]) == pitch,
                "Tap designation or pitch does not match the available GB screw");
            var data = db.Rows("GB_DATA_THRD").Single(r => r["Size"] == size && Number(r["TPU"]) == pitch);
            RequireDesign(Math.Abs(Number(data["TAP_DRILL"]) - tap.DrillMm) <= 0.01,
                "Tap drill diameter conflicts with the GB designation");
            RequireDesign(tap.ThreadDepthMm > 0 && tap.ThreadDepthMm <= tap.DepthMm + tol,
                "Missing or inconsistent usable thread depth");
        }
        var washer = recess == null || tap == null ? new ToolboxPart(WasherId, Size:size) : null;
        var nut = tap == null ? new ToolboxPart(NutId, Size:size) : null;
        var w = washer == null ? null : Resolve(Find(washer), washer).DimensionsMm;
        var n = nut == null ? null : Resolve(Find(nut), nut).DimensionsMm;
        double t = w?["h@Base-Extrude"] ?? 0, h = n?["m@BaseNut"] ?? 0;
        double headHeight = recess == null ? 0 : Number(row["Head_Thickness"]);
        double headOD = recess == null ? 0 : Number(row["Head_Diameter"]);
        // GB/T 70.3 lengths include the head. The native cone reaches the nominal
        // shank radius at k, below the cylindrical lip at the top of the head.
        double inset = 0;
        if (recess != null)
        {
            RequireDesign(headOD > bore && recess.DiameterMm >= headOD + (socket ? 0.02 : 0),
                "Recess diameter does not fit screw head");
            RequireDesign(!flat || Math.Abs(recess.AngleDeg!.Value - 90) < 0.001, "Unsupported countersink angle");
            inset = socket ? recess.DepthMm - headHeight : (recess.DiameterMm-d)/2 - headHeight;
            RequireDesign(inset >= -tol, $"Head protrudes by {-inset:F3} mm");
            inset = Math.Max(0, inset);
        }
        double datum = socket ? recess!.DepthMm : flat ? inset : -t;
        double required = request.MinimumEngagementMm ?? d;
        double clearance = request.BottomClearanceMm ?? pitch;
        double minimum = tap == null ? t + h + request.MinimumThreads * pitch : required + pitch;
        double penetration = 0, threaded = 0;
        foreach (var length in Lengths(item,row).OrderBy(r => Number(r["Length"])))
        {
            double l = Number(length["Length"]);
            double reach = datum + l - grip;
            if (reach < minimum - tol) continue;
            if (tap != null)
            {
                RequireDesign(!tap.Blind || tap.DepthMm - reach >= clearance - tol,
                    "Bottom clearance insufficient for the shortest qualifying screw");
                RequireDesign(reach <= tap.ThreadDepthMm + tol && reach <= tap.DepthMm + tol,
                    "Screw exceeds usable thread depth or projects past the tapped part");
            }
            double b = length.TryGetValue("Thread_Length", out var value) ? Number(value) : l;
            if (b + tol < reach - (tap == null ? t : 0)) continue;
            bolt = bolt with {LengthMm=l, Grade=length.GetValueOrDefault("STYLE")};
            penetration = reach;
            threaded = b;
            break;
        }
        if (!bolt.LengthMm.HasValue) throw new InvalidOperationException("No enabled length with sufficient external thread");
        var dims = Resolve(item,bolt).DimensionsMm;
        if (recess == null) headHeight = dims["k@BaseHead"];
        RequireDesign((n == null || Math.Abs(n["D@ThreadCosmetic1"]-d)<tol &&
            Math.Abs(n["D@Sketch1"]-dims["D2@ThreadCosmetic1"])<tol) && (w == null || w["d1@Sketch1"] > d),
            "Inconsistent GB screw, nut and washer tables.");
        var joint = new JointInfo(socket ? "SocketCap" : flat ? "FlatSocket" : "HexBolt", recess, tap, cone,
            headOD, recess == null ? -t-headHeight : inset, grip+penetration, threaded,
            tap == null ? null : penetration, tap == null ? null : penetration-pitch, tap == null ? null : required,
            tap is {Blind:true} ? tap.DepthMm-penetration : null, tap is {Blind:true} ? clearance : null,
            tap == null ? null : tap.ThreadDepthMm-penetration);
        return new(bolt,nut,washer,pitch,h,n?["D@Sketch1"] ?? 0,t,w?["d1@Sketch1"] ?? 0,w?["d2@Sketch1"] ?? 0,
            headHeight,recess == null ? dims["dw@Sketch3"] : headOD,d,tap == null ? penetration-t-h : 0,joint);
    }
}

internal static class HoleScanner
{
    internal sealed record Measurement(string Id, double TopInsetMm, double TipFromEntryMm,
        double? EffectiveEngagementMm, double? BottomGapMm, double? ThreadRemainingMm,
        double? BeyondNutMm, bool Verified);

    // Project extrema of the actual saved solids onto the installed axis. Do not
    // infer head height from a non-negative face distance (it loses the sign).
    internal static Measurement[] Measure(IModelDoc2 doc, FastenerPlan plan, Dictionary<string,string> names)
    {
        var parts = ((object[])((IAssemblyDoc)doc).GetComponents(true)).Cast<IComponent2>().ToDictionary(c => c.Name2);
        var root = new Frame(null,(double[])parts[names["Base"]].Transform2.ArrayData);
        V Global(XYZ p) => root.World(new(p.X,p.Y,p.Z));
        return plan.Sets.Select(s =>
        {
            var start = Global(s.EntryMm);
            var axis = (Global(s.ExitMm)-start).Unit;
            double Extent(string id, double sign)
            {
                var part = parts[names[id]];
                var frame = new Frame(null,(double[])part.Transform2.ArrayData);
                var dir = (frame.Local(start+axis)-frame.Local(start))*sign;
                var solid = ((object[])((IPartDoc)part.GetModelDoc2()).GetBodies2((int)swBodyType_e.swSolidBody,false))
                    .Cast<IBody2>().Single();
                RequireDesign(solid.GetExtremePoint(dir.X,dir.Y,dir.Z,out double x,out double y,out double z),
                    "Cannot measure installed extremum of " + id);
                return (frame.World(new V(x,y,z)*1000)-start).Dot(axis);
            }
            double top = Extent(s.Id+"Bolt",-1), tip = Extent(s.Id+"Bolt",1);
            var j = s.Joint;
            double reach = tip-s.GripMm;
            double? beyond = s.Nut == null ? null : tip-Extent(s.Id+"Nut",1);
            double? effective = j.Tap == null ? null : Math.Min(reach,j.ThreadLengthMm)-s.PitchMm;
            double? bottom = j.Tap is {Blind:true} ? j.Tap.DepthMm-reach : null;
            double? remaining = j.Tap?.ThreadDepthMm-reach;
            const double tol = 0.0001;
            bool good = Math.Abs(tip-j.TipFromEntryMm) < tol && Math.Abs(top-j.TopInsetMm) < tol &&
                (j.Recess == null || top >= -tol) && (beyond == null || Math.Abs(beyond.Value-s.ProtrusionMm)<tol) &&
                (j.Tap == null || effective >= j.RequiredEngagementMm-tol && remaining >= -tol &&
                    (!j.Tap.Blind || bottom >= j.RequiredBottomGapMm-tol));
            return new Measurement(s.Id,top,tip,effective,bottom,remaining,beyond,good);
        }).ToArray();
    }

    // All scanner coordinates are millimetres. SOLIDWORKS API points and transform translations are metres.
    private readonly record struct V(double X, double Y, double Z)
    {
        public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V operator *(V a, double b) => new(a.X*b, a.Y*b, a.Z*b);
        public double Dot(V b) => X*b.X + Y*b.Y + Z*b.Z;
        public V Cross(V b) => new(Y*b.Z-Z*b.Y, Z*b.X-X*b.Z, X*b.Y-Y*b.X);
        public double Length => Math.Sqrt(Dot(this));
        public V Unit => Length > 1e-9 ? this * (1 / Length) : throw new InvalidOperationException("Zero direction vector.");
        public XYZ Point => new(X, Y, Z);
        public static V Read(double[] a, int start = 0) => new(a[start], a[start+1], a[start+2]);
        public V Side => Cross(Math.Abs(X) < 0.8 ? new(1,0,0) : new(0,1,0)).Unit;
        public double Sign => Math.Abs(Z) > 1e-6 ? Math.Sign(Z) : Math.Abs(Y) > 1e-6 ? Math.Sign(Y) : Math.Sign(X);
    }

    private sealed record Frame(string? Name, double[]? T)
    {
        public V World(V p) => T == null ? p : V.Read(T, 9)*1000 + V.Read(T)*p.X + V.Read(T,3)*p.Y + V.Read(T,6)*p.Z;
        public V Local(V p)
        {
            if (T == null) return p;
            var q = p - V.Read(T,9)*1000;
            return new(q.Dot(V.Read(T)), q.Dot(V.Read(T,3)), q.Dot(V.Read(T,6)));
        }
    }

    private sealed record Rim(V Center, IFace2 Face, RecessInfo? Recess = null, V? SeatCenter = null, Reference? Cone = null, bool Closed = false);
    private sealed record Bore(Frame Frame, string Feature, V A, V B, double Diameter, Reference Wall,
        Rim Near, Rim Far, string? WizardSize, string? Exclusion, TapInfo? Tap)
    {
        public V Axis => (B-A).Unit;
        public Bore Reverse() => this with { A=B, B=A, Near=Far, Far=Near };
        public SkippedBore Reject(string reason) => new(Frame.Name, Feature, A.Point, Diameter, reason,
            reason is not ("Already occupied" or "Not a Hole Wizard series" or "Outside requested direction") &&
            !reason.StartsWith("Excluded size "));
    }
    private sealed record Cylinder(V A, V B, double Diameter);
    private const double Epsilon = 0.001;

    private static bool On(IFace2 face, V p)
    {
        var closest = face.GetClosestPointOn(p.X/1000, p.Y/1000, p.Z/1000) as double[];
        return closest is {Length: >= 3} && (V.Read(closest)*1000 - p).Length < 1e-5;
    }

    private static Reference Seat(Bore bore, Rim end, double washerOD)
    {
        var axis = (bore.Far.Center - bore.Near.Center).Unit;
        var u = axis.Side;
        var v = axis.Cross(u);
        var center = end.SeatCenter ?? end.Center;
        // Refuse an overhanging washer or cap head and interrupted seating lands.
        for (int i = 0; i < 16; i++)
        {
            double a = i * Math.PI/8;
            var radial = u*Math.Cos(a) + v*Math.Sin(a);
            RequireDesign(On(end.Face, center + radial*(washerOD/2)), "Seat interrupted or too small");
        }
        var point = center + u*((washerOD + bore.Diameter)/4);
        RequireDesign(On(end.Face, point), "Missing washer seat");
        return new(ReferenceKind.Face, At: point.Point, Feature: end.Face.IGetFeature().Name,
            Surface: SurfaceKind.Planar, Member: bore.Frame.Name);
    }

    private static Rim? Mouth(IEdge edge, V center, V axis)
    {
        foreach (ICoEdge co in edge.GetCoEdges() as object[] ?? [])
        {
            var loop = co.IGetLoop2();
            var adjacent = loop.IGetFace();
            if (loop.IsOuter() || !adjacent.IGetSurface().IsPlane()) continue;
            if (Math.Abs(V.Read((double[])adjacent.Normal).Dot(axis)) > 0.999999) return new(center, adjacent);
        }
        return null;
    }

    // Follow topology, not a matching diameter somewhere else in the part. A counterbore
    // has a concentric annular shoulder, a countersink has a connected conical face.
    private static Rim? Opening(IEdge edge, V center, V axis, double diameter, Frame frame,
        HashSet<IFace2> outerWalls)
    {
        var plane = Mouth(edge,center,axis);
        IFace2? wall = null;
        if (plane != null)
        {
            var outer = (plane.Face.GetLoops() as object[] ?? []).Cast<ILoop2>().FirstOrDefault(l => l.IsOuter());
            if (outer?.GetEdges() is not object[] {Length:1} boundary) return plane;
            var rim = (IEdge)boundary[0];
            var curve = rim.IGetCurve();
            if (curve == null || !curve.IsCircle()) return plane;
            var circle = (double[])curve.CircleParams;
            if ((V.Read(circle)*1000-center).Length > Epsilon || circle[6]*2000 <= diameter) return plane;
            wall = (rim.GetCoEdges() as object[] ?? []).Cast<ICoEdge>().Select(c => c.IGetLoop2().IGetFace())
                .FirstOrDefault(f => f.IGetSurface().IsCylinder() && f.FaceInSurfaceSense());
            if (wall == null) return plane;
        }
        else
            wall = (edge.GetCoEdges() as object[] ?? []).Cast<ICoEdge>().Select(c => c.IGetLoop2().IGetFace())
                .FirstOrDefault(f => f.IGetSurface().IsCone());
        if (wall?.GetEdges() is not object[] {Length:2} edges) return null;
        foreach (IEdge other in edges)
        {
            var curve = other.IGetCurve();
            if (curve == null || !curve.IsCircle()) continue;
            var circle = (double[])curve.CircleParams;
            double outerD = circle[6]*2000;
            var top = V.Read(circle)*1000;
            double depth = (top-center).Length;
            if (outerD <= diameter+Epsilon || depth < Epsilon || (top-center).Cross(axis).Length > Epsilon) continue;
            var opening = Mouth(other,top,axis);
            if (opening == null) continue;
            if (plane != null)
            {
                outerWalls.Add(wall);
                return new(top,plane.Face,new("Counterbore",outerD,depth,null),center);
            }
            double angle = 360/Math.PI*Math.Atan((outerD-diameter)/(2*depth));
            var at = (top+center)*0.5 + axis.Side*((diameter+outerD)/4);
            if (!On(wall,at)) return null;
            var cone = new Reference(ReferenceKind.Face,At:at.Point,Feature:wall.IGetFeature().Name,
                Surface:SurfaceKind.Conical,Member:frame.Name);
            return new(top,opening.Face,new("Countersink",outerD,depth,angle),Cone:cone);
        }
        return null;
    }

    internal static FastenerPlan Scan(ISldWorks app, IModelDoc2 doc, FastenerRequest request)
    {
        RequireDesign(request.MinimumThreads is >= 0 and <= 10, "MinimumThreads must be in 0..10.");
        RequireDesign(request.MinimumEngagementMm is null or > 0 && request.BottomClearanceMm is null or > 0,
            "Engagement and bottom clearance must be positive.");
        V? direction = request.Direction is { } d ? new V(d.X,d.Y,d.Z).Unit : null;
        var holes = new List<Bore>();
        var skipped = new List<SkippedBore>();
        var solids = new List<Cylinder>();
        var uncertain = new List<(V Point, double Diameter)>();
        var planes = new List<(Frame Frame, IFace2 Face)>();
        void ReadPart(IModelDoc2 model, Frame frame)
        {
            bool hardware = model.Extension.ToolboxPartType != (int)swToolBoxPartType_e.swNotAToolboxPart;
            var outerWalls = new HashSet<IFace2>();
            var rejected = new List<(IFace2 Face, SkippedBore Row, V[] Ends)>();
            foreach (IBody2 body in ((IPartDoc)model).GetBodies2((int)swBodyType_e.swSolidBody, false) as object[] ?? [])
            foreach (IFace2 face in body.GetFaces() as object[] ?? [])
            {
                var surface = face.IGetSurface();
                if (surface.IsPlane()) planes.Add((frame, face));
                if (!surface.IsCylinder()) continue;
                var c = (double[])surface.CylinderParams;
                var axis = V.Read(c,3).Unit;
                var diameter = Math.Round(c[6]*2000, 6);
                bool inner = face.FaceInSurfaceSense();
                if (inner && hardware) continue;
                var rims = new List<(IEdge Edge, V Center)>();
                var edges = face.GetEdges() as object[] ?? [];
                foreach (IEdge edge in edges)
                {
                    var curve = edge.IGetCurve();
                    if (curve == null || !curve.IsCircle()) continue;
                    var circle = (double[])curve.CircleParams;
                    if (Math.Abs(circle[6] - c[6]) < 1e-8) rims.Add((edge, V.Read(circle)*1000));
                }
                var point = frame.World(rims.Count == 0 ? V.Read(c)*1000 : rims[0].Center);
                if (!inner)
                {
                    if (rims.Count == 2) solids.Add(new(point, frame.World(rims[1].Center), diameter));
                    continue;
                }
                var feature = face.IGetFeature();
                void Skip(string reason) => rejected.Add((face, new(frame.Name,feature.Name,point.Point,diameter,reason,
                    reason != "Outside requested direction"), rims.Select(r => frame.World(r.Center)).ToArray()));
                if (edges.Length != 2 || rims.Count != 2) { Skip("Partial, split or intersecting cylinder"); continue; }
                bool wizardFeature = feature.GetTypeName2() == "HoleWzd";
                var hw = wizardFeature ? feature.GetDefinition() as IWizardHoleFeatureData2 : null;
                var kind = (swWzdHoleTypes_e)(hw?.Type ?? -1);
                bool blindTap = kind is swWzdHoleTypes_e.swTapBlind or swWzdHoleTypes_e.swTapBlindCosmeticThread;
                bool throughTap = kind is swWzdHoleTypes_e.swTapThru or swWzdHoleTypes_e.swTapThruCosmeticThread
                    or swWzdHoleTypes_e.swTapThruThreadThru;
                var a = Opening(rims[0].Edge,rims[0].Center,axis,diameter,frame,outerWalls);
                var b = Opening(rims[1].Edge,rims[1].Center,axis,diameter,frame,outerWalls);
                if (blindTap && (a == null) != (b == null))
                {
                    var bottom = rims[a == null ? 0 : 1];
                    var end = (bottom.Edge.GetCoEdges() as object[] ?? []).Cast<ICoEdge>().Select(c => c.IGetLoop2().IGetFace())
                        .FirstOrDefault(f => f.IGetSurface().IsCone() || f.IGetSurface().IsPlane());
                    // A drill point must terminate in the solid. A second rim means it broke out.
                    if (end != null && end.GetEdges() is object[] {Length:1})
                    {
                        var closed = new Rim(bottom.Center,end,Closed:true);
                        a ??= closed;
                        b ??= closed;
                    }
                }
                if (a == null || b == null) { Skip("Blind, recessed or non-planar opening without verified thread"); continue; }
                var delta = frame.World(b.Center) - frame.World(a.Center);
                if (delta.Length < Epsilon) { Skip("Zero thickness"); continue; }
                var sign = direction?.Dot(delta.Unit) ?? delta.Unit.Sign;
                if (Math.Abs(sign) < 0.999999) { Skip("Outside requested direction"); continue; }
                if (sign < 0) (a,b) = (b,a);
                var mid = (rims[0].Center+rims[1].Center)*0.5 + axis.Side*(diameter/2);
                if (!On(face, mid)) { Skip("Incomplete cylindrical wall"); continue; }
                string? wizard = null, exclusion = null;
                TapInfo? tap = null;
                if (wizardFeature)
                {
                    var shape = (a.Recess ?? b.Recess)?.Kind;
                    if (hw == null || hw.Standard != "GB" || string.IsNullOrWhiteSpace(hw.FastenerSize))
                        exclusion = "Unsupported or missing GB Hole Wizard designation";
                    else if (blindTap || throughTap)
                    {
                        wizard = hw.FastenerSize;
                        bool throughThread = hw.ThreadEndCondition == (int)swWzdHoleThreadEndCondition_e.swEndThreadTypeTHROUGH_ALL;
                        if (shape != null || blindTap != (a.Closed || b.Closed) || throughTap && !throughThread ||
                            blindTap && throughThread)
                            exclusion = "Unverified tap opening or thread direction";
                        else tap = new(wizard,frame.Name,feature.Name,blindTap,diameter,delta.Length,
                            throughThread ? delta.Length : hw.ThreadDepth*1000);
                    }
                    else if (kind == swWzdHoleTypes_e.swHoleThru && shape == null &&
                             (hw.FastenerType2 == -1 || hw.FastenerType2 == (int)swWzdHoleStandardFastenerTypes_e.swStandardGBScrewClearances)
                         || kind == swWzdHoleTypes_e.swCounterBoreThru && shape == "Counterbore"
                         || kind is swWzdHoleTypes_e.swCounterSinkThru or swWzdHoleTypes_e.swCounterSinkThruWithoutHeadClearance &&
                             shape == "Countersink")
                        wizard = hw.FastenerSize;
                    else exclusion = "Unsupported Hole Wizard type or inconsistent geometry";
                }
                var wall = new Reference(ReferenceKind.Face, At: mid.Point, Feature: feature.Name,
                    Surface: SurfaceKind.Cylindrical, Member: frame.Name);
                holes.Add(new(frame, feature.Name, frame.World(a.Center), frame.World(b.Center), diameter, wall, a,b,wizard,exclusion,tap));
            }
            foreach (var reject in rejected.Where(r => !outerWalls.Contains(r.Face)))
            {
                skipped.Add(reject.Row);
                foreach (var p in reject.Ends) uncertain.Add((p,reject.Row.DiameterMm));
            }
        }

        if (doc is IPartDoc) ReadPart(doc, new(null,null));
        else
        {
            foreach (IComponent2 member in ((IAssemblyDoc)doc).GetComponents(false) as object[] ?? [])
            {
                if (member.IsSuppressed()) continue;
                var model = member.GetModelDoc2() as IModelDoc2 ?? throw new InvalidOperationException("Resolve component " + member.Name2);
                if (model is not IPartDoc) continue;
                RequireDesign(!model.GetSaveFlag() && model.ConfigurationManager.ActiveConfiguration.Name == member.ReferencedConfiguration,
                    "Save and activate the referenced configuration of " + member.Name2);
                var transform = (double[])member.Transform2.ArrayData;
                RequireDesign(Math.Abs(transform[12]-1) < 1e-8, "Scaled components are unsupported.");
                ReadPart(model, new(member.Name2, transform));
            }
        }

        using var catalog = new ToolboxCatalog(app);
        var sets = new List<FastenerSet>();
        var remaining = holes.ToHashSet();
        while (remaining.Count > 0)
        {
            var seed = remaining.First();
            var axis = seed.Axis;
            var group = remaining.Where(h => h.Axis.Dot(axis) > 0.999999 &&
                (h.A-seed.A).Cross(axis).Length <= Epsilon && (h.B-seed.A).Cross(axis).Length <= Epsilon)
                .OrderBy(h => h.A.Dot(axis)).ToArray();
            remaining.ExceptWith(group);
            try
            {
                foreach (var hole in group)
                    if (hole.Exclusion != null) throw new InvalidOperationException(hole.Exclusion);
                RequireDesign(!request.WizardOnly || group.Any(h => h.WizardSize != null), "Not a Hole Wizard series");
                RequireDesign(group.Zip(group.Skip(1)).All(pair => (pair.First.B-pair.Second.A).Length <= Epsilon),
                    "Non-contacting or overlapping stack");
                RequireDesign(!holes.Except(group).Any(h => h.Axis.Dot(axis) > 0.999999 &&
                    (h.A-group[0].A).Cross(axis).Length < (h.Diameter+group[0].Diameter)/2 &&
                    (Math.Abs((h.A-group[^1].B).Dot(axis)) < Epsilon || Math.Abs((h.B-group[0].A).Dot(axis)) < Epsilon)),
                    "Offset or partially overlapping holes");
                // Resolve orientation from the entry seat and receiving thread, before sizing.
                var stack = group;
                if (group[0].Tap != null || group[^1].Far.Recess != null)
                {
                    RequireDesign(direction == null, "Outside requested direction");
                    stack = group.Reverse().Select(h => h.Reverse()).ToArray();
                    axis = axis * -1;
                }
                var first = stack[0];
                var last = stack[^1];
                var tap = last.Tap;
                RequireDesign(first.Tap == null && stack.SkipLast(1).All(h => h.Tap == null) &&
                    !last.Near.Closed, "A tapped receiver requires an aligned clearance part on its entry side");
                RequireDesign(stack.All(h => h.Far.Recess == null) && stack.Skip(1).All(h => h.Near.Recess == null),
                    "Multiple or internal head recesses");
                var pass = tap == null ? stack : stack[..^1];
                var start = first.A;
                var end = pass[^1].B;
                var grip = (end-start).Length;
                var recess = first.Near.Recess;
                RequireDesign(!solids.Any(s => s.Diameter <= pass.Max(h => h.Diameter) + Epsilon &&
                    (s.A-start).Cross(axis).Length < Epsilon && (s.B-start).Cross(axis).Length < Epsilon &&
                    Math.Max((s.A-start).Dot(axis), (s.B-start).Dot(axis)) > Epsilon &&
                    Math.Min((s.A-start).Dot(axis), (s.B-start).Dot(axis)) < grip-Epsilon), "Already occupied");
                RequireDesign(!uncertain.Any(p => (p.Point-start).Cross(axis).Length < (p.Diameter+first.Diameter)/2 &&
                    (Math.Abs((p.Point-start).Dot(axis)) < Epsilon || Math.Abs((p.Point-end).Dot(axis)) < Epsilon)),
                    "Adjacent bore has no confirmed thread or seating geometry");
                var sizes = pass.Select(h => catalog.Match(h.Diameter, request.Fit)).Distinct().ToArray();
                RequireDesign(sizes.Length == 1 && pass.All(h => h.WizardSize == null || h.WizardSize == sizes[0]),
                    "Conflicting bore sizes or Hole Wizard designation");
                var size = sizes[0];
                RequireDesign(request.Sizes == null || request.Sizes.Contains(size, StringComparer.OrdinalIgnoreCase), "Excluded size " + size);
                RequireDesign(!planes.Any(p => On(p.Face, p.Frame.Local(start)) || On(p.Face, p.Frame.Local(end))),
                    "Opening blocked by a solid face");
                var set = catalog.SelectSet(size,grip,request,recess,tap,first.Near.Cone,first.Diameter);
                Reference seat;
                if (first.Near.Cone != null)
                {
                    var top = first.Near.Center + (first.Far.Center-first.Near.Center).Unit.Side * (recess!.DiameterMm/2 + 0.01);
                    RequireDesign(On(first.Near.Face,top), "Missing countersink reference plane");
                    seat = new(ReferenceKind.Face,At:top.Point,Feature:first.Near.Face.IGetFeature().Name,
                        Surface:SurfaceKind.Planar,Member:first.Frame.Name);
                }
                else seat = Seat(first, first.Near, recess == null ? set.WasherOD : set.Joint.HeadDiameterMm);
                sets.Add(new("F" + (sets.Count+1).ToString("D3"), start.Point, end.Point, grip, pass.Select(h => h.Diameter).ToArray(),
                    size, set.Nominal, set.Bolt.LengthMm!.Value, set.Pitch, set.Protrusion, set.Thickness,
                    set.WasherBore, set.NutHeight, set.NutBore, set.Head, set.Bearing,
                    stack.Select(h => h.WizardSize == null ? h.Feature : h.Feature+" (Hole Wizard "+h.WizardSize+")").ToArray(),
                    seat,tap == null ? Seat(last,last.Far,set.WasherOD) : null,pass.Select(h => h.Wall).ToArray(),
                    set.Bolt,set.Nut,set.Washer,set.Joint));
            }
            catch (InvalidOperationException ex) { skipped.AddRange(group.Select(h => h.Reject(ex.Message))); }
        }
        return new(doc.GetPathName(), doc.ConfigurationManager.ActiveConfiguration.Name, request, sets.ToArray(),
            catalog.Review(skipped), doc is IAssemblyDoc && app.IsCommandEnabled((int)swCommands_e.swCommands_SmartFasteners));
    }
}
