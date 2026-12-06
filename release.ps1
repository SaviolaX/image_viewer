param(
    [Parameter(Mandatory = $true)]
    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')]
    [string]$Version
)

$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot
try {
    $branch = & git branch --show-current
    if ($LASTEXITCODE -ne 0 -or $branch -ne "main") { throw "Run this script from the main branch." }
    $changes = & git status --porcelain
    if ($LASTEXITCODE -ne 0) { throw "Could not read repository status." }
    if ($changes) { throw "Commit your changes before creating a release." }
    $tag = "v$Version"
    $existing = & git tag --list $tag
    if ($existing) { throw "Tag $tag already exists. Choose a new version." }
    $remoteTag = & git ls-remote --tags origin "refs/tags/$tag"
    if ($LASTEXITCODE -ne 0) { throw "Could not access origin." }
    if ($remoteTag) { throw "Remote tag $tag already exists. Choose a new version." }
    & git tag -a $tag -m "Release $Version"
    if ($LASTEXITCODE -ne 0) { throw "Could not create tag." }
    & git push --atomic origin main "refs/tags/$tag"
    if ($LASTEXITCODE -ne 0) {
        throw "Push failed. Local tag $tag was kept. Fix the error and retry: git push --atomic origin main refs/tags/$tag"
    }
    Write-Host "Release $tag queued: https://github.com/SaviolaX/image_viewer/actions"
}
finally { Pop-Location }
