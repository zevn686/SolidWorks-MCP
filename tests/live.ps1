param([switch]$Preview,[switch]$AlsoA3)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\scripts\client.ps1"
function Assert-Condition($Value,[string]$Label) {
    if (!$Value) {throw "FAILED $Label"}
    Write-Host "[OK] $Label"
}
$cfg = (Get-Content -LiteralPath "$PSScriptRoot\..\.local\mcp.json" -Raw -Encoding UTF8 | ConvertFrom-Json).mcpServers.solidworks
$testDir = Join-Path $PSScriptRoot ("..\.local\tests\GB-" + [Guid]::NewGuid().ToString('N').Substring(0,8))
$dir = [IO.Directory]::CreateDirectory($testDir).FullName
$cfg.args[1] = $dir
$p = Open-McpProcess $cfg.command $cfg.args
try {
    Initialize-McpClient $p
    $status = Invoke-SwTool $p sw_status @{}
    Assert-Condition ($status.matchesTargetVersion -and !$status.hasActiveDocument) 'Matching version / empty active session'
    if ($status.toolboxGB) {
        $library = Invoke-SwTool $p sw_toolbox_search @{standard='GB';sizingOnly=$true;limit=1}
        Assert-Condition ($library.total -gt 0) 'Read-only GB catalog'
    }
    $bushing = Invoke-SwTool $p sw_build_part (Read-Recipe bushing)
    $shaft = Invoke-SwTool $p sw_build_part (Read-Recipe shaft)
    $part = Invoke-SwTool $p sw_inspect_part @{path=$bushing.artifact;parameters=@('OD@Ring','ID@Ring');features=@('Ring','Sleeve')}
    Assert-Condition ($part.solidCount -eq 1 -and [Math]::Abs($part.maxMm.z-18) -lt 0.001 -and
        [Math]::Abs($part.dimensions[0].value-40) -lt 0.001 -and [Math]::Abs($part.dimensions[1].value-16) -lt 0.001) 'Bushing OD 40 / ID 16 / L 18 mm'
    $rotor = Invoke-SwTool $p sw_inspect_part @{path=$shaft.artifact;parameters=@('Diameter@Disk')}
    Assert-Condition ($rotor.solidCount -eq 1 -and [Math]::Abs($rotor.dimensions[0].value-15.8) -lt 0.001) 'Shaft diameter 15.8 mm'
    $assembly = Read-Recipe assembly
    $assembly.components[0].path = $bushing.artifact
    $assembly.components[1].path = $shaft.artifact
    $plan = Invoke-SwTool $p sw_plan_assembly $assembly
    Assert-Condition ($plan.mode -eq 'Functional' -and $plan.mates.Count -eq 2) 'Concentric and axial mate plan'
    $built = Invoke-SwTool $p sw_build_assembly $assembly
    $base = $built.details.components.Base
    $moving = $built.details.components.Rotor
    $motion = @{
        component=$moving;angleDeg=30;axis=@{x=0;y=0;z=1};pivot=@{x=0;y=0;z=0}
        steps=2;checkInterference=$true
        drive=@{ground=@{component=$base;reference=@{kind='Plane';name='$right'}};driverPlane=@{kind='Plane';name='$top'}}
        track=@(@{component=$base;expectedDeg=0;expectedMm=@{x=0;y=0;z=0}},@{component=$moving;expectedDeg=30})
    }
    $check = Invoke-SwTool $p sw_inspect_assembly @{path=$built.artifact;motions=@($motion)}
    $check | ConvertTo-Json -Depth 25 | Set-Content -LiteralPath (Join-Path $dir 'inspection.json') -Encoding UTF8
    Assert-Condition ($check.assembly.components.Count -eq 2 -and @($check.assembly.components | Where-Object fixedComponent).Count -eq 1 -and
        $check.assembly.mates.Count -eq 2 -and @($check.assembly.mates | Where-Object { $_.error -or $_.suppressed }).Count -eq 0 -and
        $check.assembly.interferences.Count -eq 0 -and $check.motions[0].verified) '30 deg drive, stationary base, no interference at sampled positions'
    $sheets = @('A4Portrait')
    if ($AlsoA3) { $sheets += 'A3Landscape' }
    $drawings = @()
    foreach ($paper in $sheets) {
        $drawing = Read-Recipe drawing
        $drawing.model = $bushing.artifact
        $drawing.paper = $paper
        $drawing | Add-Member -MemberType NoteProperty -Name preview -Value $Preview.IsPresent
        $width = 210
        if ($paper -eq 'A3Landscape') {
            $width = 420
            foreach ($step in $drawing.steps) {$step.position.x += 100}
        }
        $dr = Invoke-SwTool $p sw_build_drawing $drawing
        $drawings += $dr.artifact
        $inspection = Invoke-SwTool $p sw_inspect_drawing @{path=$dr.artifact}
        $inspection | ConvertTo-Json -Depth 25 | Set-Content -LiteralPath (Join-Path $dir "$paper.json") -Encoding UTF8
        $dims = @($inspection.views | ForEach-Object {$_.dimensions} | Where-Object {$_})
        Assert-Condition ($inspection.firstAngle -and $inspection.formatVisible -and $inspection.standard -eq 'swDetailingStandardGB' -and
            [Math]::Abs($inspection.widthMm-$width) -lt 0.01 -and [Math]::Abs($inspection.heightMm-297) -lt 0.01 -and
            $inspection.views.Count -eq 3 -and @($inspection.views | Where-Object {$_.model -ne $bushing.artifact}).Count -eq 0 -and
            $dims.Count -eq 2 -and @($dims | Where-Object dangling).Count -eq 0) "$paper GB, first angle, three linked views and two linked dimensions"
    }
    $pack = Invoke-SwTool $p sw_pack_design @{name='DEMO';assembly=$built.artifact;drawings=$drawings}
    $again = Invoke-SwTool $p sw_inspect_assembly @{path=$pack.assembly}
    Assert-Condition ((Test-Path -LiteralPath $pack.archive) -and $again.assembly.components.Count -eq 2 -and
        @($again.assembly.components | Where-Object {(Split-Path -Parent $_.path) -ne $pack.contents}).Count -eq 0) 'Pack and reopen assembly references'
    foreach ($path in $pack.drawings) {
        $sheet = Invoke-SwTool $p sw_inspect_drawing @{path=$path}
        Assert-Condition ($sheet.views.Count -eq 3 -and @($sheet.views | Where-Object {(Split-Path -Parent $_.model) -ne $pack.contents}).Count -eq 0) 'Reopen drawing references'
    }
    $after = Invoke-SwTool $p sw_status @{}
    Assert-Condition (!$after.hasActiveDocument) 'Test documents closed'
    Write-Host "[PASS] $dir"
} finally { Close-McpProcess $p }
