# Publishes the committed state of RiftBrief to the folder used by the Start menu shortcut.
# Called by .git/hooks/post-commit and post-merge on main; can also be run by hand.
# Builds in a temp folder first, so a failed build never touches the installed app.
param(
    [string]$Commit = 'HEAD',
    [switch]$Force
)

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$target = Join-Path $repo 'riftbrief\src\RiftBrief.App\bin\Release\net10.0-windows\publish\win-x64-framework-dependent'
$exe = Join-Path $target 'RiftBrief.App.exe'
$stamp = Join-Path $target '.published-tree'
$work = Join-Path ([IO.Path]::GetTempPath()) 'RiftBrief-update'
$log = Join-Path ([IO.Path]::GetTempPath()) 'RiftBrief-update.log'

# Without this, lingering MSBuild nodes keep the console open and git would hang.
$env:MSBUILDDISABLENODEREUSE = '1'

try {
    # Skip commits that change neither the app nor the bundled knowledge files.
    $tree = (& git -C $repo rev-parse "${Commit}:riftbrief" "${Commit}:knowledge") -join ' '
    if ($LASTEXITCODE -ne 0) { throw "Commit '$Commit' not found." }
    if (-not $Force -and (Test-Path $stamp) -and (Get-Content $stamp -Raw).Trim() -eq $tree) {
        Write-Host 'RiftBrief: app is already up to date.'
        exit 0
    }

    Write-Host 'RiftBrief: building new app version...'
    if (Test-Path $work) { Remove-Item $work -Recurse -Force }
    New-Item $work -ItemType Directory | Out-Null
    & git -C $repo archive --format=zip -o "$work\src.zip" $Commit riftbrief knowledge
    if ($LASTEXITCODE -ne 0) { throw 'git archive failed.' }
    Expand-Archive "$work\src.zip" "$work\src"

    # cmd does the redirection: PowerShell 5.1 would treat stderr output as a terminating error.
    $project = "$work\src\riftbrief\src\RiftBrief.App\RiftBrief.App.csproj"
    & cmd /c "dotnet publish `"$project`" -p:PublishProfile=Win64FrameworkDependent -p:PublishDir=`"$work\out/`" -p:UseSharedCompilation=false > `"$log`" 2>&1"
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path "$work\out\RiftBrief.App.exe")) { throw "Build failed, see $log" }

    # Only the installed app is stopped, never a debug instance.
    $running = @(Get-Process 'RiftBrief.App' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $exe })
    if ($running.Count -gt 0) {
        $running | Stop-Process -Force
        $running | Wait-Process -Timeout 10
    }

    try {
        & robocopy "$work\out" $target /E /R:5 /W:1 | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Copying to $target failed (robocopy $LASTEXITCODE)." }
        Set-Content $stamp $tree
    }
    finally {
        # Started through Explorer so the app does not depend on the calling terminal.
        if ($running.Count -gt 0) { & explorer.exe $exe }
    }

    Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
    if ($running.Count -gt 0) { Write-Host 'RiftBrief: app updated and restarted.' }
    else { Write-Host 'RiftBrief: app updated.' }
    exit 0
}
catch {
    Write-Host "RiftBrief: UPDATE FAILED - $($_.Exception.Message)"
    exit 1
}
