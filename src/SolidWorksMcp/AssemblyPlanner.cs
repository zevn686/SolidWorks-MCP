using System.Text.RegularExpressions;
using static SolidWorksMcp.SolidWorksSession;

namespace SolidWorksMcp;

// Pure planning: the preview and the native builder always use the same decisions.
internal static class AssemblyPlanner
{
    internal sealed record Bond(string Name, string Parent, string Child);
    internal sealed record Decision(string Id, PartRole Role, string? On, bool Moving);
    internal sealed record Plan(AssemblyMode Mode, Instance[] Components, Mate[] Mates, Bond[] Bonds, Decision[] Decisions);
    private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;
    private static string Label(Instance c) => c.Id + " " + Path.GetFileNameWithoutExtension(c.Path);
    private static PartRole Identify(Instance c)
    {
        if (c.Mount is { Role: not PartRole.Auto } m) return m.Role;
        if (c.Fixed) return PartRole.Base;
        string label = Label(c).ToLowerInvariant();
        bool Has(params string[] terms) => terms.Any(label.Contains);
        if (Has("箱座","底座","机架","床身","支座","base","frame")) return PartRole.Base;
        if (Has("轴承座","箱体","housing")) return PartRole.Housing;
        if (Has("螺栓","螺钉","螺母","垫圈","螺塞","bolt","washer","nut","fastener")) return PartRole.Fastener;
        if (Has("端盖","箱盖","闷盖","透盖","盖板","孔盖","cover")) return PartRole.Cover;
        if (Has("内圈","inner ring","inner race")) return PartRole.BearingInner;
        if (Has("外圈","outer ring","outer race")) return PartRole.BearingOuter;
        if (Has("联轴器","coupling")) return PartRole.Coupling;
        if (Has("隔套","轴套","spacer")) return PartRole.Spacer;
        if (Has("平键","a键","b键","c键","parallel key")) return PartRole.Key;
        if (Has("齿条","rack")) return PartRole.Rack;
        if (Has("丝杠","丝杆","lead screw","leadscrew")) return PartRole.Screw;
        if (Has("滑块","滑台","slider")) return PartRole.Slider;
        if (Has("输入轴","输出轴","中间轴","传动轴","主轴","转轴","阶梯轴","shaft")) return PartRole.Shaft;
        if (Has("齿轮","小齿","大齿","gear","pinion")) return PartRole.Gear;
        throw new InvalidOperationException($"Unclear function for {c.Id}. Specify mount.role and mount.on.");
    }

    private static int Teeth(Instance c)
    {
        if (c.Mount?.Teeth is int n && n > 0) return n;
        var match = Regex.Match(Label(c), @"[zZ]\s*(\d+)|(\d+)\s*齿(?!轮)");
        if (c.Mount?.Teeth == null && int.TryParse(match.Groups[1].Value + match.Groups[2].Value, out n) && n > 0) return n;
        throw new InvalidOperationException("Specify positive teeth for " + c.Id);
    }

