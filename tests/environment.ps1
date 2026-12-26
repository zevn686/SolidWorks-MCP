# Requires an idle SOLIDWORKS instance. All model writes use a fresh test workspace.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\scripts\client.ps1"
$root = Split-Path -Parent $PSScriptRoot
$cfg = (Get-Content -LiteralPath (Join-Path $root '.local\mcp.json') -Raw -Encoding UTF8 | ConvertFrom-Json).mcpServers.solidworks
$folder = Join-Path $root ('.local\tests\空目录 ' + [Guid]::NewGuid().ToString('N').Substring(0,8))
$dir = [IO.Directory]::CreateDirectory($folder).FullName
function Test-LocalSetting([string]$Flag,[string]$Value,[scriptblock]$Check) {
    $client = Open-McpProcess $cfg.command @('--workspace',$dir,$Flag,$Value)
    try {
        Initialize-McpClient $client
        & $Check $client
    } finally {Close-McpProcess $client}
}
Test-LocalSetting '--pid' '2147483647' {
    param($p)
    try {Invoke-SwTool $p sw_status @{} | Out-Null;throw 'Unexpected connection'}
    catch {if ($_.Exception.Message -notmatch 'not available') {throw}}
    Write-Host '[OK] Invalid PID rejected without fallback'
}
Test-LocalSetting '--templates' $dir {
    param($p)
    $status = Invoke-SwTool $p sw_status @{}
    if ($status.defaultTemplates.part -or $status.hasActiveDocument) {throw 'Use an idle test instance and empty directory'}
    try {Invoke-SwTool $p sw_build_part (Read-Recipe shaft) | Out-Null;throw 'Unexpected template fallback'}
    catch {if ($_.Exception.Message -notmatch 'Missing GB template') {throw}}
    Write-Host '[OK] No fallback to wrong drafting standard'
}
Test-LocalSetting '--toolbox' $dir {
    param($p)
    $status = Invoke-SwTool $p sw_status @{}
    if ($status.toolboxGB -or $status.hasActiveDocument) {throw 'Unexpected toolbox or active document'}
    $shaft = Invoke-SwTool $p sw_build_part (Read-Recipe shaft)
    $verified = Invoke-SwTool $p sw_inspect_part @{path=$shaft.artifact}
    if ($verified.solidCount -ne 1) {throw 'Part creation without toolbox failed'}
    Write-Host '[PASS] Modeling without Toolbox'
}
