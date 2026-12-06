param([Parameter(Mandatory = $true)][string]$Config)
$ErrorActionPreference = 'Stop'
$settings = Get-Content -LiteralPath $Config -Raw | ConvertFrom-Json
$work = $settings.Work
$target = $settings.Target
$payload = Join-Path $work 'payload'
$backup = Join-Path $work 'backup'
$log = Join-Path $work 'update.log'
$changed = [System.Collections.Generic.List[string]]::new()
$existing = @{}
$parentExited = $false

# Antivirus scanners and indexers can briefly lock freshly written files,
# so a single sharing violation must not fail the whole update or rollback.
function Copy-FileWithRetry([string]$From, [string]$To) {
    for ($attempt = 1; ; $attempt++) {
        try { [IO.File]::Copy($From, $To, $true); return }
        catch {
            if ($attempt -ge 5) { throw }
            Start-Sleep -Milliseconds (200 * $attempt)
        }
    }
}

try {
    if (!(Test-Path -LiteralPath (Join-Path $target 'ImageViewer.exe') -PathType Leaf)) {
        throw 'Application executable was not found.'
    }
    if (!(Test-Path -LiteralPath (Join-Path $payload 'ImageViewer.exe') -PathType Leaf)) {
        throw 'Update executable was not found.'
    }
    # Refuse links in the installation: copying through them could modify files outside it.
    if ((Get-Item -LiteralPath $target).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Linked installation directories are not supported.'
    }
    if (Get-ChildItem -LiteralPath $target -Recurse -Force |
        Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint } |
        Select-Object -First 1) {
        throw 'Linked installation files are not supported.'
    }
    $probe = Join-Path $target ('.update-' + [Guid]::NewGuid().ToString('N'))
    [IO.File]::WriteAllText($probe, '')
    Remove-Item -LiteralPath $probe
    [IO.File]::WriteAllText((Join-Path $work 'ready'), '')
    if ($settings.ProcessId -gt 0) {
        $parent = Get-Process -Id $settings.ProcessId -ErrorAction SilentlyContinue
        if ($parent -and !$parent.WaitForExit(60000)) { throw 'Application did not close within 60 seconds.' }
    }
    $parentExited = $true
    $files = @(Get-ChildItem -LiteralPath $payload -Recurse -File | Sort-Object FullName)
    # Back up all affected files before replacing any of them.
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payload.Length + 1)
        $destination = Join-Path $target $relative
        if (Test-Path -LiteralPath $destination -PathType Container) { throw "A directory conflicts with $relative" }
        $existing[$relative] = Test-Path -LiteralPath $destination -PathType Leaf
        if ($existing[$relative]) {
            $saved = Join-Path $backup $relative
            [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($saved)) | Out-Null
            [IO.File]::Copy($destination, $saved, $false)
        }
    }
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($payload.Length + 1)
        $destination = Join-Path $target $relative
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
        $changed.Add($relative)
        Copy-FileWithRetry $file.FullName $destination
    }
    if (!$settings.NoRestart) {
        Start-Process -FilePath (Join-Path $target 'ImageViewer.exe') -WorkingDirectory $target
    }
    [IO.File]::WriteAllText((Join-Path $work 'success'), '')
} catch {
    $_ | Out-String | Set-Content -LiteralPath $log
    $rollbackFailed = $false
    for ($i = $changed.Count - 1; $i -ge 0; $i--) {
        $relative = $changed[$i]
        $destination = Join-Path $target $relative
        try {
            if ($existing[$relative]) {
                $saved = Join-Path $backup $relative
                try { Copy-FileWithRetry $saved $destination }
                catch {
                    # A failed copy may have left the original intact but still locked.
                    $same = $false
                    try {
                        $same = (Test-Path -LiteralPath $destination -PathType Leaf) -and
                            ((Get-FileHash -LiteralPath $saved).Hash -eq (Get-FileHash -LiteralPath $destination).Hash)
                    } catch { }
                    if (!$same) { throw }
                }
            } elseif (Test-Path -LiteralPath $destination -PathType Leaf) {
                Remove-Item -LiteralPath $destination -Force
            }
        } catch {
            $rollbackFailed = $true
            $_ | Out-String | Add-Content -LiteralPath $log
        }
    }
    if (!$settings.NoRestart -and $parentExited) {
        Add-Type -AssemblyName PresentationFramework
        $message = "Не вдалося оновити програму. Попередні файли збережено або відновлено. Журнал: $log"
        if ($rollbackFailed) { $message = "Не вдалося відновити всі файли. Резервні копії: $backup. Журнал: $log" }
        [System.Windows.MessageBox]::Show($message, 'Image Viewer') | Out-Null
        if (!$rollbackFailed) {
            Start-Process -FilePath (Join-Path $target 'ImageViewer.exe') -WorkingDirectory $target
        }
    }
    exit 1
}
# Keep failed transactions and backups for recovery; successful downloads can be removed.
Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
exit 0