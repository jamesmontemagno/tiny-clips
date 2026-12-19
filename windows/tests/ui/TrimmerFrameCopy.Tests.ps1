<#
.SYNOPSIS
    Copies and exports the displayed video or GIF frame and compares the resulting pixels.
.DESCRIPTION
    Run on Windows with an isolated test app/profile and a synthetic MP4 or GIF already open
    and paused in its editor. SourcePath must be that file's path. ExportDirectory
    must be the configured screenshot save directory. This changes the test clipboard
    and exports one PNG, which is retained for inspection. No source is deleted.
    Run at multiple timestamps with a numbered/color-coded fixture; separately check
    Narrator, high contrast, scaling, close/delete races and clipboard contention.
    For GIFs, test a panned 1:1 crop and a smaller Fitted preview. Supply the expected
    image dimensions, not the viewport size. With -CloseGifAfterCopy the test closes
    the GIF editor without saving edits and checks the clipboard instead of exporting.
.EXAMPLE
    .\TrimmerFrameCopy.Tests.ps1 -AppPid 12345 -SourcePath C:\Tests\frames.mp4 -ExportDirectory C:\Tests\Captures -ExpectedWidth 640 -ExpectedHeight 360
#>
param(
    [Parameter(Mandatory)][int]$AppPid,
    [Parameter(Mandatory)][string]$SourcePath,
    [Parameter(Mandatory)][string]$ExportDirectory,
    [Parameter(Mandatory)][ValidateRange(1, 65535)][int]$ExpectedWidth,
    [Parameter(Mandatory)][ValidateRange(1, 65535)][int]$ExpectedHeight,
    [switch]$CloseGifAfterCopy
)
$ErrorActionPreference = 'Stop'
if ([Threading.Thread]::CurrentThread.ApartmentState -ne 'STA') {
    throw 'Run this clipboard check with powershell.exe -STA.'
}
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes

function Invoke-UI {
    & winapp ui @args
    if ($LASTEXITCODE -ne 0) { throw "winapp ui failed: $args" }
}

$SourcePath = (Resolve-Path -LiteralPath $SourcePath).Path
$editor = if ([IO.Path]::GetExtension($SourcePath) -eq '.gif') { 'Gif' } else { 'Video' }
if ($CloseGifAfterCopy -and $editor -ne 'Gif') { throw '-CloseGifAfterCopy requires a GIF.' }
$title = if ($editor -eq 'Gif') { 'Edit GIF' } else { 'Trim Video' }
$ExportDirectory = (Resolve-Path -LiteralPath $ExportDirectory).Path
$sourceHash = (Get-FileHash -LiteralPath $SourcePath).Hash
$before = @(Get-ChildItem -LiteralPath $ExportDirectory -File | Select-Object -ExpandProperty FullName)
$windows = @(Invoke-UI list-windows -a $AppPid --json | ConvertFrom-Json |
    Where-Object { $_.title -match $title })
if ($windows.Count -ne 1) { throw "Open exactly one paused $editor editor with the test source." }
$target = @('-w', "$($windows[0].hwnd)")
$root = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$windows[0].hwnd)

function Find-Control([string]$id) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $id)
    $element = $root.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $condition)
    if ($null -eq $element) {
        # Open menu flyouts are hosted in a popup outside the window subtree.
        $inApp = [System.Windows.Automation.AndCondition]::new($condition,
            [System.Windows.Automation.PropertyCondition]::new(
                [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $AppPid))
        $element = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst(
            [System.Windows.Automation.TreeScope]::Descendants, $inApp)
    }
    if ($null -eq $element) { throw "Missing control: $id" }
    return $element
}

function Get-FrameAction([string]$action) {
    $id = "${editor}${action}FrameButton"
    if ($editor -eq 'Gif') { return Find-Control $id }
    $menu = Find-Control 'VideoFrameMenuButton'
    $menu.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $deadline = (Get-Date).AddSeconds(5)
    do {
        Start-Sleep -Milliseconds 100
        try { return Find-Control $id } catch { }
    } while ((Get-Date) -lt $deadline)
    throw "Frame menu did not show $id."
}

function Read-Controls {
    # Covers the trim bar's accessible values, audio choice and playback state.
    $elements = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.Condition]::TrueCondition)
    @(
        (Find-Control "${editor}TrimBar").Current.Name
        if ($editor -eq 'Gif') { (Find-Control 'GifResultSummary').Current.Name }
        foreach ($element in $elements) {
            $range = $null
            $toggle = $null
            $selection = $null
            if ($element.TryGetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern, [ref]$range)) {
                "$($element.Current.AutomationId)|$($element.Current.Name)|$($range.Current.Value)"
            }
            if ($element.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$toggle)) {
                "$($element.Current.AutomationId)|$($element.Current.Name)|$($toggle.Current.ToggleState)"
            }
            if ($element.TryGetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern, [ref]$selection)) {
                "$($element.Current.AutomationId)|$(@($selection.Current.GetSelection() | ForEach-Object { $_.Current.Name }) -join ',')"
            }
        }
    ) -join "`n"
}

