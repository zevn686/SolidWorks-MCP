using System.Text.Json;
using SolidWorks.Interop.swconst;
using SolidWorks.Interop.swcommands;

namespace SolidWorksMcp;

internal sealed record NativeFastenerPanel(string Path);

internal sealed partial class SolidWorksSession
{
    public object OpenFastenerPanel(NativeFastenerPanel request)
    {
        var path = WorkspaceDocument(request.Path, ".SLDASM");
        var app = Attach();
        Compatibility.RequireToolbox(app.RevisionNumber());
        var active = app.IActiveDoc2;
        RequireDesign(active != null &&
            path.Equals(active.GetPathName(), StringComparison.OrdinalIgnoreCase), "Activate the exact saved workspace assembly first.");
        const int command = (int)swCommands_e.swCommands_SmartFasteners;
        app.GetRunningCommandInfo(out _, out _, out var busy);
        RequireDesign(!busy, "Finish the active command first.");
        // IsCommandEnabled can be true even when SOLIDWORKS only displays a missing-Toolbox warning.
        var library = Path.Combine(app.GetExecutablePath(), "Toolbox", "SwBrowser.dll");
        RequireDesign(File.Exists(library), "Missing installed Toolbox Library: " + library);
        var load = (swLoadAddinError_e)app.LoadAddIn(library);
        RequireDesign(load is swLoadAddinError_e.swSuccess or swLoadAddinError_e.swAddinAlreadyLoaded,
            "Could not load the SOLIDWORKS Toolbox Library: " + load);
        RequireDesign(ReferenceEquals(active, app.IActiveDoc2) && app.IsCommandEnabled(command),
            "Smart Fasteners unavailable on the requested assembly.");
        RequireDesign(app.RunCommand(command, ""), "SOLIDWORKS did not accept the Smart Fasteners command.");
        app.GetRunningCommandInfo(out int running, out string title, out bool uiActive);
        RequireDesign(running == command && uiActive, "Smart Fasteners was cancelled or did not open.");
        return new { path, command, running, title, uiActive, interactive = true, libraryStatus = load.ToString() };
    }

    public FastenerPlan PlanFasteners(FastenerRequest request)
    {
        var path = ModelPath(request.Path);
        return (FastenerPlan)InspectModel(path, Path.GetExtension(path), request.Configuration, false,
            (app, doc) => HoleScanner.Scan(app, doc, request));
    }

    public object AssembleFasteners(FastenerRequest request)
    {
        var plan = PlanFasteners(request);
        if (plan.Sets.Length == 0) return new { created = false, plan };
        var stock = new Dictionary<ToolboxPart, Instance>();
        var components = new List<Instance> { new("Base", plan.Path, plan.Configuration, Fixed: true) };
        var mates = new List<Mate>();
        var checks = new List<(Gap Gap, double Expected)>();
        var threads = new List<(string Bolt, string Nut)>();
        foreach (var set in plan.Sets)
        {
            string Insert(string suffix, ToolboxPart part, XYZ position)
            {
                if (!stock.TryGetValue(part, out var source))
                {
                    CreateToolboxPart(part, out source);
                    stock.Add(part, source);
                }
                string id = set.Id + suffix;
                components.Add(source with { Id = id, Position = position });
                return id;
            }
            static Endpoint Flat(string id, string feature, double x, double z, double y = 0) =>
                new(id, new(ReferenceKind.Face, At: new(x,y,z), Feature: feature, Surface: SurfaceKind.Planar));
            static Endpoint Cylinder(string id, string feature, XYZ? at = null) =>
                new(id, new(ReferenceKind.Face, At: at, Feature: feature, Surface: SurfaceKind.Cylindrical));

            void Attach(string id, Endpoint onBase, Endpoint onPart, Endpoint bore)
            {
                var seat = new Mate(id+"Seat", MateKind.Coincident, onBase, onPart,
                    Alignment: swMateAlign_e.swMateAlignANTI_ALIGNED);
                mates.Add(seat);
                checks.Add((new(seat.Name, onBase, onPart), 0));
                mates.Add(new(id+"Axis", MateKind.Concentric, new("Base", set.Walls[0]), bore, LockRotation:true));
            }

            var joint = set.Joint;
            const string wash = "Base-Extrude";
            double t = set.WasherMm;
            double radius = (Math.Min(set.HeadBearingMm, set.NominalMm*1.4) + set.WasherBoreMm) / 4;
            var washerHole = new XYZ(set.WasherBoreMm / 2, 0, -t/2);
            string? lower = null, nut = null;
            if (joint.Recess == null)
            {
                lower = Insert("Near", set.Washer!, set.EntryMm);
                Attach(lower, new("Base",set.Entry), Flat(lower, wash, radius, 0), Cylinder(lower, wash, washerHole));
            }
            if (set.Nut != null)
            {
                var upper = Insert("Far", set.Washer!, set.ExitMm);
                nut = Insert("Nut", set.Nut, set.ExitMm);
                Attach(upper, new("Base",set.Exit!), Flat(upper, wash, radius, -t), Cylinder(upper, wash, washerHole));
                Attach(nut, Flat(upper, wash, radius, 0), Flat(nut, "BaseNut", radius, -set.NutMm),
                    Cylinder(nut, "BaseNut", new(set.NutBoreMm/2, 0, -set.NutMm/2)));
            }
            var bolt = Insert("Bolt", set.Bolt, set.EntryMm);
            var shank = Cylinder(bolt, joint.Cone != null ? "Base" : "BaseBody");
            if (joint.Cone != null)
            {
                // Coincident cones already constrain the axis and axial location.
                // Index the remaining rotation with a plane whose normal is not parallel to this axis.
                var cone = new Endpoint(bolt,new(ReferenceKind.Face,Feature:"Base",Surface:SurfaceKind.Conical));
                mates.Add(new(bolt+"Seat",MateKind.Coincident,new("Base",joint.Cone),cone,
                    Alignment:swMateAlign_e.swMateAlignALIGNED));
                string plane = Math.Abs(set.ExitMm.X-set.EntryMm.X) < 0.8*set.GripMm ? "$right" : "$top";
                mates.Add(new(bolt+"Index",MateKind.Perpendicular,new("Base",new(ReferenceKind.Plane,Name:plane)),
                    new(bolt,new(ReferenceKind.Plane,Name:"$top"))));
                checks.Add((new(bolt+"Seat",new("Base",joint.Cone),cone),0));
            }
            else if (joint.Recess != null)
                Attach(bolt,new("Base",set.Entry),Flat(bolt,"BaseHead",set.HeadMm,
                    (joint.HeadDiameterMm+set.DiametersMm[0])/4),shank);
            else Attach(bolt,Flat(lower!,wash,radius,-t),Flat(bolt,"BaseHead",set.HeadMm,0,radius),shank);
            if (nut != null) threads.Add((bolt,nut));
            for (int i=0; i<set.Walls.Length; i++)
                checks.Add((new(set.Id+"Radial"+i, new("Base",set.Walls[i]), shank),
                    (set.DiametersMm[i] - set.NominalMm)/2));
        }

