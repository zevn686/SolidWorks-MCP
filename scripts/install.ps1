[CmdletBinding()]
param(
    [string]$InstallDir, [int]$Year, [string]$Workspace,
    [string]$Templates, [string]$Formats, [string]$Toolbox,
    [int]$ProcessId, [switch]$Experimental, [switch]$Interactive
)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot\detect.ps1"
. "$PSScriptRoot\client.ps1"
$root = Split-Path -Parent $PSScriptRoot
$local = Join-Path $root '.local'
$env:DOTNET_CLI_HOME = Join-Path $local 'dotnet'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$dotnet = Get-SwSdk
$sw = Select-SwInstall $InstallDir $Year $Interactive.IsPresent
Write-Host "[OK] SOLIDWORKS $($sw.Year) / $($sw.Revision), x64 Interop"
if ($sw.Year -ne 2024 -and !$Experimental) {
    if (!$Interactive -or (Read-Host '此版本未经真机验证，Toolbox 自动化关闭。输入 YES 尝试本地编译，其他输入退出') -cne 'YES') {
        throw '非 2024 版本需要显式使用 -Experimental。'
    }
}
if (!(Test-Path -LiteralPath 'Registry::HKEY_CLASSES_ROOT\SldWorks.Application')) {
    Write-Warning '未检测到 COM 注册，请先启动或修复 SOLIDWORKS。'
}
[void][IO.Directory]::CreateDirectory($local)
if (!$Workspace) { $Workspace = Join-Path $local 'workspace' }
$workspacePath = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Workspace)
if ($workspacePath -eq [IO.Path]::GetPathRoot($workspacePath) -or $workspacePath.StartsWith('\\')) {throw '请指定独立的本机子目录。'}
$folder = [IO.Directory]::CreateDirectory($workspacePath)
if ($folder.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw '工作区不能是链接。'}
$probe = Join-Path $folder.FullName ([IO.Path]::GetRandomFileName())
$test = [IO.File]::Open($probe, 'CreateNew','Write','None')
$test.Dispose()
[IO.File]::Delete($probe)
$options = @('--workspace',$folder.FullName)
foreach ($entry in @(@('--templates',$Templates), @('--formats',$Formats), @('--toolbox',$Toolbox))) {
    if ($entry[1]) {
        $item = Get-Item -LiteralPath $entry[1] -ErrorAction Stop
        if (!$item.PSIsContainer) {throw "Expected a folder for $($entry[0])"}
        $options += @($entry[0],$item.FullName)
    }
}
if ($ProcessId) {
    $proc = Get-Process -Id $ProcessId
    if ($proc.ProcessName -ne 'SLDWORKS' -or (Split-Path $proc.Path -Parent) -ne $sw.Folder) {throw 'PID 与所选 SOLIDWORKS 安装不一致。'}
    $options += @('--pid',"$ProcessId")
}
$project = Join-Path $root 'src\SolidWorksMcp\SolidWorksMcp.csproj'
$build = Join-Path $local ("bin\sw" + $sw.Year + '-' + [Guid]::NewGuid().ToString('N').Substring(0,8))
$restore = Join-Path $local 'empty-source'
[void][IO.Directory]::CreateDirectory($restore)
Write-Host '正在使用本机安装的接口文件和 SDK 编译…'
& $dotnet build $project --configuration Release -p:Platform=x64 --nologo --output $build "-p:SolidWorksInstallDir=$($sw.Folder)" "-p:RestoreSources=$restore" "-p:BaseIntermediateOutputPath=$local\obj\$($sw.Year)/" -v:q
if ($LASTEXITCODE) {throw '编译失败。请核对 SDK、接口版本及以上编译信息，原配置未改动。'}
$exe = Join-Path $build 'SolidWorksMcp.exe'
$p = Open-McpProcess $exe $options
try { Initialize-McpClient $p } finally { Close-McpProcess $p }
$cfg = @{mcpServers=@{solidworks=@{command=$exe;args=$options}}}
$encoding = [Text.UTF8Encoding]::new($false)
$path = Join-Path $local 'mcp.json'
[IO.File]::WriteAllText($path,($cfg | ConvertTo-Json -Depth 6),$encoding)
Write-Host "[OK] 通用 MCP stdio 配置已生成 $path"
Write-Host '重装或更换版本后，请更新客户端中的 command 和 args。已有客户端设置保持不变。'
if (Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue) {
    try { & "$PSScriptRoot\check.ps1" } catch { Write-Warning "本机已编译，连接未通过。$($_.Exception.Message)" }
} else { Write-Warning 'SOLIDWORKS 尚未启动。打开对应版本后运行 Check.bat。' }
