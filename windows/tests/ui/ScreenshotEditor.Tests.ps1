<#
.SYNOPSIS
    UI automation regression tests for annotation selection, output resolution and simultaneous screenshot editors.

.DESCRIPTION
    Drives the already-running Tiny Clips app by PID. It opens a screenshot editor, adds an
    unsaved text annotation, captures a second screenshot, and verifies the first editor remains
    open without a discard prompt.
    Run with no screenshot editors open. Also checks live output-resolution metadata on initial
    load, scale/focus return, and padding changes. Reset is a consistency smoke check because it
    retains scale/padding; manually check crop -> reset for changing source dimensions.
    A crop must be undoable as an ordinary edit, keep annotations editable, and reframe from the
    original when Crop is reopened; Select all then Apply removes it.
    Also smoke-checks immediate close after capture and Reset. These timing-sensitive UI checks
    cannot prove late bitmap disposal; closed UIA elements cannot be queried reliably.

    Deterministic Windows debugger regression matrix (run each case with a fresh editor):
    - File-backed open / Reset: pause before GetSoftwareBitmapAsync completes, close the editor
      while the operation is pending, then resume its UI-thread continuation.
    - Captured-frame open / Reset: pause before the Task.Run copy completes, close, then resume.
    - Both paths: pause the SoftwareBitmapSource.SetBitmapAsync completion, close, then resume.
    For each case, after the load task finishes verify controller Bitmap and PreviewSource remain
    null, no ImageChanged or AnnotationsStructureChanged is raised after closure, and the late
    SoftwareBitmap and staged CanvasBitmap (if created) are disposed exactly once. No load-failure
    notification or second Close should occur. Check ImageSizeText.Text is empty and the scale
    button's AutomationProperties.Name remains "Output resolution", including after completion.
    With a redaction preview pending, close before its queued invalidation runs; verify its
    temporary SoftwareBitmap is disposed and AnnotationVisualInvalidated is not raised.
    Controls: repeat each load / Reset without closing; dimensions and preview must populate,
    annotations and background style/image must reset, and output scale/padding must remain unchanged.

    Custom image background native regression matrix:
    - Choose static PNG/JPEG/WebP files with wide/tall dimensions and transparent pixels.
      Fill centers and crops; Fit centers the full image with transparent gaps. Compare the
      preview to Copy and saved PNG/JPEG/WebP at full and reduced output scale.
    - Use padding, square/portrait frames, screenshot alignment, corners and shadows. Move
      the editor between different-DPI displays and zoom; output dimensions must not change.
    - Switch to Solid/Gradient/Transparent and back to Image; the image is retained. Remove
      selects Transparent. Reset clears the background but retains padding/scale/frame settings.
    - Cancel selection or choose corrupt, animated, inaccessible, or >32-megapixel images:
      the prior background survives, errors are visible, and cancellation is not an edit.
    - Delete the original background file after selection: preview and export still work.
    - Pause background decoding or preview SetBitmapAsync, then Reset/close/change style.
      Resume: no late state publication or leaked bitmap/preview, and no cancellation toast.
    - Pause rendering after snapshot capture, then replace/remove the image or close.
      The snapshot retains its original pixels until completion; it never clears newer edits.
    - Crop must not bake the background into screenshot pixels; multiple editors stay isolated.
    - All new controls are reachable by keyboard and named for screen readers in light/dark themes.

.EXAMPLE
    .\ScreenshotEditor.Tests.ps1 -AppPid 12345 -ShotDir .\screenshots
#>
param([Parameter(Mandatory)][int]$AppPid, [string]$ShotDir = ".")
$ErrorActionPreference = 'Continue'
$pass = 0; $fail = 0; $results = @()
New-Item -ItemType Directory -Force -Path $ShotDir | Out-Null

function Test-UI {
    param([string]$Name, [scriptblock]$Script)
    try {
        $output = & $Script 2>&1
        if ($LASTEXITCODE -eq 0) {
            $script:pass++
            $script:results += @{ name = $Name; status = "PASS" }
        }
        else {
            $script:fail++
            $script:results += @{ name = $Name; status = "FAIL"; detail = "$output" }
        }
    }
    catch {
        $script:fail++
        $script:results += @{ name = $Name; status = "FAIL"; detail = "$_" }
    }
}

function Invoke-UI {
    $output = & winapp ui @args
    if ($LASTEXITCODE -ne 0) { throw "winapp ui $args failed (exit $LASTEXITCODE)." }
    $output
}

