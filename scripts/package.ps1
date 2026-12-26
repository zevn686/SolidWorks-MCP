[CmdletBinding()]
param([switch]$VerifyOnly, [string[]]$DenyText = @())
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$allowed = @(
    '.gitattributes'
    '.gitignore'
    'Check.bat'
    'Install.bat'
    'LICENSE'
    'README.md'
    'README_EN.md'
    'Uninstall.bat'
    'config/mcp.example.json'
    'docs/Compatibility.md'
    'docs/Guide.md'
    'docs/Tools.md'
    'examples/assembly.json'
    'examples/bushing.json'
    'examples/drawing.json'
    'examples/shaft.json'
    'scripts/check.ps1'
    'scripts/client.ps1'
    'scripts/detect.ps1'
    'scripts/install.ps1'
    'scripts/package.ps1'
    'scripts/uninstall.ps1'
    'src/SolidWorksMcp/AssemblyPlanner.cs'
    'src/SolidWorksMcp/Compatibility.cs'
    'src/SolidWorksMcp/DesignAssembly.cs'
    'src/SolidWorksMcp/DesignDrawing.cs'
    'src/SolidWorksMcp/DesignInspection.cs'
    'src/SolidWorksMcp/DesignPack.cs'
    'src/SolidWorksMcp/DesignPart.cs'
    'src/SolidWorksMcp/DesignReferences.cs'
    'src/SolidWorksMcp/DesignRequests.cs'
    'src/SolidWorksMcp/DesignSession.cs'
    'src/SolidWorksMcp/DesignSketch.cs'
    'src/SolidWorksMcp/DesignTools.cs'
    'src/SolidWorksMcp/DrawingSupport.cs'
    'src/SolidWorksMcp/FastenerPlan.cs'
    'src/SolidWorksMcp/McpServer.cs'
    'src/SolidWorksMcp/ModelSupport.cs'
    'src/SolidWorksMcp/Program.cs'
    'src/SolidWorksMcp/SmartFasteners.cs'
    'src/SolidWorksMcp/SolidWorksMcp.csproj'
    'src/SolidWorksMcp/SolidWorksSession.cs'
    'src/SolidWorksMcp/ToolboxCatalog.cs'
    'src/SolidWorksMcp/ToolboxDatabase.cs'
    'src/SolidWorksMcp/ToolboxSession.cs'
    'tests/environment.ps1'
    'tests/live.ps1'
    'tests/offline.ps1'
)
# Never take a recursive snapshot. Check only the named text files and reject
# surprises in the git index, links, invalid UTF-8 and likely personal data.
$rules = @{
    location = '(?i)(?<![a-z])\b[a-z]:[\\/]|\\\\[\w.-]+\\(?:Users|home)\\|(?i)/(?:Users|home)/[\w.-]+/'
    email = '(?i)[a-z0-9._%+-]+@[a-z0-9.-]+\.[a-z]{2,}'
    phone = '(?<!\d)1[3-9]\d{9}(?!\d)'
    idcard = '(?<!\d)\d{6}(?:19|20)\d{9}[\dxX](?!\d)'
    token = '(?i)\b(?:github_pat_|gh[pousr]_|sk-(?:proj-)?|AKIA)[a-z0-9_-]{16,}|-----BEGIN [A-Z ]*PRIVATE KEY-----'
    credential = '(?i)(?:api[_-]?key|password|passwd|client[_-]?secret|access[_-]?token|authorization)["'']?\s*[:=]\s*["'']?[a-z0-9/+=._-]{6,}'
    caseid = '(?i)(?:\b[0-9a-f]{32}\b|\b[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}\b)'
}
$deny = @($DenyText) + @($env:USERPROFILE,$env:COMPUTERNAME,$env:USERNAME)
$utf8 = [Text.UTF8Encoding]::new($false,$true)
$hashes = @{}
function Assert-Text([string]$Name,[byte[]]$Bytes) {
    if (!$Bytes.Length -or $Bytes.Length -gt 1048576 -or $Bytes -contains 0) {throw "Invalid text file $Name"}
    $s = $utf8.GetString($Bytes)
    foreach ($rule in $rules.Keys) {
        if ($s -match $rules[$rule]) {throw "Privacy check failed ($rule) in $Name"}
    }
    foreach ($term in $deny) {
        if ($term -and $term.Length -ge 3 -and $s -match ('(?i)(?<![a-z0-9])' + [regex]::Escape($term) + '(?![a-z0-9])')) {
            throw "Local identity or excluded term in $Name"
        }
    }
}
function Get-BytesHash([byte[]]$Data) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($sha.ComputeHash($Data)).Replace('-','') } finally { $sha.Dispose() }
}
if (Test-Path -LiteralPath (Join-Path $root '.git')) {
    $candidates = @(& git -C $root -c core.quotepath=false ls-files --cached --others --exclude-standard)
    if ($LASTEXITCODE) {throw 'Cannot read the local Git file list.'}
    if (Compare-Object -CaseSensitive $allowed $candidates) {throw 'Git file list differs from the release manifest. Review before packaging.'}
    & git -C $root diff --quiet --exit-code
    if ($LASTEXITCODE) {throw 'Working tree and Git index differ. Review all changes first.'}
}
foreach ($name in $allowed) {
    $path = $root
    foreach ($part in $name.Split('/')) {
        $path = Join-Path $path $part
        if ((Get-Item -Force -LiteralPath $path).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Link not allowed in $name" }
    }
    $bytes = [IO.File]::ReadAllBytes($path)
    Assert-Text $name $bytes
    $hashes[$name] = Get-BytesHash $bytes
}
Write-Host "[OK] $($allowed.Count) UTF-8 files / exact manifest / privacy checks"
if ($VerifyOnly) {return}
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$dir = [IO.Directory]::CreateDirectory((Join-Path $root '.local\dist')).FullName
$zip = Join-Path $dir ('SolidWorks-MCP-source-' + [Guid]::NewGuid().ToString('N').Substring(0,8) + '.zip')
$archive = [IO.Compression.ZipFile]::Open($zip,'Create')
try {
    foreach ($name in $allowed) {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $root $name))
        if ((Get-BytesHash $bytes) -ne $hashes[$name]) {throw "Changed during packaging: $name"}
        $entry = $archive.CreateEntry($name)
        $entry.LastWriteTime = [DateTimeOffset]::new(2000,1,1,0,0,0,[TimeSpan]::Zero)
        $out = $entry.Open()
        try {$out.Write($bytes,0,$bytes.Length)} finally {$out.Dispose()}
    }
} finally {$archive.Dispose()}
$read = [IO.Compression.ZipFile]::OpenRead($zip)
try {
    if (Compare-Object -CaseSensitive $allowed $read.Entries.FullName) {throw 'ZIP manifest differs'}
    foreach ($entry in $read.Entries) {
        $stream = $entry.Open()
        $memory = New-Object IO.MemoryStream
        try {
            $stream.CopyTo($memory)
            if ((Get-BytesHash $memory.ToArray()) -ne $hashes[$entry.FullName]) {throw 'ZIP checksum mismatch'}
        } finally {$memory.Dispose();$stream.Dispose()}
    }
} finally {$read.Dispose()}
(Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash | Set-Content -Encoding ASCII -LiteralPath ($zip+'.sha256')
Write-Host "[PASS] $($allowed.Count) files verified byte for byte"
Write-Output $zip
