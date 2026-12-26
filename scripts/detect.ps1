# Local Windows discovery. No registry changes or downloads.
function Get-SwInstall([string]$Directory) {
    if (!(Test-Path -LiteralPath $Directory -PathType Container)) { throw "Missing installation folder: $Directory" }
    $dir = (Get-Item -LiteralPath $Directory).FullName.TrimEnd('\')
    $exe = Get-Item -LiteralPath (Join-Path $dir 'SLDWORKS.exe') -ErrorAction Stop
    $major = $exe.VersionInfo.FileMajorPart
    $year = $major + 1992
    if ($year -lt 2022 -or $year -gt 2026) {throw "Unsupported SOLIDWORKS revision $major. Expected 2022-2026."}
    foreach ($assembly in 'sldworks','swconst','swcommands') {
        $file = Join-Path $dir "api\redist\SolidWorks.Interop.$assembly.dll"
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) {throw "Missing $file. Repair the local SOLIDWORKS API installation."}
        $id = [Reflection.AssemblyName]::GetAssemblyName($file)
        if ($id.Version.Major -ne $major -or $id.Name -ne "SolidWorks.Interop.$assembly") {
            throw "Interop mismatch in $file. Use assemblies from the same SOLIDWORKS version."
        }
    }
    [PSCustomObject]@{Year=$year; Folder=$dir; Revision=$exe.VersionInfo.FileVersion}
}

function Find-SwInstall {
    $folders = @()
    Get-ChildItem -LiteralPath 'HKLM:\SOFTWARE\SolidWorks' -ErrorAction SilentlyContinue |
        Where-Object { $_.PSChildName -match '^SOLIDWORKS 20\d\d$' } |
        ForEach-Object {
            $value = Get-ItemPropertyValue -LiteralPath (Join-Path $_.PSPath 'Setup') -Name 'SolidWorks Folder' -ErrorAction SilentlyContinue
            if ($value) { $folders += $value.TrimEnd('\') }
        }
    foreach ($process in @(Get-Process -Name SLDWORKS -ErrorAction SilentlyContinue)) {
        if ($process.Path) { $folders += Split-Path -Parent $process.Path }
    }
    $folders += Join-Path $env:ProgramFiles 'SOLIDWORKS Corp\SOLIDWORKS'
    foreach ($folder in ($folders | Sort-Object -Unique)) {
        if (!(Test-Path -LiteralPath (Join-Path $folder 'SLDWORKS.exe'))) {continue}
        try { Get-SwInstall $folder } catch { Write-Warning $_.Exception.Message }
    }
}

function Select-SwInstall([string]$InstallDir,[int]$Year,[bool]$Interactive) {
    if ($InstallDir) { $items = @(Get-SwInstall $InstallDir) }
    else { $items = @(Find-SwInstall | Sort-Object Year -Descending) }
    if ($Year) { $items = @($items | Where-Object { $_.Year -eq $Year }) }
    if (!$items.Count -and $Interactive -and !$InstallDir) {
        $manual = (Read-Host '请输入含 SLDWORKS.exe 的安装目录').Trim('"')
        if ($manual) {return Select-SwInstall $manual $Year $false}
    }
    if (!$items.Count) {throw '未找到匹配的 SOLIDWORKS。请用 -InstallDir 指定含 SLDWORKS.exe 的目录。'}
    if ($items.Count -eq 1) {return $items[0]}
    for ($i=0; $i -lt $items.Count; $i++) {Write-Host "[$($i+1)] $($items[$i].Year)  $($items[$i].Folder)"}
    if (!$Interactive) {throw '多个可用版本。请用 -Year 或 -InstallDir 明确选择。'}
    $choice = [int](Read-Host '请选择上面的序号')
    if ($choice -lt 1 -or $choice -gt $items.Count) {throw '无效选择'}
    return $items[$choice-1]
}

function Get-SwSdk {
    if (![Environment]::Is64BitProcess -or [Environment]::OSVersion.Platform -ne 'Win32NT' -or $env:PROCESSOR_ARCHITECTURE -ne 'AMD64') {
        throw '请使用 Windows x64 和 64 位 PowerShell。'
    }
    $dotnet = Join-Path $env:ProgramFiles 'dotnet\dotnet.exe'
    if (!(Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue).Source }
    if (!$dotnet -or !(@(& $dotnet --list-sdks) -match '^10\.\d+\.\d+ ')) {
        throw '需要 .NET 10 SDK x64。请从 https://dotnet.microsoft.com/download/dotnet/10.0 安装后重试。'
    }
    return $dotnet
}