function Assert-OutputResolution {
    param([string]$ExpectedText)

    if ($ExpectedText) {
        Invoke-UI wait-for "EditorImageSizeText" @firstTarget -p Name --value $ExpectedText -t 5000 | Out-Null
    }
    else {
        Invoke-UI wait-for "EditorImageSizeText" @firstTarget -p Name --value " px" --contains -t 10000 | Out-Null
    }
    $labels = @((Invoke-UI search "EditorImageSizeText" @firstTarget --json | ConvertFrom-Json).matches |
        Where-Object { $_.automationId -eq 'EditorImageSizeText' })
    if ($labels.Count -ne 1 -or $labels[0].name -notmatch '^([1-9]\d*) × ([1-9]\d*) px$') {
        throw "Expected one visible output-dimension label, found: $($labels.name)"
    }
    $expectedName = "Output resolution, $($Matches[1]) by $($Matches[2]) pixels"
    Invoke-UI wait-for "EditorOutputScaleButton" @firstTarget -p Name --value $expectedName -t 5000 | Out-Null
    $labels[0].name
}

function Get-EditorWindows {
    @(winapp ui list-windows -a $AppPid --json 2>$null |
        ConvertFrom-Json |
        Where-Object { $_.title -match 'Edit Screenshot' })
}

# The editor has no Close button; Alt+F4 takes the same path as the title bar's X.
function Close-Editor {
    param([Parameter(Mandatory)][string[]]$Target)
    winapp ui send-keys "alt+f4" @Target --via send-input --allow-system-keys | Out-Null
}

function Wait-EditorCount {
    param([Parameter(Mandatory)][int]$Expected, [int]$TimeoutMs = 10000)
    $deadline = (Get-Date).AddMilliseconds($TimeoutMs)
    do {
        $editors = Get-EditorWindows
        if ($editors.Count -ge $Expected) {
            return $editors
        }

        Start-Sleep -Milliseconds 200
    } while ((Get-Date) -lt $deadline)

    throw "Expected at least $Expected screenshot editor windows, found $($editors.Count)."
}

function Shot($name) {
    winapp ui screenshot -a $AppPid -o (Join-Path $ShotDir "$name.png") 2>$null | Out-Null
}

Test-UI "Start first screenshot capture" {
    winapp ui send-keys "ctrl+shift+5" -a $AppPid --via send-input
}
Test-UI "Capture first screen" {
    winapp ui wait-for "CaptureScreenButton" -a $AppPid -t 5000
    if ($LASTEXITCODE -ne 0) { throw "Capture picker did not open." }
    winapp ui invoke "CaptureScreenButton" -a $AppPid
}
Test-UI "First editor opens" {
    winapp ui wait-for "ScreenshotEditorTitleBar" -a $AppPid -t 10000
}

$first = Get-EditorWindows | Select-Object -First 1
if (-not $first) {
    Write-Host "First screenshot editor window was not found." -ForegroundColor Red
    exit 1
}
$firstTarget = @("-w", "$($first.hwnd)")

function Get-CanvasPoint([double]$x, [double]$y, [int]$offsetX = 0) {
    $canvas = @((Invoke-UI search "OverlayCanvas" @firstTarget --json | ConvertFrom-Json).matches |
        Where-Object automationId -eq "OverlayCanvas")
    if ($canvas.Count -ne 1) { throw "Expected one annotation canvas." }
    "$([Math]::Round($canvas[0].x + $canvas[0].width * $x + $offsetX)),$([Math]::Round($canvas[0].y + $canvas[0].height * $y))"
}

Test-UI "Clean editor keeps edit commands disabled" {
    Invoke-UI wait-for "EditorUndoButton" @firstTarget -p IsEnabled --value False -t 3000 | Out-Null
    Invoke-UI wait-for "EditorResetButton" @firstTarget -p IsEnabled --value False -t 3000 | Out-Null
    Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000 | Out-Null
    Invoke-UI wait-for "EditorDuplicateButton" @firstTarget -p IsEnabled --value False -t 3000 | Out-Null
}

Test-UI "Fit clears the remembered actual-size mode" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    Invoke-UI wait-for "ScreenshotEditorNativeSizeButton" @firstTarget --value "Off" -t 3000 | Out-Null
}
Test-UI "Actual-size zoom can be selected" {
    Invoke-UI invoke "ScreenshotEditorNativeSizeButton" @firstTarget
    Invoke-UI wait-for "ScreenshotEditorNativeSizeButton" @firstTarget --value "On" -t 3000 | Out-Null
}
Shot "actual-size-mode"

