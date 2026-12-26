using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Schema;
using System.Text.Json.Serialization;

namespace SolidWorksMcp;

internal static class DesignFormat
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        TypeInfoResolver = new System.Text.Json.Serialization.Metadata.DefaultJsonTypeInfoResolver(),
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowOutOfOrderMetadataProperties = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(null, false) }
    };
}

internal sealed partial class McpServer
{
    internal static JsonSerializerOptions DesignJson => DesignFormat.Json;
    private sealed record DesignTool(object Descriptor, Func<SolidWorksSession, JsonElement, object> Execute);
    private static DesignTool Design<T>(string name, string description, bool readOnly, Func<SolidWorksSession, T, object> run)
    {
        var schema = DesignJson.GetJsonSchemaAsNode(typeof(T), new JsonSchemaExporterOptions
        {
            TreatNullObliviousAsNonNullable = true,
            TransformSchemaNode = (context, node) =>
            {
                var metadata = context.PropertyInfo?.AttributeProvider ?? context.TypeInfo.Type;
                if (node is JsonObject obj && metadata.GetCustomAttributes(typeof(DescriptionAttribute), true)
                    .OfType<DescriptionAttribute>().FirstOrDefault() is { } description)
                    obj["description"] = description.Description;
                return node;
            }
        });
        return new(DescribeTool(name, description, readOnly, schema), (session, args) =>
        {
            if (args.ValueKind != JsonValueKind.Object) throw new JsonException("Expected a JSON object.");
            CheckArrays(args);
            var request = args.Deserialize<T>(DesignJson) ?? throw new JsonException("Missing request.");
            return run(session, request);
        });
    }

    private static void CheckArrays(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Null) throw new JsonException("Unexpected null array item.");
                CheckArrays(item);
            }
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var field in value.EnumerateObject()) CheckArrays(field.Value);
    }

    private static Dictionary<string, DesignTool> BuildDesignTools() => new()
    {
        ["sw_open_smart_fasteners"] = Design<NativeFastenerPanel>("sw_open_smart_fasteners", "For interactive editing only. Load the installed Toolbox Library for this session and open native Smart Fasteners on the specified already-active workspace assembly. SOLIDWORKS may wait for a confirmation dialog. Does not confirm or save. Use sw_smart_fasteners for unattended assembly.", false, (s, r) => s.OpenFastenerPanel(r)),
        ["sw_plan_fasteners"] = Design<FastenerRequest>("sw_plan_fasteners", "Preview GB Toolbox selections for clearance holes, counterbores, 90 degree countersinks and aligned GB Hole Wizard taps. Read joint depth, engagement, head inset, nut and washer choices and review skipped bores. No model writes.", true, (s, r) => s.PlanFasteners(r)),
        ["sw_smart_fasteners"] = Design<FastenerRequest>("sw_smart_fasteners", "Build GB fasteners from the same inputs as sw_plan_fasteners. Creates a new native assembly with mates, reopens and measures head and tip locations, gaps and interferences. Review verified, errors and plan.skipped. Does not operate the interactive Smart Fasteners panel.", false, (s, r) => s.AssembleFasteners(r)),
        ["sw_toolbox_search"] = Design<ToolboxSearch>("sw_toolbox_search", "Search installed SOLIDWORKS Toolbox by standard (default GB), standard number, English title or itemId. Set sizingOnly for supported sizing families. One match lists saved configurations and sizes. Supply size to list valid lengths and product grades.", true, (s, r) => s.SearchToolbox(r)),
        ["sw_toolbox_part"] = Design<ToolboxPart>("sw_toolbox_part", "Create and verify an isolated native Toolbox part copy. Use exact itemId from sw_toolbox_search with size and, when required, lengthMm and product grade. Alternatively specify only an existing named configuration. Pass returned artifact and configuration to sw_build_assembly.", false, (s, r) => s.CreateToolboxPart(r)),
        ["sw_dimension_plan"] = Design<DimensionPlan>("sw_dimension_plan", "Record drawing dimensions, evidence, model parameter (Name@Feature), units and unresolved fit-critical values. Returns a JSON file and outstanding questions.", false, (s, r) => s.RecordDimensions(r)),
        ["sw_build_part"] = Design<PartRequest>("sw_build_part", "Build an editable native surface or solid part from ordered features, including loft surfaces and thicken. Model/sketch coordinates and lengths in mm, angles in degrees. Writes a fresh workspace case.", false, (s, r) => s.CreateDesignPart(r)),
        ["sw_plan_assembly"] = Design<AssemblyRequest>("sw_plan_assembly", "Preview functional mount roles, rigid links, generated mates and expected movement without opening SOLIDWORKS. Omit mates to infer roles from component names; specify mount.on, axis and seat, plus meshWith on one gear. Geometry is checked at build time.", true, (_, r) => JsonSerializer.SerializeToElement(AssemblyPlanner.Resolve(r),DesignJson)),
        ["sw_build_assembly"] = Design<AssemblyRequest>("sw_build_assembly", "Build an assembly. Prefer mode Functional: one Base, mount.on parent id, mount.axis and seat pairs for shafts and gears, meshWith on one gear. Roles and Z tooth counts can be inferred. Rigid attachments retain relative poses. Gear teethA/B, RackPinion pitchDiameterMm, Screw leadMm. Use sw_plan_assembly to preview; inspect movement after saving. Manual preserves explicit mates; Static fixes all.", false, (s, r) => s.CreateDesignAssembly(r)),
        ["sw_inspect_part"] = Design<PartInspection>("sw_inspect_part", "Read saved part dimensions, body counts, bounds, cylinder diameters, feature status and distances from a workspace part configuration.", true, (s, r) => s.InspectDesignPart(r)),
        ["sw_inspect_assembly"] = Design<AssemblyInspection>("sw_inspect_assembly", "Inspect saved assembly constraints, interference, gaps and optional includePoses. Private read-only motions use Name2, mm, degrees and assembly coordinates. Use track for signed follower motion, steps to keep each turn below 180 degrees, checkInterference for sampled collisions.", true, (s, r) => s.InspectDesignAssembly(r)),
        ["sw_build_drawing"] = Design<DrawingRequest>("sw_build_drawing", "Create a native GB first-angle drawing (default A4Portrait 210x297, A3Landscape 420x297, A4Landscape requires a matching custom GB format) of a workspace part or assembly, with linked views, annotations, BOM and balloons. Positions are sheet mm unless noted. Steps refer to earlier views by name.", false, (s, r) => s.CreateDesignDrawing(r)),
        ["sw_inspect_drawing"] = Design<DrawingInspection>("sw_inspect_drawing", "Read drawing views, linked dimensions, BOM rows and item balloons. Optional private probes switch view configurations, measure dimensions and restore the starting configuration.", true, (s, r) => s.InspectDesignDrawing(r)),
        ["sw_pack_design"] = Design<PackDesignRequest>("sw_pack_design", "Copy a workspace assembly, drawings and their native model dependencies into a fresh case, relink the copies and create a portable ZIP. Optional PDFs are copied as files.", false, (s, r) => s.PackDesign(r)),
        ["sw_checkpoint_drawing"] = Design<ActiveDrawingCheckpoint>("sw_checkpoint_drawing", "Save a new copy of the explicitly identified active workspace drawing, then activate an already-open saved workspace model. Neither original document is closed or overwritten.", false, (s, r) => s.CheckpointDrawing(r))
    };
}
