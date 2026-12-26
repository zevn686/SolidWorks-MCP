# Shared UTF-8 JSON-RPC transport for diagnostics and local acceptance tests.
function Open-McpProcess([string]$Executable, [string[]]$Arguments) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $Executable
    $info.Arguments = (($Arguments | ForEach-Object {
        if ($_ -match '["\r\n]') { throw 'Invalid command argument' }
        '"' + ($_ -replace '(\\+)$','$1$1') + '"'
    }) -join ' ')
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardInput = $true
    $info.RedirectStandardOutput = $true
    $info.StandardOutputEncoding = [Text.UTF8Encoding]::new($false)
    $process = [Diagnostics.Process]::Start($info)
    $script:rpcId = 0
    return $process
}
function Close-McpProcess($Process) {
    if (!$Process.HasExited) {
        $Process.StandardInput.Close()
        if (!$Process.WaitForExit(10000)) { Write-Warning 'MCP is still completing an operation.' }
    }
    $Process.Dispose()
}
function Invoke-McpRequest($Process, [string]$Method, $Parameters, [switch]$Notify) {
    $message = @{jsonrpc='2.0';method=$Method;params=$Parameters}
    if (!$Notify) { $script:rpcId++; $message.id = $script:rpcId }
    $line = ($message | ConvertTo-Json -Depth 60 -Compress) + [char]10
    $buffer = [Text.Encoding]::UTF8.GetBytes($line)
    $Process.StandardInput.BaseStream.Write($buffer,0,$buffer.Length)
    $Process.StandardInput.BaseStream.Flush()
    if ($Notify) {return}
    $read = $Process.StandardOutput.ReadLineAsync()
    if (!$read.Wait(240000)) { throw "Timeout waiting for $Method. Check SOLIDWORKS dialogs." }
    if (!$read.Result) { throw "MCP ended before $Method" }
    $reply = $read.Result | ConvertFrom-Json
    if ($reply.id -ne $message.id) { throw 'Unexpected JSON-RPC response id.' }
    if ($reply.error) { throw $reply.error.message }
    if ($reply.result.isError) { throw $reply.result.content[0].text }
    $reply.result
}
function Initialize-McpClient($Process) {
    $hello = Invoke-McpRequest $Process 'initialize' @{protocolVersion='2025-06-18';capabilities=@{};clientInfo=@{name='local-check';version='1.0'}}
    if ($hello.protocolVersion -ne '2025-06-18') {throw 'MCP negotiation failed'}
    Invoke-McpRequest $Process 'notifications/initialized' @{} -Notify
    $tools = (Invoke-McpRequest $Process 'tools/list' @{}).tools
    if ($tools.Count -ne 16 -or $tools.name -notcontains 'sw_status') {throw 'Unexpected tool catalog'}
    Write-Host "[OK] MCP stdio / $($tools.Count) tools"
}
function Invoke-SwTool($Process,[string]$Name,$Payload) {
    $reply = Invoke-McpRequest $Process 'tools/call' @{name=$Name;arguments=$Payload}
    return $reply.structuredContent
}
function Read-Recipe([string]$Name) {
    Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $PSScriptRoot "..\examples\$Name.json") | ConvertFrom-Json
}
