using System.ComponentModel;
using System.Text.Json.Serialization;
using SolidWorks.Interop.swconst;

namespace SolidWorksMcp;

// Lengths and coordinates in mm, angles in degrees. IDs refer to this request only.
internal sealed record XY(double X, double Y);
internal sealed record XYZ(double X, double Y, double Z);
internal enum SourceKind { Drawing, Derived, Pending, Toolbox }
internal enum Unit { Mm, Degree }
internal sealed record DrawingDimension(string Parameter, SourceKind Source, string Basis, double? Value = null,
    Unit Unit = Unit.Mm, bool FitCritical = false, bool Confirmed = false);
internal sealed record DimensionPlan(string Name, DrawingDimension[] Dimensions);
internal sealed record PartRequest(string Name, PartStep[] Steps, DrawingDimension[]? Dimensions = null,
    PartVariant[]? Configurations = null, Dictionary<string, string>? Properties = null);
internal sealed record PartVariant(string Name, DrawingDimension[] Dimensions);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(Profile), "sketch")]
[JsonDerivedType(typeof(Extrude), "extrude")]
[JsonDerivedType(typeof(Revolve), "revolve")]
[JsonDerivedType(typeof(SurfaceLoft), "loftSurface")]
[JsonDerivedType(typeof(SurfaceThicken), "thickenSurface")]
[JsonDerivedType(typeof(WizardHole), "wizardHole")]
[JsonDerivedType(typeof(EdgeRound), "fillet")]
[JsonDerivedType(typeof(EdgeBevel), "chamfer")]
[JsonDerivedType(typeof(LinearCopies), "linearPattern")]
[JsonDerivedType(typeof(RadialCopies), "circularPattern")]
[JsonDerivedType(typeof(Mirror), "mirror")]
[JsonDerivedType(typeof(NameEntity), "nameEntity")]
[JsonDerivedType(typeof(OffsetPlane), "offsetPlane")]
[JsonDerivedType(typeof(ReferenceAxis), "referenceAxis")]
internal abstract record PartStep(string Name);
internal enum ReferenceKind { Plane, Axis, Face, Edge, Vertex }
internal enum SurfaceKind { Planar, Cylindrical, Conical, BSpline, Offset }
[Description("Plane/axis use a feature name; $front, $top and $right refer to template planes. Face/edge/vertex use a native entity name. On a part, at alone picks geometry in model mm. For a face selected by its owning feature, set feature and optionally surface and a point on that face in part mm; ambiguous matches fail.")]
internal sealed record Reference(ReferenceKind Kind, string? Name = null, XYZ? At = null,
    string? Feature = null, SurfaceKind? Surface = null,
    [property: Description("Optional nested component Name2 relative to the selected subassembly.")] string? Member = null);
internal sealed record Profile(string Name, Reference Support, Curve[] Curves, Relation[]? Relations = null,
    SketchDimension[]? Dimensions = null) : PartStep(Name);
internal enum CurveKind { Line, Centerline, Circle, Arc }
[Description("Line/centerline: start and end. Circle: start is center, supply radiusMm. Arc: supply start, end and center, default counterclockwise. IDs expose .start, .end or .center as appropriate.")]
internal sealed record Curve(string Id, CurveKind Kind, XY Start, XY? End = null, XY? Center = null,
    double? RadiusMm = null, bool Clockwise = false);
internal sealed record Relation(swConstraintType_e Type, string[] Entities);
internal enum DimensionKind { Horizontal, Vertical, Diameter, Radius, Smart }
internal sealed record SketchDimension(string Name, DimensionKind Kind, string[] Entities, XY Label);
internal sealed record Extrude(string Name, string Sketch, double DepthMm, bool Cut = false, bool Reverse = false,
    bool ThroughAll = false) : PartStep(Name);
internal sealed record Revolve(string Name, string Sketch, double AngleDeg = 360, bool Cut = false,
    bool Reverse = false, Reference? Axis = null) : PartStep(Name);
[Description("Ordered section sketch names. Open and closed section contours are supported. Normal end conditions are optional.")]
internal sealed record SurfaceLoft(string Name, string[] Sections, bool StartNormal = false,
    bool EndNormal = false) : PartStep(Name);
[Description("Thicken one named sheet body feature. Side is the SOLIDWORKS normal side, not a world direction.")]
internal sealed record SurfaceThicken(string Name, string Surface, double ThicknessMm,
    swThickenThicknessType_e Side = swThickenThicknessType_e.swThickenSideOne, bool Merge = true) : PartStep(Name);
