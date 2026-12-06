param([string]$ImagePath)

$ErrorActionPreference = "Stop"
$sdk = Get-Command dotnet -ErrorAction SilentlyContinue
$dotnet = if ($sdk) { $sdk.Source } else {
    Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
}
if (-not (Test-Path $dotnet)) {
    throw ".NET SDK is missing. Install .NET 10 SDK."
}
Push-Location $PSScriptRoot
try {
    $arguments = @("run", "--project", "src/ImageViewer", "-c", "Release")
    if ($ImagePath) { $arguments += @("--", $ImagePath) }
    & $dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw "Application exited with code $LASTEXITCODE" }
}
finally { Pop-Location }
