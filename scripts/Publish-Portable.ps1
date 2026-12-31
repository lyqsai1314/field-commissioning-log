[CmdletBinding()]
param(
    [ValidateSet("Release", "Debug")]
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$repoRoot = Split-Path -Parent $PSScriptRoot
$project = Join-Path $repoRoot "src\FieldCommissioningLog\FieldCommissioningLog.csproj"
$builtExe = $null
$publishDir = Join-Path $repoRoot "publish"
$publishExe = Join-Path $publishDir "现场调试台账.exe"
$tempExe = Join-Path $publishDir ("现场调试台账.exe." + [Guid]::NewGuid().ToString("N") + ".tmp")

if (-not (Test-Path -LiteralPath $project -PathType Leaf)) {
    throw "找不到主项目文件：$project"
}

[xml]$projectXml = Get-Content -LiteralPath $project -Raw
$assemblyName = [string]$projectXml.Project.PropertyGroup.AssemblyName
if ([string]::IsNullOrWhiteSpace($assemblyName)) {
    throw "主项目未声明 AssemblyName，无法安全定位构建产物。"
}
$builtExe = Join-Path $repoRoot ("src\FieldCommissioningLog\bin\x64\{0}\net48\{1}.exe" -f $Configuration, $assemblyName)
if ($assemblyName -ne "现场调试台账") {
    throw "主项目 AssemblyName 已变化（$assemblyName），请先同步便携发布脚本与发布文件名。"
}

Write-Host "构建主程序：$Configuration / x64"
& dotnet build $project -c $Configuration -p:Platform=x64 --nologo
if ($LASTEXITCODE -ne 0) {
    throw "主程序构建失败，未修改现有 publish 文件。退出码：$LASTEXITCODE"
}

if (-not (Test-Path -LiteralPath $builtExe -PathType Leaf)) {
    throw "构建命令结束，但未找到预期 EXE：$builtExe"
}
$builtInfo = Get-Item -LiteralPath $builtExe
if ($builtInfo.Length -le 0) {
    throw "构建产物为空文件，未修改现有发布文件：$builtExe"
}

New-Item -ItemType Directory -Path $publishDir -Force | Out-Null
try {
    [System.IO.File]::Copy($builtExe, $tempExe, $true)
    $stagedInfo = Get-Item -LiteralPath $tempExe
    if ($stagedInfo.Length -ne $builtInfo.Length -or $stagedInfo.Length -le 0) {
        throw "暂存文件大小与构建产物不一致，取消替换。"
    }
    $sourceHash = (Get-FileHash -LiteralPath $builtExe -Algorithm SHA256).Hash
    $stagedHash = (Get-FileHash -LiteralPath $tempExe -Algorithm SHA256).Hash
    if ($sourceHash -ne $stagedHash) {
        throw "暂存文件 SHA-256 与构建产物不一致，取消替换。"
    }

    if (Test-Path -LiteralPath $publishExe -PathType Leaf) {
        [System.IO.File]::Replace($tempExe, $publishExe, $null)
    }
    else {
        [System.IO.File]::Move($tempExe, $publishExe)
    }
}
finally {
    if (Test-Path -LiteralPath $tempExe) {
        Remove-Item -LiteralPath $tempExe -Force -ErrorAction SilentlyContinue
    }
}

$info = Get-Item -LiteralPath $publishExe
$hash = (Get-FileHash -LiteralPath $publishExe -Algorithm SHA256).Hash
Write-Host ""
Write-Host "便携 EXE 已更新（仅替换程序文件，不触碰 FieldLog_Data）："
Write-Host "文件：$($info.FullName)"
Write-Host "大小：$($info.Length) bytes"
Write-Host "SHA-256：$hash"