Test-UI "Output-resolution name matches visible dimensions with flyout closed" {
    Invoke-UI wait-for "EditorOutputScaleSlider" -a $AppPid --gone -t 3000
    $script:initialOutputResolution = Assert-OutputResolution
}
Test-UI "Scale updates resolution and dismissing flyout restores button focus" {
    # Derive expectations from the live label, not a fixed monitor resolution or DPI.
    $dimensions = $initialOutputResolution -split ' × | px'
    $halfWidth = [Math]::Max(1, [Math]::Round([int]$dimensions[0] / 2.0))
    $halfHeight = [Math]::Max(1, [Math]::Round([int]$dimensions[1] / 2.0))
    $script:scaledOutputResolution = "$halfWidth × $halfHeight px"
    Invoke-UI focus "EditorOutputScaleButton" @firstTarget
    Invoke-UI send-keys "enter" @firstTarget --via send-input
    Invoke-UI wait-for "EditorOutputScaleSlider" -a $AppPid -t 3000
    Invoke-UI set-value "EditorOutputScaleSlider" 50 -a $AppPid
    Invoke-UI focus "EditorOutputScaleSlider" -a $AppPid
    Invoke-UI send-keys "escape" -a $AppPid --via send-input
    Invoke-UI wait-for "EditorOutputScaleSlider" -a $AppPid --gone -t 3000
    Invoke-UI wait-for "EditorOutputScaleButton" @firstTarget -p HasKeyboardFocus --value True -t 3000
    Assert-OutputResolution $scaledOutputResolution | Out-Null
}
Test-UI "Padding updates the output-resolution name" {
    # Padding adds 64 source pixels to each dimension, hence 32 output pixels at 50%.
    $dimensions = $scaledOutputResolution -split ' × | px'
    $script:paddedOutputResolution = "$([int]$dimensions[0] + 32) × $([int]$dimensions[1] + 32) px"
    Invoke-UI invoke "EditorToolBackground" @firstTarget
    Invoke-UI wait-for "EditorPaddingSlider" @firstTarget -t 3000
    Invoke-UI set-value "EditorPaddingSlider" 32 @firstTarget
    Assert-OutputResolution $paddedOutputResolution | Out-Null
}
Test-UI "Removing padding restores scaled output-resolution metadata" {
    Invoke-UI set-value "EditorPaddingSlider" 0 @firstTarget
    Assert-OutputResolution $scaledOutputResolution | Out-Null
}

Test-UI "Crop trims one edge without first drawing a rectangle" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    Invoke-UI invoke "EditorToolCrop" @firstTarget
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value False -t 3000
    Invoke-UI wait-for "OverlayCanvas" @firstTarget -p Name --value "Crop: full image" --contains -t 3000

    # At Fit either the right or bottom edge touches the overlay. A straight drag from
    # that midpoint can only succeed as a resize: a drawn rectangle would have zero area.
    $canvas = @((Invoke-UI search "OverlayCanvas" @firstTarget --json | ConvertFrom-Json).matches |
        Where-Object automationId -eq "OverlayCanvas")[0]
    $dimensions = $initialOutputResolution -split ' × | px'
    $start = if ($canvas.width / $canvas.height -lt [double]$dimensions[0] / [double]$dimensions[1]) {
        Get-CanvasPoint .999 .5
    } else {
        Get-CanvasPoint .5 .999
    }
    Invoke-UI drag $start (Get-CanvasPoint .5 .5) @firstTarget
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value True -t 3000
    Invoke-UI send-keys "escape" @firstTarget --via send-input
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value False -t 3000
    Invoke-UI focus "OverlayCanvas" @firstTarget
    Invoke-UI send-keys "alt+left" @firstTarget --via send-input
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value True -t 3000
    Invoke-UI wait-for "OverlayCanvas" @firstTarget -p Name --value "Crop: $([int]$dimensions[0] - 1) by $($dimensions[1]) pixels" --contains -t 3000
    Invoke-UI send-keys "escape" @firstTarget --via send-input
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value False -t 3000
    Assert-OutputResolution $scaledOutputResolution | Out-Null
}

Test-UI "Crop starts beyond the overlay at Fit and in the zoomed-out viewport" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    try {
        Invoke-UI invoke "EditorToolCrop" @firstTarget
        Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value False -t 3000
        # Start in the narrow Fit margin, not on the overlay itself.
        Invoke-UI drag (Get-CanvasPoint 0 .4 -6) (Get-CanvasPoint 1 .6 6) @firstTarget
        Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value True -t 3000

        Invoke-UI invoke "Zoom out" @firstTarget
        Invoke-UI wait-for "Zoom percentage, 75%" @firstTarget -t 3000
        # Keep this margin-only drag clear of the new top-right resize grip.
        Invoke-UI drag (Get-CanvasPoint 1 .25 6) (Get-CanvasPoint 1 .6 24) @firstTarget
        Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value False -t 3000
        Invoke-UI drag (Get-CanvasPoint 1 .6 24) (Get-CanvasPoint .5 .4) @firstTarget
        Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value True -t 3000
        Invoke-UI send-keys "escape" @firstTarget --via send-input
        Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value False -t 3000
        Assert-OutputResolution $scaledOutputResolution | Out-Null
    }
    finally {
        Invoke-UI invoke "ScreenshotEditorNativeSizeButton" @firstTarget
    }
}

