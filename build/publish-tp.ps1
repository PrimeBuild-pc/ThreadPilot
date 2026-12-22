# Publishes the tp command line client (Native AOT) into an existing ThreadPilot publish folder.
param(
    [Parameter(Mandatory = $true)]
    [string]$Destination,
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$projectRoot = Split-Path -Parent $PSScriptRoot
$output = Join-Path $projectRoot "artifacts\release\tp"

# The AOT linker looks for vswhere.exe on the PATH.
$previousPath = $env:PATH
$env:PATH = "$env:PATH;${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"
try {
    dotnet publish (Join-Path $projectRoot "Cli\ThreadPilot.Cli.csproj") --configuration $Configuration -r win-x64 -o $output
    if ($LASTEXITCODE -ne 0) { throw "tp publish failed (exit code $LASTEXITCODE). Native AOT needs the Visual Studio C++ build tools." }
} finally {
    $env:PATH = $previousPath
}

Copy-Item -LiteralPath (Join-Path $output "tp.exe") -Destination $Destination -Force
