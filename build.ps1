[CmdletBinding()]
param(
    [string]$KspPath = "",
    [switch]$Install
)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $MyInvocation.MyCommand.Path

function Find-KspPath {
    param([string]$Hint)

    if ($Hint) {
        if (Test-Path (Join-Path $Hint 'KSP_x64.exe')) {
            return (Resolve-Path $Hint).Path
        }
        throw "KSP_x64.exe was not found under '$Hint'."
    }

    $candidates = @()
    if ($env:KSP_DIR) { $candidates += $env:KSP_DIR }

    $steam = $null
    try {
        $steam = (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction Stop).SteamPath
    } catch { }

    if ($steam) {
        $steam = $steam -replace '/', '\'
        $candidates += (Join-Path $steam 'steamapps\common\Kerbal Space Program')
        $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
        if (Test-Path $vdf) {
            $content = Get-Content $vdf -Raw
            foreach ($match in [regex]::Matches($content, '"path"\s+"([^"]+)"')) {
                $library = $match.Groups[1].Value -replace '\\\\', '\'
                $candidates += (Join-Path $library 'steamapps\common\Kerbal Space Program')
            }
        }
    }

    foreach ($candidate in ($candidates | Select-Object -Unique)) {
        if (Test-Path (Join-Path $candidate 'KSP_x64.exe')) {
            return (Resolve-Path $candidate).Path
        }
    }
    return $null
}

$KspPath = Find-KspPath -Hint $KspPath
if (-not $KspPath) {
    throw 'KSP was not found. Pass -KspPath "E:\...\Kerbal Space Program" or set $env:KSP_DIR.'
}

$managed = Join-Path $KspPath 'KSP_x64_Data\Managed'
$cscCandidates = @(
    'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe',
    'C:\Windows\Microsoft.NET\Framework\v4.0.30319\csc.exe'
)
$csc = $cscCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $csc) {
    throw 'The .NET Framework C# compiler (csc.exe) was not found.'
}

$outDir = Join-Path $projectRoot 'dist\GameData\NavPilot'
New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$outDll = Join-Path $outDir 'NavPilot.dll'

$sources = @(Get-ChildItem (Join-Path $projectRoot 'src') -Filter '*.cs' | ForEach-Object { $_.FullName })
$references = @(
    (Join-Path $managed 'Assembly-CSharp.dll'),
    (Join-Path $managed 'Assembly-CSharp-firstpass.dll'),
    (Join-Path $managed 'UnityEngine.CoreModule.dll'),
    (Join-Path $managed 'UnityEngine.IMGUIModule.dll'),
    (Join-Path $managed 'UnityEngine.InputLegacyModule.dll'),
    (Join-Path $managed 'UnityEngine.AnimationModule.dll'),
    (Join-Path $managed 'UnityEngine.TextRenderingModule.dll'),
    (Join-Path $managed 'UnityEngine.UI.dll'),
    'System.dll',
    'System.Core.dll'
)
foreach ($reference in $references) {
    if ($reference.Contains('\') -and -not (Test-Path $reference)) {
        throw "Reference not found: $reference"
    }
}

$cscArgs = @('/nologo', '/target:library', '/warn:4', '/optimize+', '/codepage:65001', "/out:$outDll")
foreach ($reference in $references) { $cscArgs += "/reference:$reference" }
$cscArgs += $sources

Write-Host "KSP:  $KspPath"
Write-Host "CSC:  $csc"
& $csc @cscArgs
if ($LASTEXITCODE -ne 0) {
    throw "Compile failed (exit code $LASTEXITCODE)."
}
Write-Host "Built $outDll"

if ($Install) {
    $targetDir = Join-Path $KspPath 'GameData\NavPilot'
    New-Item -ItemType Directory -Force -Path $targetDir | Out-Null
    Copy-Item $outDll (Join-Path $targetDir 'NavPilot.dll') -Force
    Write-Host "Installed to $targetDir"
}