Test-UI "Rectangle gestures edit only their starting target and keep the drawing defaults" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    try {
        function Select-RectangleTool {
            # The first press picks the last shape; pressing the active Shape tool opens its kinds.
            Invoke-UI invoke "EditorToolShape" @firstTarget
            Invoke-UI invoke "EditorToolShape" @firstTarget
            Invoke-UI invoke "EditorShapeRectangle" @firstTarget
            Invoke-UI wait-for "Shape: Rectangle" @firstTarget -t 3000
        }
        Select-RectangleTool
        Invoke-UI set-value "EditorStrokeSlider" 4 @firstTarget
        $canvas = @((Invoke-UI search "OverlayCanvas" @firstTarget --json | ConvertFrom-Json).matches |
            Where-Object automationId -eq "OverlayCanvas")
        if ($canvas.Count -ne 1) { throw "Expected one annotation canvas." }
        function PointAt([double]$x, [double]$y) {
            "$([Math]::Round($canvas[0].x + $canvas[0].width * $x)),$([Math]::Round($canvas[0].y + $canvas[0].height * $y))"
        }
        function Assert-StrokeWidth([int]$width) {
            # WinUI exposes the numeric value in the slider's header, not its ValuePattern.
            Invoke-UI wait-for "Stroke — $width px" --type Text --root "EditorStrokeSlider" @firstTarget -t 3000
        }

        Invoke-UI drag (PointAt .20 .25) (PointAt .40 .45) @firstTarget # A
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
        Invoke-UI wait-for "EditorToolShape" @firstTarget --value On -t 3000
        Invoke-UI set-value "EditorStrokeSlider" 15 @firstTarget
        Invoke-UI drag (PointAt .40 .45) (PointAt .52 .63) @firstTarget # resize A
        Invoke-UI drag (PointAt .48 .56) (PointAt .64 .56) @firstTarget # move from the expanded body

        # A click outside clears selection without adding an annotation or changing tools.
        Invoke-UI click --at (PointAt .12 .52) @firstTarget
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
        Assert-StrokeWidth 4
        Invoke-UI wait-for "EditorToolShape" @firstTarget --value On -t 3000

        Invoke-UI invoke "EditorToolSelect" @firstTarget
        Invoke-UI click --at (PointAt .64 .49) @firstTarget
        Assert-StrokeWidth 15
        Invoke-UI send-keys "escape" @firstTarget --via send-input
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
        Invoke-UI wait-for "ScreenshotEditorTitleBar" @firstTarget -t 3000
        Select-RectangleTool
        Assert-StrokeWidth 4
        Invoke-UI set-value "EditorStrokeSlider" 9 @firstTarget
        Invoke-UI drag (PointAt .12 .52) (PointAt .60 .67) @firstTarget
        Assert-StrokeWidth 9
        Invoke-UI set-value "EditorStrokeSlider" 23 @firstTarget

        # Start C on old A, outside B. Delete C immediately, not A or B.
        Invoke-UI drag (PointAt .57 .36) (PointAt .78 .46) @firstTarget
        Assert-StrokeWidth 9
        Invoke-UI send-keys "delete" @firstTarget --via send-input
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000

        # Read back both items by picking them where they should now be. The first
        # probe is outside A's original bounds and beyond B, so both grips and move matter.
        Invoke-UI invoke "EditorToolSelect" @firstTarget
        Invoke-UI click --at (PointAt .64 .49) @firstTarget
        Assert-StrokeWidth 15
        Invoke-UI invoke "EditorDeleteButton" @firstTarget
        Invoke-UI click --at (PointAt .26 .62) @firstTarget
        Assert-StrokeWidth 23
        Invoke-UI invoke "EditorDeleteButton" @firstTarget
    }
    finally {
        # The next editor's zoom-persistence test expects actual-size mode.
        Invoke-UI invoke "ScreenshotEditorNativeSizeButton" @firstTarget
    }
}