internal sealed record WizardHole(string Name, XYZ At, swWzdGeneralHoleTypes_e Type, swWzdHoleStandards_e Standard,
    [property: Description("SOLIDWORKS swWzdHoleStandardFastenerTypes_e symbolic name.")] string Fastener, string Size,
    double? DepthMm = null, double? DiameterMm = null, double? RecessDiameterMm = null, double? RecessDepthMm = null,
    double? CountersinkAngleDeg = null, string ThreadClass = "",
    [property: Description("GB blind tap usable thread depth. Specify the tap drill diameter and depth separately.")] double? ThreadDepthMm = null,
    double DrillAngleDeg = 118) : PartStep(Name);
internal sealed record EdgeRound(string Name, Reference[] Edges, double RadiusMm) : PartStep(Name);
internal sealed record EdgeBevel(string Name, Reference[] Edges, double WidthMm, double AngleDeg = 45) : PartStep(Name);
internal sealed record LinearCopies(string Name, string Seed, Reference Direction, int Count, double SpacingMm,
    bool Reverse = false) : PartStep(Name);
internal sealed record RadialCopies(string Name, string Seed, Reference Axis, int Count, double TotalAngleDeg = 360,
    bool Reverse = false) : PartStep(Name);
internal sealed record Mirror(string Name, string Seed, Reference Plane) : PartStep(Name);
internal sealed record NameEntity(string Name, Reference Target) : PartStep(Name);
internal sealed record OffsetPlane(string Name, Reference From, double OffsetMm) : PartStep(Name);
internal sealed record ReferenceAxis(string Name, Reference[] From) : PartStep(Name);

internal enum AssemblyMode { Auto, Functional, Manual, Static }
internal sealed record AssemblyRequest(string Name, Instance[] Components, Mate[]? Mates = null, ExplodeMove[]? Explode = null,
    AssemblyVariant[]? Configurations = null, Dictionary<string, string>? Properties = null,
    [property: Description("Auto uses functional mounts unless an explicit mate list without mounts was supplied. Functional requires roles or recognizable names. Manual preserves explicit fixed flags and mates. Static freezes the layout.")]
    AssemblyMode Mode = AssemblyMode.Auto, AssemblyDisplay? Display = null);
internal sealed record AssemblyDisplay(string Name, string[] Hide);
internal sealed record AssemblyVariant(string Name, Dictionary<string, string> ComponentConfigurations);
internal sealed record Instance(string Id, string Path, string? Configuration = null, XYZ? Position = null, bool Fixed = false,
    Mount? Mount = null,
    [property: Description("Optional 9 values from a SOLIDWORKS transform. With mounts, position is the component origin in assembly mm.")]
    double[]? Rotation = null, double[]? ColorRgb = null);
internal enum PartRole { Auto, Base, Housing, Cover, Fastener, BearingOuter, BearingInner, Shaft, Gear, Key,
    Coupling, Spacer, Rigid, Revolute, Slider, Rack, Screw }
internal sealed record MountPair(Reference Parent, Reference Child);
[Description("Functional mount. On names the supporting component id. Axis = two cylinder/axis references, seat = two axial planes. Shafts rotate, sliders translate, gears rotate with shafts. Specify the mesh once on one gear; teeth may be inferred from Z24 etc. Rack uses pitch diameter, screw uses lead (mm/revolution).")]
internal sealed record Mount(PartRole Role = PartRole.Auto, string? On = null, MountPair? Axis = null,
    MountPair? Seat = null, double? OffsetMm = null, bool Flip = false, int? Teeth = null, string? MeshWith = null,
    bool Reverse = false, double? PitchDiameterMm = null, double? LeadMm = null, Reference? RackLine = null,
    MountPair? Clocking = null, Reference? MeshAxis = null);
internal sealed record Endpoint(string Component, Reference Reference);
internal enum MateKind { Coincident, Concentric, Parallel, Perpendicular, Distance, Angle, LimitDistance, LimitAngle, Gear, RackPinion, Screw }
internal sealed record Mate(string Name, MateKind Type, Endpoint A, Endpoint B, double? Value = null, double? Min = null,
    double? Max = null, bool Flip = false, bool LockRotation = false, swMateAlign_e Alignment = swMateAlign_e.swMateAlignCLOSEST,
    double? TeethA = null, double? TeethB = null, bool Reverse = false, double? PitchDiameterMm = null, double? LeadMm = null);
internal sealed record ExplodeMove(string[] Components, swExplodeDirectionIndex_e Direction, double DistanceMm, bool Reverse = false);
internal sealed record AssemblyInspection(string Path, string? Configuration = null, Gap[]? Gaps = null,
    Motion[]? Motions = null, bool InspectExploded = false, bool IncludePoses = false);
[Description("Probe motion in assembly coordinates on a privately opened assembly. Specify one translation vector in mm or a rotation angle, axis vector and axis point in mm. Reports solved displacement and rotation.")]
internal sealed record Motion(string Component, XYZ? Translation = null, double? AngleDeg = null, XYZ? Axis = null, XYZ? Pivot = null,
    MotionTarget[]? Track = null, int Steps = 1, bool CheckInterference = false,
    AngleDrive? Drive = null);
