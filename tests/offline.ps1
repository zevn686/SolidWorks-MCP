# Run after Install. No SOLIDWORKS documents or network required.
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\..\scripts\detect.ps1"
. "$PSScriptRoot\..\scripts\client.ps1"
function Expect-Failure([scriptblock]$Action,[string]$Message) {
    try { & $Action | Out-Null } catch {
        if ($_.Exception.Message -notmatch $Message) {throw}
        Write-Host "[OK] Guard / $Message"
        return
    }
    throw "Did not reject $Message"
}
$root = Split-Path -Parent $PSScriptRoot
$cfg = (Get-Content -LiteralPath (Join-Path $root '.local\mcp.json') -Raw -Encoding UTF8 | ConvertFrom-Json).mcpServers.solidworks
$folder = Join-Path $root ('.local\tests\offline-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
$cfg.args[1] = [IO.Directory]::CreateDirectory($folder).FullName
$p = Open-McpProcess $cfg.command $cfg.args
try {
    Initialize-McpClient $p
    $plan = Invoke-SwTool $p sw_plan_assembly (Read-Recipe assembly)
    if ($plan.mode -ne 'Functional' -or $plan.mates.Count -ne 2) {throw 'Incorrect mate plan'}
    $bad = Read-Recipe assembly
    $bad.components[1].mount.role = 'Base'
    Expect-Failure {Invoke-SwTool $p sw_plan_assembly $bad} 'one base'
    Expect-Failure {Invoke-SwTool $p sw_dimension_plan @{name='../escape';dimensions=@()}} 'Invalid case'
    Expect-Failure {Invoke-SwTool $p sw_inspect_part @{path='../outside.SLDPRT'}} 'in this workspace'
    Expect-Failure {Invoke-SwTool $p sw_build_part @{name='Pending';steps=@();dimensions=@(@{parameter='D1';source='Pending';basis='unknown';fitCritical=$true})}} 'fit-critical'
    $record = Invoke-SwTool $p sw_dimension_plan @{name='尺寸验证';dimensions=@(@{parameter='D1';source='Pending';basis='unknown'})}
    if ($record.pending.Count -ne 1 -or !(Test-Path -LiteralPath $record.artifact)) {throw 'Dimension plan failed'}
    Write-Host '[OK] UTF-8 dimension plan'
} finally {Close-McpProcess $p}
# Selection fixtures cover control flow only. They do not emulate CAD behavior.
& {
    function Find-SwInstall {
        [pscustomobject]@{Year=2024;Folder='first'}
        [pscustomobject]@{Year=2025;Folder='second'}
    }
    Expect-Failure {Select-SwInstall '' 0 $false} '多个可用版本'
    if ((Select-SwInstall '' 2025 $false).Folder -ne 'second') {throw 'Wrong version selected'}
    Expect-Failure {Select-SwInstall '' 2022 $false} '未找到匹配'
}
Expect-Failure {Get-SwInstall (Join-Path $folder 'not-installed')} 'Missing installation'
Write-Host '[PASS] Offline tests'