Test-UI "Editing a new emoji changes the sticker, not the next sticker" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    try {
        Invoke-UI invoke "EditorToolEmoji" @firstTarget
        Invoke-UI set-value "EditorCustomEmojiBox" "🚀" @firstTarget
        $firstPoint = Get-CanvasPoint .25 .3
        $awayPoint = Get-CanvasPoint .75 .7
        Invoke-UI click --at $firstPoint @firstTarget
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
        Invoke-UI set-value "EditorCustomEmojiBox" "📌" @firstTarget
        Invoke-UI wait-for "EditorSelectedEmoji" @firstTarget -p Name --value "Selected emoji 📌" -t 3000

        # Left-click elsewhere still places the next emoji without first clearing selection.
        Invoke-UI click --at $awayPoint @firstTarget
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
        Invoke-UI wait-for "EditorSelectedEmoji" @firstTarget -p Name --value "Selected emoji 🚀" -t 3000
        Invoke-UI click --at $awayPoint @firstTarget --right
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
        Invoke-UI wait-for "EditorSelectedEmoji" @firstTarget -p Name --value "Selected emoji 🚀" -t 3000
        Invoke-UI click --at $awayPoint @firstTarget --right
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
        Invoke-UI set-value "EditorCustomEmojiBox" "🎉" @firstTarget
        Invoke-UI click --at $awayPoint @firstTarget
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
        Invoke-UI wait-for "EditorSelectedEmoji" @firstTarget -p Name --value "Selected emoji 🎉" -t 3000
        Invoke-UI invoke "EditorUndoButton" @firstTarget
        Invoke-UI invoke "EditorUndoButton" @firstTarget
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
        Invoke-UI invoke "EditorToolSelect" @firstTarget
        Invoke-UI click --at $firstPoint @firstTarget
        Invoke-UI wait-for "EditorSelectedEmoji" @firstTarget -p Name --value "Selected emoji 📌" -t 3000
        Invoke-UI invoke "EditorDeleteButton" @firstTarget
    }
    finally {
        Invoke-UI invoke "ScreenshotEditorNativeSizeButton" @firstTarget
    }
}

Test-UI "Right-click deselects a badge or pointer without changing left-click placement" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    try {
        $firstPoint = Get-CanvasPoint .25 .3
        $awayPoint = Get-CanvasPoint .75 .7
        foreach ($tool in @("EditorToolCounter", "EditorToolPointer")) {
            Invoke-UI invoke $tool @firstTarget
            Invoke-UI click --at $firstPoint @firstTarget
            Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
            Invoke-UI click --at $awayPoint @firstTarget
            Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
            Invoke-UI click --at $awayPoint @firstTarget --right
            Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
            Invoke-UI click --at $awayPoint @firstTarget
            Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
            Invoke-UI invoke "EditorUndoButton" @firstTarget
            Invoke-UI invoke "EditorUndoButton" @firstTarget
            Invoke-UI invoke "EditorUndoButton" @firstTarget
            Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
        }
    }
    finally {
        Invoke-UI invoke "ScreenshotEditorNativeSizeButton" @firstTarget
    }
}

Test-UI "Select text tool in first editor" {
    winapp ui invoke "EditorToolText" @firstTarget
}
Test-UI "Open text annotation dialog" {
    winapp ui click "Screenshot annotation canvas" @firstTarget
    winapp ui wait-for "TextDialogEntry" -a $AppPid -t 5000
}
Test-UI "Canceled text entry creates no selection" {
    Invoke-UI invoke "Cancel" -a $AppPid
    Invoke-UI wait-for "TextDialogEntry" -a $AppPid --gone -t 3000
    Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
    Invoke-UI click "Screenshot annotation canvas" @firstTarget
    Invoke-UI wait-for "TextDialogEntry" -a $AppPid -t 5000
}
Test-UI "Add unsaved annotation to first editor" {
    winapp ui set-value "TextDialogEntry" "multi-editor regression" -a $AppPid
    winapp ui invoke "OK" -a $AppPid
    winapp ui wait-for "TextDialogEntry" -a $AppPid --gone -t 5000
}

Test-UI "Committed text is selected with Undo, Reset and Delete enabled; Text stays active" {
    Invoke-UI wait-for "EditorUndoButton" @firstTarget -p IsEnabled --value True -t 3000 | Out-Null
    Invoke-UI wait-for "EditorResetButton" @firstTarget -p IsEnabled --value True -t 3000 | Out-Null
    Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000 | Out-Null
    Invoke-UI wait-for "EditorToolText" @firstTarget --value On -t 3000 | Out-Null
    Invoke-UI click "multi-editor regression" @firstTarget --double
    Invoke-UI wait-for "TextDialogEntry" -a $AppPid --value "multi-editor regression" -t 3000
    Invoke-UI invoke "Cancel" -a $AppPid
    Invoke-UI wait-for "TextDialogEntry" -a $AppPid --gone -t 3000
    Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
}

