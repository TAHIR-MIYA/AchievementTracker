<#
  Publishes a self-contained Windows x64 executable with the .NET runtime bundled.

  Usage:
      .\publish-single-file.ps1
      .\publish-single-file.ps1 -Version 1.7.0
#>
param(
    [string]$Version
)

$ErrorActionPreference = "Stop"
$projectFolder = $PSScriptRoot
$projectFile = Join-Path $projectFolder "AchievementTracker.csproj"
$publishFolder = Join-Path $projectFolder "Release\single-file"

if (-not (Test-Path -LiteralPath $projectFile)) {
    throw "Could not find AchievementTracker.csproj in $projectFolder."
}

if (Test-Path -LiteralPath $publishFolder) {
    Remove-Item -LiteralPath $publishFolder -Recurse -Force
}
New-Item -ItemType Directory -Path $publishFolder | Out-Null

$publishArguments = @(
    "publish", $projectFile,
    "-c", "Release",
    "-r", "win-x64",
    "--self-contained", "true",
    "-p:PublishSingleFile=true",
    "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true",
    "-p:DebugType=none",
    "-p:DebugSymbols=false",
    "-o", $publishFolder
)
if (-not [string]::IsNullOrWhiteSpace($Version)) {
    $publishArguments += "-p:Version=$Version"
}

Write-Host "Publishing self-contained Windows x64 executable..." -ForegroundColor Cyan
& dotnet @publishArguments
if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed (see the messages above)."
}

$exePath = Join-Path $publishFolder "AchievementTracker.exe"
if (-not (Test-Path -LiteralPath $exePath -PathType Leaf)) {
    throw "Publish succeeded but AchievementTracker.exe was not created."
}

$unexpectedOutput = @(Get-ChildItem -LiteralPath $publishFolder -Force | Where-Object { $_.Name -ne "AchievementTracker.exe" })
if ($unexpectedOutput.Count -gt 0) {
    $names = ($unexpectedOutput | ForEach-Object { $_.Name }) -join ", "
    throw "Publish output contains files other than the executable: $names"
}

Write-Host ""
Write-Host "Done. The standalone executable is here:" -ForegroundColor Green
Write-Host "  $exePath"
Write-Host ("  Size: {0:N1} MB" -f ((Get-Item -LiteralPath $exePath).Length / 1MB))
Write-Host "Upload this EXE as an asset on the GitHub release. The website already links to GitHub Releases."