    internal static Plan Resolve(AssemblyRequest r)
    {
        RequireDesign(r.Components.Length > 0, "Supply assembly components.");
        var byId = new Dictionary<string, Instance>(Ids);
        foreach (var c in r.Components)
        {
            RequireDesign(!string.IsNullOrWhiteSpace(c.Id) && byId.TryAdd(c.Id,c), "Duplicate or blank component id: " + c.Id);
            if (c.Rotation != null) CheckRotation(c.Rotation, c.Id);
            RequireDesign(c.ColorRgb == null || c.ColorRgb.Length == 3 && c.ColorRgb.All(v => v is >= 0 and <= 1),
                "Expected RGB values in [0,1]: " + c.Id);
        }
        bool mounted = r.Components.Any(c => c.Mount != null);
        var mode = r.Mode == AssemblyMode.Auto
            ? (mounted || r.Mates == null ? AssemblyMode.Functional : AssemblyMode.Manual) : r.Mode;
        if (mode == AssemblyMode.Manual)
        {
            RequireDesign(!mounted, "Manual mode cannot ignore functional mounts.");
            return new(mode, r.Components, r.Mates ?? [], [], []);
        }
        if (mode == AssemblyMode.Static)
            return new(mode, r.Components.Select(c => c with { Fixed = true }).ToArray(), [], [], []);

        var roles = r.Components.ToDictionary(c => c.Id, Identify, Ids);
        var bases = roles.Where(p => p.Value == PartRole.Base).Select(p => p.Key).ToArray();
        if (bases.Length == 0 && roles.Values.Count(v => v == PartRole.Housing) == 1)
        {
            bases = [roles.Single(p => p.Value == PartRole.Housing).Key];
            roles[bases[0]] = PartRole.Base;
        }
        RequireDesign(bases.Length == 1, "Functional assembly needs one base. Specify mount.role=Base on the ground component.");
        var parents = new Dictionary<string,string>(Ids);
        foreach (var c in r.Components)
        {
            var role = roles[c.Id];
            var m = c.Mount ?? new();
            if (role == PartRole.Base)
            {
                RequireDesign(m.On == null && m.Axis == null && m.Seat == null && m.MeshWith == null, "Base cannot have a mounting joint: "+c.Id);
                continue;
            }
            RequireDesign(!c.Fixed, "Only the base can be fixed in functional mode: " + c.Id);
            bool rotatingAccessory = role is PartRole.Gear or PartRole.Key or PartRole.Coupling or PartRole.BearingInner or PartRole.Spacer;
            var possible = roles.Where(p => p.Value is PartRole.Shaft or PartRole.Revolute).Select(p => p.Key).ToArray();
            var parent = m.On ?? (rotatingAccessory ? (possible.Length == 1 ? possible[0] : null) : bases[0]);
            RequireDesign(parent != null && byId.ContainsKey(parent) && !Ids.Equals(c.Id,parent),
                "Specify an unambiguous, different mount.on for " + c.Id);
            parents[c.Id] = byId[parent!].Id;
        }
        var decisions = new List<Decision>();
        var bonds = new List<Bond>();
        var mates = new List<Mate>();
        var drives = new List<Mate>();
        var meshed = new HashSet<(string,string)>();
        foreach (var c in r.Components)
        {
            var id = c.Id;
            var role = roles[id];
            bool moving = false;
            var visited = new HashSet<string>(Ids);
            for (string node = id; parents.TryGetValue(node, out var up); node = up)
            {
                RequireDesign(visited.Add(node), "Cycle in mount.on at " + node);
                moving |= roles[node] is PartRole.Shaft or PartRole.Revolute or PartRole.Slider or PartRole.Rack or PartRole.Screw;
            }
            decisions.Add(new(id,role,parents.GetValueOrDefault(id),moving));
            if (role == PartRole.Base) continue;
            var m = c.Mount ?? new();
            var parent = parents[id];
            var rotating = role is PartRole.Shaft or PartRole.Revolute;
            var sliding = role is PartRole.Slider or PartRole.Rack;
            bool screw = role == PartRole.Screw;
            bool gear = role == PartRole.Gear;
            RequireDesign(!gear || moving, "Gear needs a rotating support: " + id);
            RequireDesign((m.MeshWith == null || gear || role == PartRole.Rack) && (m.Teeth == null || gear)
                && (m.PitchDiameterMm == null && m.RackLine == null || role == PartRole.Rack)
                && (m.LeadMm == null || screw) && (!m.Reverse || m.MeshWith != null || screw),
                "Unexpected transmission parameters on " + id);
            RequireDesign((m.OffsetMm == null || m.Seat != null) && (!m.Flip || m.OffsetMm != null)
                && (m.Clocking == null || m.Axis != null && !screw) && (m.MeshAxis == null || gear),
                "Offset requires a seat and flip requires an offset: " + id);
            if (m.Axis == null)
            {
                RequireDesign(!rotating && !sliding && !gear && !screw && m.Seat == null,
                    "Supply mount.axis with parent and child references: " + id);
                bonds.Add(new("随动-" + id, parent, id));
                continue;
            }
            Endpoint a = new(parent,m.Axis.Parent), b = new(id,m.Axis.Child);
            if (screw)
            {
                RequireDesign(m.Seat == null && m.LeadMm > 0, "Screw needs a positive leadMm and no seat: " + id);
                mates.Add(new("螺旋-"+id,MateKind.Screw,a,b,LeadMm:m.LeadMm,Reverse:m.Reverse));
                continue;
            }
            mates.Add(new("同心-"+id,MateKind.Concentric,a,b,LockRotation:!rotating && m.Clocking == null));
            if (m.Clocking is {} clock)
            {
                RequireDesign(!rotating,"Clocking would block rotation: "+id);
                mates.Add(new("角向-"+id,MateKind.Parallel,new(parent,clock.Parent),new(id,clock.Child)));
            }
            if (sliding)
                RequireDesign(m.Seat == null, "Axial seat would block translation: "+id);
            else
            {
                var seat = m.Seat ?? throw new InvalidOperationException("Supply an axial mount.seat for " + id);
                mates.Add(new("轴向-"+id,m.OffsetMm == null ? MateKind.Coincident : MateKind.Distance,
                    new(parent,seat.Parent),new(id,seat.Child),m.OffsetMm,Flip:m.Flip));
            }
            if (role == PartRole.Rack) RequireDesign(m.MeshWith != null,"Rack needs meshWith: "+id);
            if (m.MeshWith is not string peer) continue;
            RequireDesign(roles.GetValueOrDefault(peer) == PartRole.Gear && !Ids.Equals(peer,id), "Expected a different gear for meshWith: "+id);
            var other = byId[peer];
            var axis = other.Mount?.MeshAxis ?? other.Mount?.Axis?.Child ?? throw new InvalidOperationException("Missing gear axis for "+peer);
            var key = Ids.Compare(id,other.Id)<0 ? (id,other.Id) : (other.Id,id);
            RequireDesign(meshed.Add(key),"Specify each gear pair only once: "+id);
            if (gear)
            {
                RequireDesign(!Ids.Equals(parent,parents[peer]), "Gears on one shaft cannot mesh: "+id);
                drives.Add(new("齿轮-"+id+"-"+peer,MateKind.Gear,new(id,m.MeshAxis ?? b.Reference),new(other.Id,axis),
                    TeethA:Teeth(c),TeethB:Teeth(other),Reverse:m.Reverse));
            }
            else
            {
                RequireDesign(m.RackLine != null && m.PitchDiameterMm > 0,"Rack requires rackLine and pitchDiameterMm: "+id);
                drives.Add(new("齿条-"+id+"-"+peer,MateKind.RackPinion,new(id,m.RackLine!),new(other.Id,axis),
                    PitchDiameterMm:m.PitchDiameterMm,Reverse:m.Reverse));
            }
        }
        mates.AddRange(r.Mates ?? []);
        mates.AddRange(drives);
        return new(mode, r.Components.Select(c => c with { Fixed = roles[c.Id] == PartRole.Base }).ToArray(),
            mates.ToArray(),bonds.ToArray(),decisions.ToArray());
    }

    private static void CheckRotation(double[] v, string id)
    {
        double Dot(int i, int j) => v[i]*v[j]+v[i+1]*v[j+1]+v[i+2]*v[j+2];
        RequireDesign(v.Length == 9 && new[]{0,3,6}.All(i => Math.Abs(Dot(i,i)-1)<1e-7) &&
            Math.Abs(Dot(0,3))+Math.Abs(Dot(0,6))+Math.Abs(Dot(3,6))<1e-7 &&
            v[0]*(v[4]*v[8]-v[5]*v[7])-v[1]*(v[3]*v[8]-v[5]*v[6])+v[2]*(v[3]*v[7]-v[4]*v[6])>0,
            "Expected an orthonormal, right-handed 3x3 rotation: " + id);
    }
}