Test-UI "Right-click deselects text without changing left-click placement" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    try {
        $awayPoint = Get-CanvasPoint .2 .25
        Invoke-UI click --at $awayPoint @firstTarget
        Invoke-UI wait-for "TextDialogEntry" -a $AppPid -t 3000
        Invoke-UI invoke "Cancel" -a $AppPid
        Invoke-UI wait-for "TextDialogEntry" -a $AppPid --gone -t 3000
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000
        Invoke-UI click --at $awayPoint @firstTarget --right
        Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000
        Invoke-UI wait-for "TextDialogEntry" -a $AppPid --gone -t 3000
        Invoke-UI click --at $awayPoint @firstTarget
        Invoke-UI wait-for "TextDialogEntry" -a $AppPid -t 3000
        Invoke-UI invoke "Cancel" -a $AppPid
        Invoke-UI wait-for "TextDialogEntry" -a $AppPid --gone -t 3000
    }
    finally {
        Invoke-UI invoke "ScreenshotEditorNativeSizeButton" @firstTarget
    }
}

Test-UI "Delete is enabled only for a selected annotation" {
    Invoke-UI invoke "EditorToolSelect" @firstTarget
    Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000 | Out-Null
    Invoke-UI click "multi-editor regression" @firstTarget
    Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value True -t 3000 | Out-Null
    Invoke-UI invoke "EditorToolText" @firstTarget
    Invoke-UI wait-for "EditorDeleteButton" @firstTarget -p IsEnabled --value False -t 3000 | Out-Null
}

Test-UI "The Duplicate button and Ctrl+D each add one editable copy" {
    Invoke-UI invoke "EditorToolSelect" @firstTarget
    Invoke-UI click "multi-editor regression" @firstTarget
    Invoke-UI wait-for "EditorDuplicateButton" @firstTarget -p IsEnabled --value True -t 3000
    Invoke-UI wait-for "EditorDuplicateButton" @firstTarget -p Name --value "Duplicate annotation" -t 3000
    Invoke-UI invoke "EditorDuplicateButton" @firstTarget
    Invoke-UI focus "OverlayCanvas" @firstTarget
    Invoke-UI send-keys "ctrl+d" @firstTarget --via send-input

    Invoke-UI invoke "EditorUndoButton" @firstTarget
    Invoke-UI invoke "EditorUndoButton" @firstTarget
    Invoke-UI wait-for "multi-editor regression" @firstTarget -t 3000
    Invoke-UI wait-for "EditorDuplicateButton" @firstTarget -p IsEnabled --value False -t 3000
    Invoke-UI invoke "EditorRedoButton" @firstTarget
    Invoke-UI wait-for "EditorDuplicateButton" @firstTarget -p IsEnabled --value True -t 3000
    Invoke-UI invoke "EditorUndoButton" @firstTarget
}

Test-UI "Undo crop restores the full document and editable annotations" {
    $canvasResult = Invoke-UI search "OverlayCanvas" @firstTarget --json | ConvertFrom-Json
    $canvas = @($canvasResult.matches | Where-Object { $_.automationId -eq "OverlayCanvas" })
    if ($canvas.Count -ne 1) {
        throw "Expected one annotation canvas, found $($canvas.Count)."
    }

    $startX = [Math]::Round($canvas[0].x + $canvas[0].width * 0.2)
    $startY = [Math]::Round($canvas[0].y + $canvas[0].height * 0.2)
    $endX = [Math]::Round($canvas[0].x + $canvas[0].width * 0.8)
    $endY = [Math]::Round($canvas[0].y + $canvas[0].height * 0.8)

    Invoke-UI focus "ScreenshotEditorTitleBar" @firstTarget
    Invoke-UI invoke "EditorToolCrop" @firstTarget
    Invoke-UI drag "$startX,$startY" "$endX,$endY" @firstTarget
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -t 3000 | Out-Null
    Invoke-UI invoke "EditorApplyCropButton" @firstTarget

    $deadline = (Get-Date).AddSeconds(5)
    do {
        $croppedResolution = Invoke-UI get-value "EditorImageSizeText" @firstTarget
        if ($croppedResolution -ne $scaledOutputResolution) {
            break
        }
        Start-Sleep -Milliseconds 100
    } while ((Get-Date) -lt $deadline)
    if ($croppedResolution -eq $scaledOutputResolution) {
        throw "Crop did not change the screenshot dimensions."
    }

    Invoke-UI invoke "EditorUndoButton" @firstTarget
    Invoke-UI wait-for "EditorImageSizeText" @firstTarget -p Name --value $scaledOutputResolution -t 5000 | Out-Null
    Assert-OutputResolution $scaledOutputResolution | Out-Null
    $annotationResult = Invoke-UI search "multi-editor regression" @firstTarget --json | ConvertFrom-Json
    $annotations = @($annotationResult.matches | Where-Object { $_.name -eq "multi-editor regression" })
    if ($annotations.Count -ne 1) {
        throw "Crop undo did not restore the editable annotation."
    }
}

