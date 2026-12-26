[CmdletBinding(SupportsShouldProcess)]
param()
$ErrorActionPreference='Stop'
$root = Split-Path $PSScriptRoot -Parent
$local = Join-Path $root '.local'
if (!(Test-Path -LiteralPath $local)) {Write-Host '没有本地安装。'; return}
if ((Get-Item -LiteralPath $local -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Refusing linked .local directory.'}
$cfg = Join-Path $local 'mcp.json'
if ((Test-Path -LiteralPath $cfg -PathType Leaf) -and $PSCmdlet.ShouldProcess($cfg,'Remove generated MCP configuration')) {
    Remove-Item -LiteralPath $cfg -Force
}
if ($WhatIfPreference) {return}
Write-Host '已移除本项目的 MCP 连接配置。请从客户端移除对应条目。工作区、模型和本地编译缓存均保留。'
