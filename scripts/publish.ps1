# Builds the self-contained Windows release and zips it under artifacts/.
#
#   pwsh scripts/publish.ps1
#   pwsh scripts/publish.ps1 -Runtime win-arm64
#
# The machine's system PATH has a .NET runtime but no SDK, so the script prefers
# the scoop SDK when DOTNET_ROOT is not already set.

[CmdletBinding()]
param(
    [string]$Runtime = "win-x64",
    [switch]$SkipZip
)

$ErrorActionPreference = "Stop"

$Root = Split-Path -Parent $PSScriptRoot
$Project = Join-Path $Root "src\FlmConsole.App\FlmConsole.App.csproj"
$Artifacts = Join-Path $Root "artifacts"

Push-Location $Root
try {
    $dotnet = $null
    if ($env:DOTNET_ROOT -and (Test-Path (Join-Path $env:DOTNET_ROOT "dotnet.exe"))) {
        $dotnet = Join-Path $env:DOTNET_ROOT "dotnet.exe"
    } else {
        $candidate = "C:\Users\$env:USERNAME\scoop\apps\dotnet-sdk-lts\current\dotnet.exe"
        if (Test-Path $candidate) {
            $dotnet = $candidate
        } else {
            $dotnet = (Get-Command dotnet.exe -ErrorAction SilentlyContinue)?.Source
        }
    }

    if (-not $dotnet) {
        throw "找不到 .NET SDK。安装 .NET 10 SDK，或设置 DOTNET_ROOT。"
    }

    $sdks = & $dotnet --list-sdks
    if ($LASTEXITCODE -ne 0 -or -not ($sdks -match '^\d+\.\d+')) {
        throw "$dotnet 没有可用的 SDK。请指向 .NET 10 SDK。"
    }

    $projectXml = Get-Content $Project -Raw
    $version = [regex]::Match($projectXml, '<Version>([^<]+)</Version>').Groups[1].Value
    if (-not $version) {
        throw "无法从 csproj 读取 <Version>。"
    }

    $name = "FLM-Console-$version-$Runtime"
    $output = Join-Path $Artifacts $name
    if (Test-Path $output) {
        Remove-Item -Recurse -Force $output
    }

    Write-Host "Publishing $name with $dotnet ..."
    & $dotnet publish $Project `
        -c Release `
        -r $Runtime `
        --self-contained true `
        -p:PublishSingleFile=true `
        -p:IncludeNativeLibrariesForSelfExtract=true `
        -p:EnableCompressionInSingleFile=true `
        -p:DebugType=None `
        -p:DebugSymbols=false `
        -p:GenerateDocumentationFile=false `
        -o $output

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish 失败（退出码 $LASTEXITCODE）。"
    }

    # Only the executable is needed; XML docs and symbol files are build noise.
    Get-ChildItem $output -File | Where-Object { $_.Extension -in ".xml", ".pdb" } |
        Remove-Item -Force

    $readme = Join-Path $Root "packaging\README.txt"
    if (Test-Path $readme) {
        (Get-Content $readme -Raw).Replace("@VERSION@", $version) |
            Set-Content (Join-Path $output "README.txt") -Encoding UTF8
    }

    $license = Join-Path $Root "src\FlmConsole.App\Resources\Fonts\Inter-LICENSE.txt"
    if (Test-Path $license) {
        Copy-Item $license (Join-Path $output "Inter-LICENSE.txt")
    }

    $exe = Join-Path $output "FlmConsole.exe"
    if (-not (Test-Path $exe)) {
        throw "发布目录里没有 FlmConsole.exe。"
    }

    $sizeMb = (Get-Item $exe).Length / 1MB
    Write-Host ("Built {0} ({1:0.0} MB)" -f $exe, $sizeMb)

    # Files written under the Orca sandbox workspace inherit a Low mandatory
    # label. A Low-integrity single-file exe runs as a Low process, cannot
    # create its extraction directory under %TEMP%\.net (ERROR_ACCESS_DENIED)
    # and exits before showing a window: "Failure processing application
    # bundle. Failed to create directory ... Error code: 5". Reset the
    # delivered files to Medium; a normal (non-sandboxed) run succeeds here.
    & icacls $exe /setintegritylevel Medium *> $null

    if (-not $SkipZip) {
        $zip = Join-Path $Artifacts "$name.zip"
        if (Test-Path $zip) {
            Remove-Item -Force $zip
        }

        Compress-Archive -Path (Join-Path $output "*") -DestinationPath $zip -CompressionLevel Optimal
        & icacls $zip /setintegritylevel Medium *> $null
        Write-Host ("Zip: {0} ({1:0.0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
    }
}
finally {
    Pop-Location
}