Test-UI "Reopening Crop reframes from the original and Select all removes the crop" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    Invoke-UI invoke "EditorToolCrop" @firstTarget
    Invoke-UI drag (Get-CanvasPoint .2 .2) (Get-CanvasPoint .8 .8) @firstTarget
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value True -t 3000 | Out-Null
    Invoke-UI invoke "EditorApplyCropButton" @firstTarget
    # Apply returns to Select; the label is still an annotation, not flattened pixels.
    Invoke-UI wait-for "EditorToolSelect" @firstTarget -p IsChecked --value True -t 3000 | Out-Null
    $croppedResolution = Invoke-UI get-value "EditorImageSizeText" @firstTarget
    if ($croppedResolution -eq $scaledOutputResolution) { throw "Crop did not change the output size." }

    # The handles start on the applied crop: nothing to apply until they change.
    Invoke-UI invoke "EditorToolCrop" @firstTarget
    Invoke-UI wait-for "OverlayCanvas" @firstTarget -p Name --value "applied" --contains -t 5000 | Out-Null
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value False -t 3000 | Out-Null
    Assert-OutputResolution $croppedResolution | Out-Null
    Invoke-UI invoke "EditorSelectAllCropButton" @firstTarget
    Invoke-UI wait-for "EditorApplyCropButton" @firstTarget -p IsEnabled --value True -t 3000 | Out-Null
    # A draft is not output: Copy and Save still use the applied crop.
    Assert-OutputResolution $croppedResolution | Out-Null
    Invoke-UI invoke "EditorApplyCropButton" @firstTarget
    Assert-OutputResolution $scaledOutputResolution | Out-Null

    # Removing the crop is one step; the next Undo reverses the crop itself.
    Invoke-UI invoke "EditorUndoButton" @firstTarget
    Assert-OutputResolution $croppedResolution | Out-Null
    Invoke-UI invoke "EditorUndoButton" @firstTarget
    Assert-OutputResolution $scaledOutputResolution | Out-Null
    $annotations = @((Invoke-UI search "multi-editor regression" @firstTarget --json | ConvertFrom-Json).matches |
        Where-Object { $_.name -eq "multi-editor regression" })
    if ($annotations.Count -ne 1) { throw "Reframing lost the editable annotation." }
}

Test-UI "Alt+F4 dismisses the background picker before discard confirmation" {
    # The background controls only show while the Background tool is active.
    Invoke-UI invoke "EditorToolBackground" @firstTarget
    Invoke-UI wait-for "EditorBgStyleCombo" @firstTarget -t 3000 | Out-Null
    Invoke-UI invoke "EditorBgStyleCombo" @firstTarget
    Invoke-UI send-keys "down" @firstTarget --via send-input
    Invoke-UI send-keys "enter" @firstTarget --via send-input
    Invoke-UI wait-for "EditorCustomSolidBgColorButton" @firstTarget -t 3000 | Out-Null
    Invoke-UI invoke "EditorCustomSolidBgColorButton" @firstTarget
    Invoke-UI wait-for "EditorBackgroundColorDialog" @firstTarget -t 3000 | Out-Null
    Invoke-UI send-keys "alt+f4" @firstTarget --via send-input --allow-system-keys
    Invoke-UI wait-for "EditorBackgroundColorDialog" @firstTarget --gone -t 3000 | Out-Null
    Invoke-UI wait-for "EditorCloseConfirmationDialog" @firstTarget -t 5000 | Out-Null
    Invoke-UI invoke "Cancel" @firstTarget
    Invoke-UI wait-for "EditorCloseConfirmationDialog" @firstTarget --gone -t 3000 | Out-Null
    Invoke-UI wait-for "ScreenshotEditorTitleBar" @firstTarget -t 3000 | Out-Null
}

Test-UI "Start second screenshot capture" {
    winapp ui send-keys "ctrl+shift+5" -a $AppPid --via send-input
}
Test-UI "Capture second screen" {
    winapp ui wait-for "CaptureScreenButton" -a $AppPid -t 5000
    if ($LASTEXITCODE -ne 0) { throw "Capture picker did not reopen." }
    winapp ui invoke "CaptureScreenButton" -a $AppPid
}
Test-UI "Second editor opens" {
    [void](Wait-EditorCount -Expected 2)
}

