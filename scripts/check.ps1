param([switch]$Offline)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\client.ps1"
$config = Join-Path $PSScriptRoot '..\.local\mcp.json'
if (!(Test-Path -LiteralPath $config)) {throw '未安装。请先运行 Install.bat。'}
$client = (Get-Content -LiteralPath $config -Raw -Encoding UTF8 | ConvertFrom-Json).mcpServers.solidworks
if (!(Test-Path -LiteralPath $client.command -PathType Leaf)) {throw '程序路径无效。移动项目后请重新运行 Install.bat。'}
$p = Open-McpProcess $client.command $client.args
try {
    Initialize-McpClient $p
    $plan = Invoke-SwTool $p 'sw_plan_assembly' (Read-Recipe assembly)
    if ($plan.mode -ne 'Functional' -or $plan.mates.Count -ne 2) {throw '装配预检失败'}
    Write-Host '[OK] 离线装配规划'
    if (!$Offline) {
        $status = Invoke-SwTool $p 'sw_status' @{}
        if (!$status.matchesTargetVersion) {throw "运行版本 $($status.revision) 与已配置的 $($status.targetVersion) 不符，请重新选择版本或指定 PID。"}
        Write-Host "[OK] SOLIDWORKS $($status.targetVersion) / $($status.revision)"
        foreach ($field in $status.defaultTemplates.PSObject.Properties) {
            if ($field.Value) {Write-Host "[OK] GB $($field.Name)"}
            else {Write-Warning "缺少 GB $($field.Name)，相关功能不可用。请检查模板和图框目录。"}
        }
        Write-Host "Toolbox GB (可选)  $($status.toolbox)"
        if ($status.experimental) { Write-Warning '此版本仍处于试验阶段。' }
    }
} finally { Close-McpProcess $p }