$play = Find-Control "${editor}PlayToggle"
$playPattern = $play.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
if ($playPattern.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::Off) {
    throw 'Pause at a known fixture frame before running this check.'
}
$controlsBefore = Read-Controls
$copy = Get-FrameAction 'Copy'
if (-not $copy.Current.IsEnabled -or $copy.Current.IsOffscreen) { throw 'Copy Frame is not ready/visible.' }
if ($copy.Current.Name -ne 'Copy current frame to clipboard') { throw 'Copy Frame has an unexpected accessible name.' }
[System.Windows.Forms.Clipboard]::Clear()
$copy.SetFocus()
Invoke-UI send-keys 'enter' @target --via send-input | Out-Null
$deadline = (Get-Date).AddSeconds(15)
do {
    $status = (Find-Control "${editor}TrimmerStatus").Current.Name
    if ($status -like '*Frame copied to clipboard.') { break }
    if ($status -like '*Could not*' -or $status -like '*clipboard is busy*') { throw $status }
    Start-Sleep -Milliseconds 100
} while ((Get-Date) -lt $deadline)
if ($status -notlike '*Frame copied to clipboard.') { throw "Copy did not complete: $status" }
if ((Read-Controls) -ne $controlsBefore) { throw 'Copy changed the selection, preview or output.' }
if ($CloseGifAfterCopy) {
    $root.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    Invoke-UI wait-for 'GifTrimmerTitleBar' -a $AppPid --gone -t 5000 | Out-Null
}
if (-not [System.Windows.Forms.Clipboard]::ContainsImage()) { throw 'Clipboard has no image.' }
if ([System.Windows.Forms.Clipboard]::ContainsFileDropList()) { throw 'Copy unexpectedly published a file.' }
$afterCopy = @(Get-ChildItem -LiteralPath $ExportDirectory -File | Select-Object -ExpandProperty FullName)
if (@(Compare-Object -ReferenceObject (@('sentinel') + $before) -DifferenceObject (@('sentinel') + $afterCopy)).Count -ne 0) {
    throw 'Copy created or removed a file.'
}
if ((Get-FileHash -LiteralPath $SourcePath).Hash -ne $sourceHash) { throw 'Copy modified the source.' }

$clipboard = [System.Windows.Forms.Clipboard]::GetImage()
$saved = $null
try {
    if ($clipboard.Width -ne $ExpectedWidth -or $clipboard.Height -ne $ExpectedHeight) {
        throw 'Copied dimensions do not match the known source fixture resolution.'
    }
    if ($CloseGifAfterCopy) {
        Write-Output 'PASS: GIF frame remained on the clipboard after close without saving a file.'
        return
    }
    $export = Get-FrameAction 'Export'
    $export.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $deadline = (Get-Date).AddSeconds(15)
    do {
        $newFiles = @(Get-ChildItem -LiteralPath $ExportDirectory -Filter '*.png' -File |
            Where-Object { $_.FullName -notin $before })
        if ($newFiles.Count -eq 1 -and (Find-Control "${editor}PlayToggle").Current.IsEnabled) { break }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    if ($newFiles.Count -ne 1) { throw 'Expected exactly one exported PNG.' }
    $saved = [System.Drawing.Bitmap]::new($newFiles[0].FullName)
    if ($clipboard.Width -ne $saved.Width -or $clipboard.Height -ne $saved.Height) {
        throw 'Copied/exported dimensions differ.'
    }
    for ($y = 0; $y -lt $saved.Height; $y++) {
        for ($x = 0; $x -lt $saved.Width; $x++) {
            if ($clipboard.GetPixel($x, $y).ToArgb() -ne $saved.GetPixel($x, $y).ToArgb()) {
                throw "Copied/exported pixel differs at $x,$y."
            }
        }
    }
    Invoke-UI wait-for "${editor}TrimmerTitleBar" @target -t 3000 | Out-Null
    if ((Get-FileHash -LiteralPath $SourcePath).Hash -ne $sourceHash) { throw 'Export modified the source.' }
    Write-Output "PASS: keyboard Copy Frame preserved editor/source, created no file, and matched PNG pixels: $($newFiles[0].FullName)"
}
finally {
    if ($saved) { $saved.Dispose() }
    if ($clipboard) { $clipboard.Dispose() }
}