$nativeSizeEditor = @(Get-EditorWindows | Where-Object { $_.hwnd -ne $first.hwnd })
if ($nativeSizeEditor.Count -eq 1) {
    $nativeSizeTarget = @("-w", "$($nativeSizeEditor[0].hwnd)")
    Test-UI "New editor remembers actual-size mode" {
        Invoke-UI wait-for "ScreenshotEditorNativeSizeButton" @nativeSizeTarget --value "On" -t 5000 | Out-Null
    }
}
else {
    $fail++
    $results += @{
        name = "New editor remembers actual-size mode"
        status = "FAIL"
        detail = "Expected one second editor, found $($nativeSizeEditor.Count)"
    }
}

Test-UI "Fit returns the preference to its default mode" {
    Invoke-UI invoke "Fit screenshot to viewport" @firstTarget
    Invoke-UI wait-for "ScreenshotEditorNativeSizeButton" @firstTarget --value "Off" -t 3000 | Out-Null
}

$editors = Get-EditorWindows
if ($editors.Count -eq 2) {
    $pass++
    $results += @{ name = "Both screenshot editors remain open"; status = "PASS" }
}
else {
    $fail++
    $results += @{
        name = "Both screenshot editors remain open"
        status = "FAIL"
        detail = "Expected 2 editor windows, found $($editors.Count)"
    }
}

Test-UI "First editor remains available" {
    winapp ui wait-for "ScreenshotEditorTitleBar" @firstTarget -t 3000
}
Test-UI "No discard prompt from second capture" {
    winapp ui wait-for "Discard changes?" -a $AppPid --gone -t 1000
}
Shot "multiple-editors"

Test-UI "Immediate Reset then close does not reopen the clean second editor" {
    $second = @(Get-EditorWindows | Where-Object { $_.hwnd -ne $first.hwnd })
    if ($second.Count -ne 1) { throw "Expected one clean second editor." }
    $secondTarget = @("-w", "$($second[0].hwnd)")
    Invoke-UI wait-for "EditorResetButton" @secondTarget -p IsEnabled --value False -t 3000 | Out-Null
    Close-Editor $secondTarget
    Invoke-UI wait-for "ScreenshotEditorTitleBar" @secondTarget --gone -t 5000
    Start-Sleep -Milliseconds 1000
    if (@(Get-EditorWindows).Count -ne 1) { throw "Only the first editor should remain." }
    Invoke-UI wait-for "ScreenshotEditorTitleBar" @firstTarget -t 3000
}

# Reset and close each editor so the test leaves the running app usable.
foreach ($editor in @(Get-EditorWindows)) {
    $target = @("-w", "$($editor.hwnd)")
    $reset = Invoke-UI get-property "EditorResetButton" @target -p IsEnabled --json | ConvertFrom-Json
    if ($reset.properties.IsEnabled -eq "True") {
        Invoke-UI invoke "EditorResetButton" @target
    }
    Start-Sleep -Milliseconds 500
    if ($editor.hwnd -eq $first.hwnd) {
        Test-UI "Reset clears the background and preserves output-resolution metadata" {
            Assert-OutputResolution $scaledOutputResolution | Out-Null
            Invoke-UI wait-for "EditorCustomSolidBgColorButton" @target --gone -t 5000 | Out-Null
            Invoke-UI wait-for "EditorGradientDirectionSlider" @target --gone -t 3000 | Out-Null
            Invoke-UI wait-for "EditorChooseBackgroundImageButton" @target --gone -t 3000 | Out-Null
        }
    }
    Close-Editor $target
}
Test-UI "Screenshot editors close" {
    winapp ui wait-for "ScreenshotEditorTitleBar" -a $AppPid --gone -t 5000
}

Test-UI "Immediate close after captured-frame editor opens leaves no editor" {
    Invoke-UI send-keys "ctrl+shift+5" -a $AppPid --via send-input
    Invoke-UI wait-for "CaptureScreenButton" -a $AppPid -t 5000
    Invoke-UI invoke "CaptureScreenButton" -a $AppPid
    $capturedEditor = @(Wait-EditorCount -Expected 1)
    $captureTarget = @("-w", "$($capturedEditor[0].hwnd)")
    Close-Editor $captureTarget
    Invoke-UI wait-for "ScreenshotEditorTitleBar" -a $AppPid --gone -t 5000
    Start-Sleep -Milliseconds 1000
    if (@(Get-EditorWindows).Count -ne 0) { throw "A closed capture editor reappeared." }
    if (-not (Get-Process -Id $AppPid -ErrorAction SilentlyContinue)) { throw "Tiny Clips exited." }
}

Write-Host "`nPassed: $pass | Failed: $fail"
$results | Where-Object { $_.status -eq "FAIL" } |
    ForEach-Object { Write-Host "  FAIL: $($_.name) - $($_.detail)" -ForegroundColor Red }
$results | ConvertTo-Json | Out-File (Join-Path $ShotDir "test-results.json")
if ($fail -gt 0) { exit 1 } else { exit 0 }
