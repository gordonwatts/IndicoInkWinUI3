param([string]$Configuration='Debug', [switch]$Pointer, [switch]$Digitizer, [switch]$TextGestures, [switch]$ExportDialogs, [string]$Executable, [string]$ReviewDirectory, [uri]$PublicConference, [switch]$BrowserLink)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
Add-Type -Path "$PSScriptRoot/SmokePointer.cs"
$null=[SmokePointer]::SetThreadDpiAwarenessContext([IntPtr](-4))
$repo=Split-Path $PSScriptRoot
$app=(Get-ChildItem "$repo/src/IndicoInk/bin/$Configuration" -Recurse -Filter IndicoInk.exe | Select-Object -First 1).FullName
if($Executable){$app=(Resolve-Path $Executable).Path}
$checks=(Get-ChildItem "$repo/tests/CoreChecks/bin/$Configuration" -Recurse -Filter CoreChecks.exe | Select-Object -First 1).FullName
$env:INDICOINK_NATIVE_DATA=Join-Path ([IO.Path]::GetTempPath()) ("IndicoInk-smoke-"+[guid]::NewGuid())
$seedPdf="$PSScriptRoot/Fixtures/multi-page.pdf"
if($ExportDialogs){$seedPdf="$PSScriptRoot/Fixtures/export-edges.pdf"}
$listener=$null
if($BrowserLink){
    $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
    $listener.Start()
    $port=$listener.LocalEndpoint.Port
    $address='http://127.0.0.1:{0:D5}/' -f $port
    # Keep the byte length and PDF cross-reference offsets unchanged.
    $bytes=[IO.File]::ReadAllBytes($seedPdf)
    $pdf=[Text.Encoding]::Latin1.GetString($bytes)
    $linked=$pdf.Replace('http://example.org/help',$address)
    if($linked -eq $pdf -or $linked.Length -ne $pdf.Length){throw 'Expected the fixed-width HTTP test link.'}
    $null=New-Item -ItemType Directory -Force $env:INDICOINK_NATIVE_DATA
    $seedPdf=Join-Path $env:INDICOINK_NATIVE_DATA 'browser-link.pdf'
    [IO.File]::WriteAllBytes($seedPdf,[Text.Encoding]::Latin1.GetBytes($linked))
}
& $checks --seed $env:INDICOINK_NATIVE_DATA $seedPdf
if($LASTEXITCODE){throw "Fixture initialization failed"}
function Open-TestWindow {
    $script:proc=Start-Process $app -PassThru -WindowStyle Hidden
    for($i=0;$i -lt 100;$i++){
        $proc.Refresh()
        if($proc.HasExited){throw "Application exited ($($proc.ExitCode))"}
        if($proc.MainWindowHandle -ne 0){break}
        Start-Sleep -Milliseconds 100
    }
    $script:win=[System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
}
function Find-Control([string]$value,[switch]$ById){
    $property=if($ById){[System.Windows.Automation.AutomationElement]::AutomationIdProperty}else{[System.Windows.Automation.AutomationElement]::NameProperty}
    $condition=[System.Windows.Automation.PropertyCondition]::new($property,$value)
    for($i=0;$i -lt 65;$i++){
        $el=$win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
        if($el){return $el}
        Start-Sleep -Milliseconds 100
    }
    $names=$win.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object {$_.Current.Name} | Where-Object {$_} | Select-Object -First 60
    throw "Missing control '$value'. Visible controls: $($names -join ', ')"
}
function Invoke-Control([string]$name){
    $el=Find-Control $name
    $matches=$win.FindAll([System.Windows.Automation.TreeScope]::Descendants,
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name))
    foreach($match in $matches){
        if($match.Current.ControlType -eq [System.Windows.Automation.ControlType]::Button){
            Invoke-Element $match
            return
        }
    }
    Invoke-Element $el
}
function Invoke-Element($el){
    $pattern=$null
    if($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)){$pattern.Invoke();return}
    if($el.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$pattern)){$pattern.Expand();return}
    if($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)){$pattern.Select();return}
    if($el.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)){$pattern.Toggle();return}
    throw "No activation pattern on $($el.Current.Name) ($($el.Current.ClassName))."
}
function Capture-Review([string]$file){
    if(!$ReviewDirectory){return}
    Add-Type -AssemblyName System.Drawing.Common
    $null=New-Item -ItemType Directory -Force $ReviewDirectory
    $r=$win.Current.BoundingRectangle
    $bitmap=[Drawing.Bitmap]::new([int]$r.Width,[int]$r.Height)
    $graphics=[Drawing.Graphics]::FromImage($bitmap)
    $device=$graphics.GetHdc()
    try {
        if(![SmokePointer]::PrintWindow($proc.MainWindowHandle,$device,2)){throw "Could not capture $file"}
    } finally {$graphics.ReleaseHdc($device);$graphics.Dispose()}
    try {$bitmap.Save((Join-Path $ReviewDirectory "$file.png"),[Drawing.Imaging.ImageFormat]::Png)}
    finally {$bitmap.Dispose()}
}
function Set-TestSize($w,$h){
    [SmokePointer]::Resize($proc.MainWindowHandle,$w,$h)
    Start-Sleep -Milliseconds 450
}
function Assert-Visible($name){
    $el=Find-Control $name
    $r=$el.Current.BoundingRectangle
    $window=$win.Current.BoundingRectangle
    if($el.Current.IsOffscreen -or $r.Width -lt 1 -or $r.Left -lt $window.Left -or $r.Right -gt $window.Right+1){
        throw "$name is outside the visible test window ($r inside $window)."
    }
}
function Open-Deck {
    Invoke-Control 'Open agenda'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'SlideRoll' -ById
}
$talkFile='2026-11-24 - Native test conference - Tracking workshop notes.md'
$eventFile='2026-11-24 - Native test conference notes.md'
function Export-TestTalk([switch]$Event,[switch]$Cancel) {
    $name=if($Event){$eventFile}else{$talkFile}
    if($Event){Invoke-Control 'Conference actions'}
    $command=if($Event){'Export event notes'}else{'Export talk'}
    $saveDialog=[SmokePointer]::CheckSaveDialog($proc.Id,$name,$Cancel.IsPresent)
    Invoke-Control $command
    $saveDialog.GetAwaiter().GetResult() | Out-Null
    $path=Join-Path $env:INDICOINK_NATIVE_DATA $name
    if($Cancel){
        if(Test-Path $path){throw 'Cancel unexpectedly created an export.'}
        return
    }
    for($i=0;$i -lt 100;$i++){if((Test-Path $path) -and (Get-Item $path).Length -gt 1000){break};Start-Sleep -Milliseconds 100}
    if(!(Test-Path $path)){
        $controls=$win.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition)
        $names=$controls | ForEach-Object { $_.Current.Name } | Where-Object {$_} | Select-Object -Last 20
        throw "No export at $path. Visible controls: $($names -join ', ')"
    }
    return [IO.File]::ReadAllText($path)
}
function Close-TestWindow {
    if($proc -and !$proc.HasExited){$null=$proc.CloseMainWindow();if(!$proc.WaitForExit(6500)){Stop-Process -Id $proc.Id}}
}
try {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    Open-TestWindow
    $null=Find-Control 'Open agenda'
    $timer.Stop()
    $proc.Refresh()
    Write-Output ("Library ready {0} ms, working set {1:N1} MiB, private bytes {2:N1} MiB" -f $timer.ElapsedMilliseconds,($proc.WorkingSet64/1MB),($proc.PrivateMemorySize64/1MB))
    if($Digitizer){
        Open-Deck
        Set-TestSize 980 760
        $roll=Find-Control 'SlideRoll' -ById
        $scroll=$roll.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        $pos=$scroll.Current.VerticalScrollPercent
        $bounds=$roll.Current.BoundingRectangle
        $x=[int]($bounds.Left+$bounds.Width*.37)
        $y=[int]($bounds.Top+$bounds.Height*.65)
        $checkHover=[Action]{
            $shortcut=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Ctrl+Z',[System.Windows.Automation.PropertyConditionFlags]::IgnoreCase)
            $owner=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$proc.Id)
            $timer=[Diagnostics.Stopwatch]::StartNew()
            while($timer.ElapsedMilliseconds -lt 2500){
                $windows=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$owner)
                foreach($w in $windows){
                    if($w.FindFirst([System.Windows.Automation.TreeScope]::Subtree,$shortcut)){
                        throw 'Ctrl+Z appeared over the slide while the pen hovered after writing.'
                    }
                }
                Start-Sleep -Milliseconds 100
            }
        }
        [SmokePointer]::DigitizerDrag($proc.MainWindowHandle,$x,$y,$true,$checkHover)
        if([Math]::Abs($scroll.Current.VerticalScrollPercent-$pos) -gt .2){throw 'The pen scrolled the slide.'}
        [SmokePointer]::DigitizerDrag($proc.MainWindowHandle,$x,$y,$false)
        Start-Sleep -Milliseconds 350
        if($scroll.Current.VerticalScrollPercent -le $pos+.2){throw 'The finger swipe did not scroll the slide.'}
        Add-Type -AssemblyName System.Windows.Forms
        $roll.SetFocus()
        foreach($key in 'z','y'){
            if([SmokePointer]::GetForegroundWindow() -ne $proc.MainWindowHandle){throw 'The test window lost keyboard focus.'}
            [System.Windows.Forms.SendKeys]::SendWait("^$key")
            $expected=($key -eq 'y')
            $undo=Find-Control 'Undo'
            for($i=0;$i -lt 20 -and $undo.Current.IsEnabled -ne $expected;$i++){Start-Sleep -Milliseconds 100}
            if($undo.Current.IsEnabled -ne $expected){throw "Ctrl+$key did not update the ink history."}
        }
        Close-TestWindow
        & $checks --verify-pen $env:INDICOINK_NATIVE_DATA
        if($LASTEXITCODE){throw 'Saved pen samples did not match the injected drag.'}
        Write-Output 'PASS pen stroke and hover without the shortcut tooltip, finger scrolling, Ctrl+Z and Ctrl+Y.'
        return
    }
    if($ExportDialogs){
        Open-Deck
        Invoke-Control 'Text'
        Invoke-Control 'Place text on page 1'
        $editor=Find-Control 'Note text on page 1'
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Export dialog check')
        (Find-Control 'Pen').SetFocus()
        $null=Find-Control 'Export dialog check'
        Export-TestTalk -Cancel
        $talkMarkdown=Export-TestTalk
        Invoke-Control 'Back to agenda'
        $conferenceMarkdown=Export-TestTalk -Event
        if ($talkMarkdown -notmatch '### Slide 1' -or $conferenceMarkdown -notmatch '### Slide 1'){throw 'Saved export missing annotation.'}
        Add-Type -AssemblyName System.Drawing.Common
        foreach($markdown in $talkMarkdown,$conferenceMarkdown){
            $data=[regex]::Match($markdown,'data:image/png;base64,([A-Za-z0-9+/=]+)').Groups[1].Value
            $stream=[IO.MemoryStream]::new([Convert]::FromBase64String($data))
            try {
                $image=[Drawing.Bitmap]::new($stream)
                try {
                    if([Math]::Abs($image.Width/$image.Height-16/9) -gt .005){throw "Export distorted the 16:9 slide: $($image.Size)"}
                    $left=$image.GetPixel([int]($image.Width*22/960),[int]($image.Height*36/540))
                    $right=$image.GetPixel([int]($image.Width*938/960),[int]($image.Height*504/540))
                    if($left.R -lt 240 -or $left.G -gt 15 -or $right.B -lt 240 -or $right.R -gt 15){throw "Slide corner markers misplaced in Markdown PNG: $left, $right"}
                } finally {$image.Dispose()}
            } finally {$stream.Dispose()}
        }
        Write-Output 'PASS both embedded PNGs preserve widescreen geometry and the source marks near opposite corners.'
        Write-Output 'PASS Cancel and unchanged talk and conference filename suggestions in Windows.'
        return
    }
    if($TextGestures){
        Open-Deck
        Set-TestSize 1080 800
        Invoke-Control 'Text'
        $paper=(Find-Control 'SlidePage1' -ById).Current.BoundingRectangle
        $roll=(Find-Control 'SlideRoll' -ById).Current.BoundingRectangle
        $x=[int]($paper.Left+$paper.Width*.24)
        $y=[int]($roll.Top+$roll.Height*.35)
        [SmokePointer]::Click($proc.MainWindowHandle,$x,$y)
        $editor=Find-Control 'Note text on page 1'
        if(!$editor.Current.HasKeyboardFocus){throw 'Clicking the page did not focus the note editor.'}
        $bounds=$editor.Current.BoundingRectangle
        if([Math]::Abs($bounds.Left-$x) -gt 12 -or [Math]::Abs($bounds.Top-$y) -gt 12){throw 'The note did not open at the clicked point.'}
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Gesture check')
        function Drag-Handle($label){
            $grip=(Find-Control $label).Current.BoundingRectangle
            [SmokePointer]::Stroke($proc.MainWindowHandle,[int]($grip.Left+$grip.Width/2),[int]($grip.Top+$grip.Height/2))
        }
        Drag-Handle 'Resize note on page 1'
        if($editor.Current.BoundingRectangle.Width -le $bounds.Width+10){throw 'Dragging the resize handle did not widen the editor.'}
        [SmokePointer]::Click($proc.MainWindowHandle,$x-25,$y+24)
        $card=Find-Control 'Gesture check'
        Invoke-Control 'Pen'
        $before=$card.Current.BoundingRectangle
        [SmokePointer]::Click($proc.MainWindowHandle,[int]($before.Left+$before.Width/2),[int]($before.Top+$before.Height/2))
        $editor=Find-Control 'Note text on page 1'
        $bounds=$editor.Current.BoundingRectangle
        Drag-Handle 'Drag note on page 1'
        if($editor.Current.BoundingRectangle.Left -le $bounds.Left+10){throw 'Dragging the move handle did not reposition the editor.'}
        [SmokePointer]::Click($proc.MainWindowHandle,$x-25,$y+24)
        $null=Find-Control 'Gesture check'
        Invoke-Control 'Undo'
        Invoke-Control 'Undo'
        if((Find-Control 'Undo').Current.IsEnabled){throw 'The gestures created extra ink or history entries.'}
        Write-Output 'PASS pointer placement, focus, resize, blur, move in Pen and no stray ink.'
        return
    }
    if($BrowserLink){
        Open-Deck
        Invoke-Control 'Next page'
        $target=Find-Control 'Slide2Link1' -ById
        $accept=$listener.AcceptTcpClientAsync()
        Invoke-Element $target
        Invoke-Control 'Open in browser'
        if(!$accept.Wait(15000)){throw 'The default browser did not reach the local test listener.'}
        $client=$accept.Result
        try {
            $stream=$client.GetStream()
            $stream.ReadTimeout=5000
            $reader=[IO.StreamReader]::new($stream)
            $request=$reader.ReadLine()
            if($request -notmatch '^GET / HTTP/1\.[01]$'){throw "Unexpected browser request: $request"}
            $reply=[Text.Encoding]::ASCII.GetBytes("HTTP/1.1 204 No Content`r`nConnection: close`r`n`r`n")
            $stream.Write($reply,0,$reply.Length)
            Write-Output 'PASS Open in browser delivered the embedded URL to the loopback listener.'
        } finally {$client.Dispose()}
        return
    }
    Set-TestSize 1440 880
    if($PublicConference){
        (Find-Control 'Conference or agenda URL').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($PublicConference.AbsoluteUri)
        Invoke-Control 'Open event'
        $agenda=$null
        for($i=0;$i -lt 10 -and !$agenda;$i++){
            try {$agenda=Find-Control 'Conference day'} catch {if($i -eq 9){throw}}
        }
        Start-Sleep -Milliseconds 750
        Capture-Review 'public-conference'
        if((Find-Control 'Next day').Current.IsEnabled){Invoke-Control 'Next day'}
        Start-Sleep -Milliseconds 500
        $timeline=Find-Control 'DaySchedule' -ById
        $scroll=$timeline.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if($scroll.Current.VerticallyScrollable){$scroll.SetScrollPercent(-1,60)}
        Start-Sleep -Milliseconds 450
        Capture-Review 'public-sessions'
        if($scroll.Current.VerticallyScrollable -and (Find-Control 'Previous day').Current.IsEnabled){
            $expected=$scroll.Current.VerticalScrollPercent
            Invoke-Control 'Previous day'
            Invoke-Control 'Next day'
            function Assert-ReadingPosition {
                $daySchedule=Find-Control 'DaySchedule' -ById
                $restored=$daySchedule.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
                for($i=0;$i -lt 30 -and [Math]::Abs($restored.Current.VerticalScrollPercent-$expected) -gt 3;$i++){Start-Sleep -Milliseconds 100}
                if([Math]::Abs($restored.Current.VerticalScrollPercent-$expected) -gt 3){throw "Agenda lost its scroll position. Expected $expected, got $($restored.Current.VerticalScrollPercent)."}
                return $daySchedule
            }
            $timeline=Assert-ReadingPosition
            Write-Output 'PASS returning to a conference day restores its previous reading position.'
            $visible=$timeline.Current.BoundingRectangle
            $buttons=$timeline.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))
            $notebook=$buttons | Where-Object {
                $_.Current.Name -like 'Open notebook for *' -and $_.Current.BoundingRectangle.Top -gt $visible.Top -and $_.Current.BoundingRectangle.Bottom -lt $visible.Bottom
            } | Select-Object -First 1
            if($notebook){
                Invoke-Element $notebook
                $null=Find-Control 'Talk notebook'
                Invoke-Control 'Back to agenda'
                $null=Assert-ReadingPosition
                Write-Output 'PASS opening a visible talk notebook and returning restores the same agenda position.'
            }
        }
        Set-TestSize 740 800
        Capture-Review 'public-sessions-compact'
        Write-Output "PASS public conference day navigation and responsive timetable."
        return
    }
    Capture-Review 'library'
    Invoke-Control 'Open agenda'
    $null=Find-Control 'Tracking workshop'
    Capture-Review 'conference-wide'
    Invoke-Control 'Bookmark Tracking workshop'
    $null=Find-Control 'Remove bookmark for Tracking workshop'
    Set-TestSize 740 800
    Assert-Visible 'Actions for Open data for the next run'
    Capture-Review 'conference-compact'
    Invoke-Control 'Bookmarks'
    $null=Find-Control 'Tracking workshop'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'Conference day'
    Invoke-Control 'Search'
    $inputBox=Find-Control 'Search talks'
    $inputBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('roundtable')
    $null=Find-Control '1 talk'
    Invoke-Control 'Next-day roundtable'
    $null=Find-Control 'Conference day'
    if((Find-Control 'Next day').Current.IsEnabled){throw 'Search did not select the second conference day.'}
    Invoke-Control 'Previous day'
    Invoke-Control 'Next day'
    $null=Find-Control 'Next-day roundtable'
    Invoke-Control 'Previous day'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'SlideRoll' -ById
    foreach($name in @('Previous page','Next page','Text','Page links','Notebook','Pen color','Fit')){
        Assert-Visible $name
    }
    Capture-Review 'slides-compact'
    $roll=Find-Control 'SlideRoll' -ById
    $viewBefore=$roll.Current.BoundingRectangle
    $scrollPattern=$roll.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    Invoke-Control 'Zoom in'
    for($i=0;$i -lt 30 -and (!$scrollPattern.Current.HorizontallyScrollable -or $scrollPattern.Current.HorizontalViewSize -gt 90);$i++){Start-Sleep -Milliseconds 100}
    $viewAfter=$roll.Current.BoundingRectangle
    if(!$scrollPattern.Current.HorizontallyScrollable -or $scrollPattern.Current.HorizontalViewSize -gt 90 -or [Math]::Abs($viewBefore.Width-$viewAfter.Width) -gt 2 -or [Math]::Abs($viewBefore.Height-$viewAfter.Height) -gt 2){throw 'Zoom did not enlarge the slides inside a stable viewport.'}
    Invoke-Control 'Fit'
    for($i=0;$i -lt 30 -and $scrollPattern.Current.HorizontallyScrollable;$i++){Start-Sleep -Milliseconds 100}
    if($scrollPattern.Current.HorizontallyScrollable){throw 'Fit left horizontal scrolling on the page.'}
    Write-Output 'PASS toolbar zoom enlarges the slide inside the same viewport and Fit restores its width.'
    $target=Find-Control 'Slide1Link1' -ById
    if($Pointer){
        $bounds=$target.Current.BoundingRectangle
        [SmokePointer]::Click($proc.MainWindowHandle,[int]($bounds.Left+$bounds.Width/2),[int]($bounds.Top+$bounds.Height/2))
    } else {Invoke-Element $target}
    $null=Find-Control 'Copy link'
    Invoke-Control 'Open in IndicoInk'
    $null=Find-Control 'Conference day'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'Slide 1 / 3'
    if((Find-Control 'Undo').Current.IsEnabled){throw 'Activating a PDF link recorded an ink stroke.'}
    Invoke-Control 'Next page'
    $null=Find-Control 'Slide 2 / 3'
    $rotated=Find-Control 'Slide2Link1' -ById
    $paper=(Find-Control 'SlidePage2' -ById).Current.BoundingRectangle
    $hit=$rotated.Current.BoundingRectangle
    # The 90-degree cropped fixture maps PDF y to screen x and PDF x to screen y.
    if([Math]::Abs(($hit.Left-$paper.Left)/$paper.Width - (688-36)/720) -gt .015 -or
       [Math]::Abs(($hit.Top-$paper.Top)/$paper.Height - (70-36)/540) -gt .015){
        throw "Rotated link is misplaced. Page $paper, target $hit."
    }
    Invoke-Control 'Slide 2 / 3'
    $pages=Find-Control 'Page navigator'
    $row=$pages.FindFirst([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'1'))
    if(!$row){throw 'First slide missing from the page navigator.'}
    Invoke-Element $row
    $null=Find-Control 'Slide 1 / 3'
    Invoke-Control 'Pen color'
    Invoke-Control 'Red'
    Write-Output 'PASS conference days, inline bookmarks, compact controls, active PDF hotspot and palette.'
    $el=Find-Control 'SlidePage1' -ById
    $r=$el.Current.BoundingRectangle
    if($r.Width -lt 50 -or $r.Height -lt 50){throw "Empty ink surface: $r"}
    if($Pointer){
        [SmokePointer]::Stroke($proc.MainWindowHandle,[int]($r.Left+$r.Width*.4),[int]($r.Top+$r.Height*.25))
    } else {
        Invoke-Control 'Text'
        $placement=Find-Control 'Place text on page 1'
        $surface=$placement.Current.BoundingRectangle
        if([Math]::Abs($surface.Width - $r.Width) -gt 2 -or [Math]::Abs($surface.Height - $r.Height) -gt 2){throw "Text placement does not cover the page ($surface versus $r)."}
        Invoke-Element $placement
        $editor=Find-Control 'Note text on page 1'
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Native export acceptance')
        (Find-Control 'Pen').SetFocus()
        $null=Find-Control 'Native export acceptance'
        Invoke-Control 'Pen'
        Invoke-Control 'Native export acceptance'
        $editor=Find-Control 'Note text on page 1'
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('   ')
        (Find-Control 'Pen').SetFocus()
        Invoke-Control 'Native export acceptance'
        $editor=Find-Control 'Note text on page 1'
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("Edited note`r`nwith a second line")
        if($editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -notmatch 'with a second line'){throw 'The inline editor lost the second line.'}
        Capture-Review 'inline-text-edit'
        (Find-Control 'Pen').SetFocus()
        Invoke-Control 'Undo'
        Invoke-Control 'Redo'
        Invoke-Control 'Delete note on page 1'
        Invoke-Control 'Undo'
    }
    Start-Sleep -Milliseconds 300
    if($Pointer){Invoke-Control 'Undo';Invoke-Control 'Redo'}
    Close-TestWindow
    Open-TestWindow
    Open-Deck
    Export-TestTalk -Cancel
    $markdown=Export-TestTalk
    if($markdown -notmatch '### Slide 1' -or $markdown -notmatch 'data:image/png;base64,iVBOR' -or $markdown -match '### Slide 2'){throw 'Unexpected Markdown content.'}
    Write-Output 'PASS annotate, undo, redo, restart, reopen cached slides and export a single annotated page.'
    Move-Item -LiteralPath (Join-Path $env:INDICOINK_NATIVE_DATA $talkFile) -Destination (Join-Path $env:INDICOINK_NATIVE_DATA 'slides-only.md')
    Invoke-Control 'Notebook'
    Set-TestSize 680 900
    $null=Find-Control 'Reference 1 / 3'
    Capture-Review 'notebook-portrait'
    Invoke-Control 'Text'
    Invoke-Control 'Place text on page 1'
    $field=Find-Control 'Note text on page 1'
    $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('First notebook page')
    (Find-Control 'Pen').SetFocus()
    $null=Find-Control 'Page 1 / 2'
    Invoke-Control 'Next page'
    $null=Find-Control 'Page 2 / 2'
    Invoke-Control 'Next reference slide'
    $null=Find-Control 'Reference 2 / 3'
    Invoke-Control 'Reference slide tools'
    Invoke-Control 'Reference Text'
    Invoke-Control 'Place text on reference slide 2'
    $field=Find-Control 'Note text on reference slide 2'
    $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Annotated from the reference pane')
    (Find-Control 'Pen').SetFocus()
    $null=Find-Control 'Annotated from the reference pane'
    Invoke-Control 'Text'
    Invoke-Control 'Place text on page 2'
    $field=Find-Control 'Note text on page 2'
    $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Native notebook acceptance')
    (Find-Control 'Pen').SetFocus()
    $null=Find-Control 'Native notebook acceptance'
    $null=Find-Control 'Page 2 / 3'
    Close-TestWindow
    Open-TestWindow
    Open-Deck
    Invoke-Control 'Notebook'
    $null=Find-Control 'Page 2 / 3'
    $null=Find-Control 'Reference 2 / 3'
    $combined=Export-TestTalk
    if($combined -notmatch '### Note page 2' -or $combined -notmatch 'Reference slide: 1' -or $combined -notmatch 'Reference slide: 2' -or ([regex]::Matches($combined,'data:image/png;base64,')).Count -ne 4 -or $combined -notmatch '### Slide 2'){throw 'Notebook export lost a page or its slide reference.'}
    Invoke-Control 'Back to agenda'
    $eventMarkdown=Export-TestTalk -Event
    if($eventMarkdown -notmatch '### Note page 2'){throw 'Conference export missing written notes.'}
    Invoke-Control 'Open data for the next run'
    $null=Find-Control 'Page 1 / 1'
    Invoke-Control 'Add note page'
    $null=Find-Control 'Page 2 / 2'
    Invoke-Control 'Back to agenda'
    Invoke-Control 'Annotated'
    $null=Find-Control 'Tracking workshop'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'Conference day'
    Invoke-Control 'Settings'
    $null=Find-Control 'Edit color 1, Black'
    Capture-Review 'settings'
    Write-Output 'PASS automatic notebook growth on two pages, restart, reference slide and combined export.'
} finally {if($listener){$listener.Stop()};Close-TestWindow;Write-Output "Test data: $env:INDICOINK_NATIVE_DATA"}