[Description("Use a temporary native angle mate between ground and driver planes on a read-only assembly. Specify the actual initial angle and reverse if increasing it rotates about the negative axis. For parallel Z shafts at identity, use $right on the base and $top on the shaft, initialDeg 90.")]
internal sealed record AngleDrive(Endpoint Ground, Reference DriverPlane, double InitialDeg = 90, bool Reverse = false);
[Description("Measure a follower by Name2 after every step. Angles are signed about the assembly axis (default driver axis), and travel is component-origin displacement in assembly mm. Optional expectations are totals for all steps.")]
internal sealed record MotionTarget(string Component, XYZ? Axis = null, double? ExpectedDeg = null, XYZ? ExpectedMm = null);
internal sealed record Gap(string Name, Endpoint A, Endpoint B);
internal sealed record PartInspection(string Path, string? Configuration = null, string[]? Parameters = null,
    Reference[]? Cylinders = null, PartGap[]? Gaps = null, string[]? Features = null);
internal sealed record PartGap(string Name, Reference A, Reference B);

internal enum DrawingPaper { A4Portrait, A4Landscape, A3Landscape }
internal sealed record DrawingTitle(string Title, string Number, string Revision, string DocumentType);
internal sealed record DrawingRequest(string Name, string Model, DrawingStep[] Steps, bool Pdf = false,
    DrawingPaper Paper = DrawingPaper.A4Portrait, DrawingTitle? Title = null, bool Preview = false);
[JsonPolymorphic(TypeDiscriminatorPropertyName = "op")]
[JsonDerivedType(typeof(ModelView), "view")]
[JsonDerivedType(typeof(Section), "section")]
[JsonDerivedType(typeof(Detail), "detail")]
[JsonDerivedType(typeof(HoleNote), "holeCallout")]
[JsonDerivedType(typeof(CenterLine), "centerline")]
[JsonDerivedType(typeof(CenterMark), "centerMark")]
[JsonDerivedType(typeof(LinkedDimension), "dimension")]
[JsonDerivedType(typeof(PartsList), "bom")]
[JsonDerivedType(typeof(Balloons), "balloons")]
[JsonDerivedType(typeof(SheetNote), "note")]
internal abstract record DrawingStep;
internal sealed record ModelView(string Name, swStandardViews_e Orientation, XY Position, double Scale = 1,
    string? Configuration = null, bool Exploded = false) : DrawingStep;
[Description("Start/end use parent view sketch coordinates in mm. Position uses sheet coordinates in mm.")]
internal sealed record Section(string Name, string Parent, string Label, XY Start, XY End, XY Position,
    bool Aligned = true, bool Reverse = false) : DrawingStep;
[Description("Center and radius use parent view sketch coordinates in mm. Position uses sheet coordinates; scale is absolute.")]
internal sealed record Detail(string Name, string Parent, string Label, XY Center, double RadiusMm, XY Position, double Scale) : DrawingStep;
[Description("Select by native edge name, a point on a visible edge in sheet mm, or a point in source part mm. For a name or ModelAt in an assembly, supply the full instance Name2.")]
internal sealed record DrawingEdge(string? Name = null, string? Component = null, XY? At = null, XYZ? ModelAt = null);
internal sealed record HoleNote(string View, DrawingEdge Edge, XY Position) : DrawingStep;
internal sealed record CenterLine(string View, DrawingEdge[] Edges) : DrawingStep;
internal sealed record CenterMark(string View, DrawingEdge Edge) : DrawingStep;
internal sealed record LinearTolerance(double LowerMm, double UpperMm);
internal sealed record LinkedDimension(string View, DimensionKind Kind, DrawingEdge[] Edges, XY Position,
    double? ExpectedMm = null, string? Prefix = null, string? Suffix = null, LinearTolerance? Tolerance = null) : DrawingStep;
internal sealed record PartsList(string View, XY Position, swBomType_e Type = swBomType_e.swBomType_PartsOnly,
    [property: Description("Optional linked custom property instead of filenames in the part-number column. Use PartNo for sized Toolbox copies.")]
    string? PartNumberProperty = null) : DrawingStep;
internal sealed record Balloons(string View, string BomView, swBalloonLayoutType_e? Layout = null) : DrawingStep;
internal sealed record SheetNote(string Text, XY Position, double HeightMm = 3.5, bool Bold = false) : DrawingStep;
internal sealed record DrawingInspection(string Path, DrawingConfigurationProbe[]? Probes = null);
internal sealed record DrawingConfigurationProbe(string View, string Configuration);
internal sealed record PackDesignRequest(string Name, string Assembly, string[] Drawings, string[]? Pdfs = null);
internal sealed record ActiveDrawingCheckpoint(string Name, string Drawing, string Resume);