        var built = CreateDesignAssembly(new("SmartFasteners", components.ToArray(), mates.ToArray()));
        var names = ((DesignAssembly.Built)built.Details).Components;
        Endpoint Saved(Endpoint e) => e with { Component = names[e.Component] };
        var gaps = checks.Select(pair => new Gap(pair.Gap.Name, Saved(pair.Gap.A), Saved(pair.Gap.B))).ToArray();
        var folder = Path.GetDirectoryName(built.Artifact)!;
        var report = Path.Combine(folder, "fasteners.json");
        WriteDesignJson(report, new { plan, built, verified = false });
        HoleScanner.Measurement[] measurements = [];
        var reopened = InspectModel(built.Artifact, ".SLDASM", null, true, (_, doc) =>
        {
            measurements = HoleScanner.Measure(doc,plan,names);
            return DesignAssembly.Inspect(doc, gaps);
        });
        var inspection = JsonSerializer.SerializeToElement(reopened, McpServer.DesignJson);
        var errors = new List<string>();
        foreach (var m in measurements.Where(m => !m.Verified)) errors.Add("Installed head or tip outside limits at " + m.Id);
        var actual = inspection.GetProperty("components").EnumerateArray().ToDictionary(c => c.GetProperty("name").GetString()!);
        foreach (var part in components)
        {
            if (!actual.TryGetValue(names[part.Id], out var component) ||
                !part.Path.Equals(component.GetProperty("path").GetString(), StringComparison.OrdinalIgnoreCase) ||
                part.Configuration != component.GetProperty("configuration").GetString() ||
                component.GetProperty("suppressed").GetBoolean() ||
                (!part.Fixed && (component.GetProperty("toolboxPartType").GetString() != "swToolboxCopiedPart" ||
                                 component.GetProperty("constraint").GetString() != "swFullyConstrained")))
                errors.Add("Incorrect or unconstrained component " + part.Id);
        }
        var savedMates = inspection.GetProperty("mates").EnumerateArray().ToArray();
        if (savedMates.Length != mates.Count || savedMates.Any(m => m.GetProperty("error").GetInt32() != 0 ||
            m.GetProperty("warning").GetBoolean() || m.GetProperty("suppressed").GetBoolean() || m.GetProperty("references").GetInt32() != 2))
            errors.Add("Missing, suppressed or failed mates");
        var measured = inspection.GetProperty("minimumGapsMm");
        foreach (var (gap, expected) in checks)
            if (Math.Abs(measured.GetProperty(gap.Name).GetDouble() - expected) > 0.0001)
                errors.Add($"Gap mismatch at {gap.Name}, expected {expected} mm");
        int threadOverlaps = 0;
        foreach (var hit in inspection.GetProperty("interferences").EnumerateArray())
        {
            var pair = hit.GetProperty("components").EnumerateArray().Select(c => c.GetString()).ToHashSet();
            if (threads.Any(t => pair.SetEquals([names[t.Bolt], names[t.Nut]]))) threadOverlaps++;
            else if (plan.Sets.Any(s => s.Joint.Tap is { } tap &&
                pair.SetEquals([names[s.Id+"Bolt"],names["Base"]+"/"+tap.Member]) &&
                hit.GetProperty("volumeMm3").GetDouble() <= Math.PI/4 *
                    (s.NominalMm*s.NominalMm - tap.DrillMm*tap.DrillMm) * s.Joint.PenetrationMm + 0.001))
                threadOverlaps++;
            else errors.Add("Other interference: " + string.Join(", ",pair));
        }
        var summary = new
        {
            created = true, verified = errors.Count == 0, errors, report, built.Artifact, built.Recipe, built.SaveWarnings,
            sets = plan.Sets.Length, addedComponents = components.Count-1, uniqueParts = stock.Count,
            mates = savedMates.Length, threadOverlaps, minimumGapsMm = measured, measurements, plan
        };
        WriteDesignJson(report, new { summary, built, inspection });
        return summary;
    }
}
