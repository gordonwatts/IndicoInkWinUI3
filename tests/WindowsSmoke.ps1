param([string]$Configuration='Debug', [switch]$Pointer, [switch]$Digitizer, [switch]$TextGestures, [switch]$ExportDialogs, [string]$Executable, [string]$ReviewDirectory, [uri]$PublicConference, [switch]$BrowserLink, [switch]$LongNavigator, [switch]$KeyboardNavigator, [switch]$ListPosition, [switch]$DownloadRetry, [switch]$McpSettings)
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
$seedMode='--seed'
if($ListPosition){$seedMode='--seed-list'}
if($LongNavigator -or $KeyboardNavigator -or $DownloadRetry){
    $null=New-Item -ItemType Directory -Force $env:INDICOINK_NATIVE_DATA
    foreach($assembly in Get-ChildItem (Split-Path $app) -Filter 'UglyToad.PdfPig*.dll'){
        [void][Reflection.Assembly]::LoadFrom($assembly.FullName)
    }
    $doc=[UglyToad.PdfPig.Writer.PdfDocumentBuilder]::new()
    for($i=0;$i -lt 96;$i++){$null=$doc.AddPage(720,540)}
    $seedPdf=Join-Path $env:INDICOINK_NATIVE_DATA 'long-deck.pdf'
    [IO.File]::WriteAllBytes($seedPdf,$doc.Build())
    $doc.Dispose()
    $seedMode='--seed-navigator'
    if($LongNavigator -or $DownloadRetry){
        $listener=[Net.Sockets.TcpListener]::new([Net.IPAddress]::Loopback,0)
        $listener.Start()
        $env:INDICOINK_TEST_DECK="http://127.0.0.1:$($listener.LocalEndpoint.Port)/supplement.pdf"
    }
}
& $checks $seedMode $env:INDICOINK_NATIVE_DATA $seedPdf
if($LASTEXITCODE){throw "Fixture initialization failed"}
function Open-TestWindow {
    $style=if($KeyboardNavigator -or $DownloadRetry){'Normal'}else{'Hidden'}
    $script:proc=Start-Process $app -PassThru -WindowStyle $style
    for($i=0;$i -lt 100;$i++){
        $proc.Refresh()
        if($proc.HasExited){throw "Application exited ($($proc.ExitCode))"}
        if($proc.MainWindowHandle -ne 0){break}
        Start-Sleep -Milliseconds 100
    }
    $script:win=[System.Windows.Automation.AutomationElement]::FromHandle($proc.MainWindowHandle)
}
function Find-Control([string]$value,[switch]$ById,[switch]$Button){
    $property=if($ById){[System.Windows.Automation.AutomationElement]::AutomationIdProperty}else{[System.Windows.Automation.AutomationElement]::NameProperty}
    $condition=[System.Windows.Automation.PropertyCondition]::new($property,$value)
    if($Button){
        # A visible tooltip can have the same name and different bounds.
        $condition=[System.Windows.Automation.AndCondition]::new($condition,
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))
    }
    for($i=0;$i -lt 65;$i++){
        $el=$win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
        if($el){return $el}
        Start-Sleep -Milliseconds 100
    }
    $names=@($win.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition) | ForEach-Object {$_.Current.Name} | Where-Object {$_})
    $visible=if($names.Count -gt 80){@($names | Select-Object -First 60)+@($names | Select-Object -Last 20)}else{$names}
    throw "Missing control '$value' at $((Get-PSCallStack | Select-Object -Skip 1 -First 1).Location). Visible controls: $($visible -join ', ')"
}
function Invoke-Control([string]$name){
    $el=Find-Control $name
    if($el.Current.ControlType -eq [System.Windows.Automation.ControlType]::Text){
        # A talk's label may appear just before its enclosing button.
        $el=Find-Control $name -Button
    }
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
function Invoke-SavedNote([string]$name){
    # The enclosing scroll viewer can inherit the name before its button
    # is available, particularly just after cancelling an edit.
    $condition=[System.Windows.Automation.AndCondition]::new(
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name),
        [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))
    for($i=0;$i -lt 50;$i++){
        $button=$win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
        if($button){Invoke-Element $button;return}
        Start-Sleep -Milliseconds 100
    }
    throw "Saved note button unavailable: $name"
}
function Send-EmptyEditKey($key){
    Add-Type -AssemblyName System.Windows.Forms
    [Microsoft.VisualBasic.Interaction]::AppActivate($proc.Id)
    $editor=Find-Control 'Note text on page 1'
    $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('')
    $editor.SetFocus()
    if([SmokePointer]::GetForegroundWindow() -ne $proc.MainWindowHandle -or !$editor.Current.HasKeyboardFocus){
        throw 'The test note lost keyboard focus.'
    }
    [System.Windows.Forms.SendKeys]::SendWait($key)
    $condition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Note text on page 1')
    for($i=0;$i -lt 50;$i++){
        if(!$win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)){return}
        Start-Sleep -Milliseconds 100
    }
    throw "Note editor stayed open after $key."
}
function Invoke-Element($el){
    # Filter changes can temporarily disable paging until the next UI pass.
    for($i=0;$i -lt 25 -and !$el.Current.IsEnabled;$i++){Start-Sleep -Milliseconds 100}
    if(!$el.Current.IsEnabled){throw "Control stayed disabled: $($el.Current.Name)"}
    $pattern=$null
    if($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern,[ref]$pattern)){$pattern.Invoke();return}
    if($el.TryGetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern,[ref]$pattern)){$pattern.Expand();return}
    if($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern,[ref]$pattern)){$pattern.Select();return}
    if($el.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern,[ref]$pattern)){$pattern.Toggle();return}
    throw "No activation pattern on $($el.Current.Name) ($($el.Current.ClassName))."
}
function Capture-Review([string]$file){
    if(!$ReviewDirectory){return}
    Start-Sleep -Milliseconds 450 # Let WinUI finish its navigation and selection transitions.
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
    # Use the same logical layout widths across Windows display scales.
    $scale=[SmokePointer]::GetDpiForWindow($proc.MainWindowHandle)/96.0
    [SmokePointer]::Resize($proc.MainWindowHandle,[int]($w*$scale),[int]($h*$scale))
    Start-Sleep -Milliseconds 450
}
function Assert-Visible($name){
    # UI Automation can expose a new control before the next layout pass.
    for($i=0;$i -lt 25;$i++){
        $el=Find-Control $name
        $r=$el.Current.BoundingRectangle
        $window=$win.Current.BoundingRectangle
        if(!$el.Current.IsOffscreen -and $r.Width -ge 1 -and $r.Left -ge $window.Left -and $r.Right -le $window.Right+1){return}
        Start-Sleep -Milliseconds 100
    }
    throw "$name is outside the visible test window ($r inside $window)."
}
function Open-Deck {
    Invoke-Control 'Open agenda for Native test conference'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'SlideRoll' -ById
}
$talkFile='2026-11-24 - Native test conference - Tracking workshop notes.md'
$eventFile='2026-11-24 - Native test conference notes.md'
function Export-TestTalk([switch]$Event,[switch]$Cancel) {
    $name=if($Event){$eventFile}else{$talkFile}
    if($Event){Invoke-Control 'Conference actions'}
    $command=if($Event){'Export event notes…'}else{'Export talk notes…'}
    $saveDialog=[SmokePointer]::CheckSaveDialog($proc.Id,$name,$Cancel.IsPresent)
    Invoke-Control $command
    if($Event){Invoke-Control 'Export'}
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
    Assert-Visible 'Open folder'
    return [IO.File]::ReadAllText($path)
}
function Close-TestWindow {
    if($proc -and !$proc.HasExited){
        $null=$proc.CloseMainWindow()
        if(!$proc.WaitForExit(6500) -and !$proc.HasExited){Stop-Process -InputObject $proc -ErrorAction SilentlyContinue}
    }
}
try {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    if($McpSettings){
        # Only the test window inherits the fixture profile and empty CLI search path.
        $config=New-Item -ItemType Directory -Path (Join-Path $env:INDICOINK_NATIVE_DATA 'MCP clients')
        $codex=Join-Path $config 'config.toml'
        $claude=Join-Path $config '.claude.json'
        $entry="[mcp_servers.indicoink]`ncommand = 'C:\Moved folder\IndicoInk.Mcp.exe'"
        $claudeEntry='{"mcpServers":{"indicoink":{"command":"IndicoInk.Mcp.exe"}}}'
        $hasServer=Test-Path (Join-Path (Split-Path $app) 'Mcp/IndicoInk.Mcp.exe')
        if(!$hasServer){
            Set-Content $codex $entry
            Set-Content $claude $claudeEntry
        }
        $saved=$env:CODEX_HOME,$env:CLAUDE_CONFIG_DIR,$env:PATH
        try {
            $env:CODEX_HOME=$env:CLAUDE_CONFIG_DIR=$env:PATH=$config.FullName
            Open-TestWindow
        } finally { $env:CODEX_HOME,$env:CLAUDE_CONFIG_DIR,$env:PATH=$saved }
        $null=Find-Control 'Open agenda for Native test conference'
        $open=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Open Navigation')
        if($win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$open)){Invoke-Control 'Open Navigation'}
        Invoke-Control 'Settings'
        if($hasServer){
            foreach($client in 'Codex','Claude Code'){
                $file,$contents=if($client -eq 'Codex'){$codex,$entry}else{$claude,$claudeEntry}
                Invoke-Control "Install MCP server for $client"
                $null=Find-Control "Connect $client to IndicoInk?"
                $null=Find-Control "$client will be able to list your conferences, read and export your notes and slides, and add conferences using your saved credentials."
                $null=Find-Control 'This access applies to all projects under your Windows account, even when IndicoInk is closed. To revoke access, choose Remove in Settings → MCP server and restart the client.'
                $null=Find-Control 'Connect' -Button
                Invoke-Control 'Cancel'
                Start-Sleep -Milliseconds 500
                if(Test-Path $file){throw "Cancel changed the $client registration."}
                Invoke-Control "Install MCP server for $client"
                $null=Find-Control "Connect $client to IndicoInk?"
                # Simulate external registration while the dialog is open. No real CLI is on PATH.
                Set-Content $file $contents
                Invoke-Control 'Connect'
                $null=Find-Control "Remove MCP server from $client"
            }
            Write-Output 'PASS MCP client disclosures, cancellation and recheck before registration.'
        }
        function Start-McpRemoval($client){
            Invoke-Control "Remove MCP server from $client"
            $null=Find-Control "Remove MCP server from ${client}?"
            Start-Sleep -Milliseconds 300
        }
        Start-McpRemoval 'Codex'
        Invoke-Control 'Cancel'
        Start-Sleep -Milliseconds 500
        Start-McpRemoval 'Codex'
        Invoke-Control 'Remove'
        $null=Find-Control 'Install codex.exe on PATH and restart IndicoInk.'
        if((Get-Content -Raw $codex).Trim() -ne $entry){throw 'Missing CLI or cancellation changed the registration.'}
        Start-McpRemoval 'Codex'
        Set-Content $codex $entry.Replace('IndicoInk.Mcp.exe','other.exe')
        Invoke-Control 'Remove'
        $null=Find-Control 'Another server uses the name indicoink.'
        Start-McpRemoval 'Claude Code'
        Set-Content $claude '{}'
        Invoke-Control 'Remove'
        if(!(Find-Control 'Install MCP server for Claude Code').Current.IsEnabled){throw 'Install stayed disabled after external removal.'}
        Write-Output 'PASS MCP removal cancellation, missing CLI, changed registration and external removal.'
        return
    }
    Open-TestWindow
    $null=Find-Control 'Open agenda for Native test conference'
    $timer.Stop()
    $proc.Refresh()
    Write-Output ("Library ready {0} ms, working set {1:N1} MiB, private bytes {2:N1} MiB" -f $timer.ElapsedMilliseconds,($proc.WorkingSet64/1MB),($proc.PrivateMemorySize64/1MB))
    if($ListPosition){
        Set-TestSize 1120 810
        Invoke-Control 'Open agenda for Native test conference'
        $null=Find-Control 'Conference day'
        foreach($width in 740,1120){
            Set-TestSize $width 720
            $track=(Find-Control 'Scroll day schedule').Current.BoundingRectangle
            $schedule=(Find-Control 'DaySchedule' -ById).Current.BoundingRectangle
            if($track.IsEmpty -or $track.Left -le $schedule.Right){throw "Agenda scrollbar overlaps schedule at width $width."}
        }
        Set-TestSize 1120 810
        foreach($section in 'Search','Bookmarks','Annotated'){
            Invoke-Control $section
            $list=Find-Control 'TalkList' -ById
            $scroll=$list.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
            for($i=0;$i -lt 40 -and !$scroll.Current.VerticallyScrollable;$i++){Start-Sleep -Milliseconds 100}
            $scroll.SetScrollPercent(-1,63)
            Start-Sleep -Milliseconds 800
            $bounds=$list.Current.BoundingRectangle
            $buttons=$list.FindAll([System.Windows.Automation.TreeScope]::Descendants,
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Button))
            $action=$buttons | Where-Object {
                $_.Current.Name -like 'Actions for List test *' -and !$_.Current.IsOffscreen -and
                $_.Current.BoundingRectangle.Top -gt $bounds.Top -and $_.Current.BoundingRectangle.Bottom -lt $bounds.Bottom
            } | Select-Object -First 1
            if(!$action -or $scroll.Current.VerticalScrollPercent -lt 50){throw "Could not scroll into $section."}
            $name=$action.Current.Name
            $top=$action.Current.BoundingRectangle.Top
            Invoke-Element $action
            # The same text appears on cards. Invoke only the flyout item.
            $condition=[System.Windows.Automation.AndCondition]::new(
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Open notebook'),
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::MenuItem))
            for($i=0;$i -lt 40;$i++){
                $menu=$win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$condition)
                if($menu){break}
                Start-Sleep -Milliseconds 100
            }
            if(!$menu){throw 'Missing Open notebook menu item.'}
            Invoke-Element $menu
            Invoke-Control ("Back to " + $section.ToLowerInvariant())
            $null=Find-Control 'TalkList' -ById
            Start-Sleep -Milliseconds 900
            $restored=Find-Control $name
            if($restored.Current.IsOffscreen -or [Math]::Abs($restored.Current.BoundingRectangle.Top-$top) -gt 10){
                throw "$section lost the position of $name after opening its notebook."
            }
            Write-Output "PASS $section restored $name after the notebook action."
        }
        return
    }
    if($LongNavigator -or $KeyboardNavigator -or $DownloadRetry){
        function Send-TestKey($key){
            if([SmokePointer]::GetForegroundWindow() -ne $proc.MainWindowHandle){throw "Test window lost keyboard focus before $key. No key was sent."}
            [System.Windows.Forms.SendKeys]::SendWait($key)
            Start-Sleep -Milliseconds 80
        }
        function Tab-To($name){
            for($i=0;$i -lt 100;$i++){
                if([System.Windows.Automation.AutomationElement]::FocusedElement.Current.Name -eq $name){return}
                Send-TestKey '{TAB}'
            }
            throw "Could not reach $name using Tab."
        }
        if($DownloadRetry){
            Add-Type -AssemblyName System.Windows.Forms
            [Microsoft.VisualBasic.Interaction]::AppActivate($proc.Id)
            Set-TestSize 579 405
            Invoke-Control 'Open agenda for Native test conference'
            Invoke-Control 'Conference actions'
            $request=$listener.AcceptTcpClientAsync()
            Invoke-Control 'Download talks'
            $null=Find-Control 'Download' -Button
            # Escape dismisses the dialog without invoking the background operation's Cancel.
            Send-TestKey '{ESC}'
            if($request.Wait(300)){throw 'Cancelled download contacted the server.'}
            Invoke-Control 'Conference actions'
            Invoke-Control 'Download talks'
            Invoke-Control 'Download'
            foreach($attempt in 1,2){
                if(!$request.Wait(5000)){throw "Download attempt $attempt never started."}
                $client=$request.Result
                try {
                    $stream=$client.GetStream()
                    $stream.ReadTimeout=5000
                    $reader=[IO.StreamReader]::new($stream)
                    while($reader.ReadLine()){}
                    # Fail immediately the first time, then hold the retry for the wait overlay.
                    if($attempt -eq 2){Assert-Visible 'Cancel operation'}
                    $stream.Write([Text.Encoding]::ASCII.GetBytes("HTTP/1.1 503 Unavailable`r`nContent-Length: 0`r`nConnection: close`r`n`r`n"))
                } finally {$client.Dispose()}
                $null=Find-Control 'Retry failed'
                Start-Sleep -Milliseconds 900 # The delayed overlay must not steal focus.
                foreach($key in '{TAB}','+{TAB}'){
                    Send-TestKey $key
                    $focus=[System.Windows.Automation.AutomationElement]::FocusedElement.Current.Name
                    if($focus -notin 'Retry failed','Close'){throw "Dialog lost keyboard focus to '$focus'."}
                }
                if($attempt -eq 1){
                    Tab-To 'Retry failed'
                    $request=$listener.AcceptTcpClientAsync()
                    Send-TestKey '{ENTER}'
                } else {
                    Send-TestKey '{ESC}'
                    $null=Find-Control 'Tracking workshop'
                }
            }
            Write-Output 'PASS download failure dialog keeps keyboard focus and Enter retries the failed deck.'
            return
        }
        if($KeyboardNavigator){
            Add-Type -AssemblyName System.Windows.Forms
            [Microsoft.VisualBasic.Interaction]::AppActivate($proc.Id)
            (Find-Control 'Open agenda for Native test conference').SetFocus()
            for($i=0;$i -lt 20 -and [SmokePointer]::GetForegroundWindow() -ne $proc.MainWindowHandle;$i++){Start-Sleep -Milliseconds 100}
            Send-TestKey '{ENTER}'
            $null=Find-Control 'Conference day'
            Tab-To 'Tracking workshop'
            Send-TestKey '{ENTER}'
        } else {Open-Deck}
        $null=Find-Control 'Slide 1 / 96'
        if($LongNavigator){
            $numbers=Find-Control 'SlideNumbers' -ById
            function Read-SlideItem($list,$name){
                $list.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
                    [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,$name))
            }
            $null=Find-Control 'Show builds · 2 hidden'
            if(Read-SlideItem $numbers 'Slide 20'){throw 'Hidden build appeared in slide numbers.'}
            Invoke-Control 'Show builds · 2 hidden'
            $null=Find-Control 'Show builds · 0 hidden'
            # Toggling builds rebuilds the items. Wait for new containers to be laid out.
            for($attempt=0;$attempt -lt 50;$attempt++){
                $first=Read-SlideItem $numbers 'Slide 1, annotated'
                $middle=Read-SlideItem $numbers 'Slide 20'
                if($first -and $middle -and !$first.Current.BoundingRectangle.IsEmpty -and
                    $middle.Current.BoundingRectangle.Top -gt $first.Current.BoundingRectangle.Top){break}
                Start-Sleep -Milliseconds 100
            }
            if($attempt -eq 50){throw 'Slide numbers did not wrap.'}
            Capture-Review 'wrapped-numbers'
            Invoke-Element $middle
            Start-Sleep -Milliseconds 1000
            $null=Find-Control 'Slide 20 / 96'
            Assert-Visible 'Slide tools and navigation'
            Add-Type -AssemblyName System.Windows.Forms
            [Microsoft.VisualBasic.Interaction]::AppActivate($proc.Id)
            foreach($from in 20,21){
                $to=41-$from
                Invoke-Control 'Slide tools and navigation'
                if($from -eq 20){Invoke-Control 'Show builds · 0 hidden'}
                $builds=Find-Control 'Show builds · 1 hidden'
                if($builds.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off'){
                    throw "Selecting slide $from revealed all builds."
                }
                if(Read-SlideItem $numbers "Slide $to"){throw "Build $to was not collapsed."}
                Invoke-Control "Slide $from / 96"
                $pageNumber=Find-Control 'Page number'
                $pageNumber.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue($to)
                $null=Find-Control "Slide $to / 96"
                Send-TestKey '{ESC}'
            }
            Assert-Visible 'Full screen'
            Invoke-Control 'Full screen'
            $null=Find-Control 'Exit full screen'
            Start-Sleep -Milliseconds 450
            $viewport=(Find-Control 'SlideRoll' -ById).Current.BoundingRectangle
            $screen=$win.Current.BoundingRectangle
            foreach($edge in 'Left','Right','Top','Bottom'){
                if([Math]::Abs($viewport.$edge-$screen.$edge) -gt 2){throw "Fullscreen $edge mismatch: $viewport inside $screen"}
            }
            Capture-Review 'fullscreen'
            Invoke-Control 'Full screen slide tools'
            foreach($control in 'Undo','Fit','Slide 20 / 96','Page links'){Assert-Visible $control}
            Invoke-Control 'Full screen slide tools'
            Add-Type -AssemblyName System.Windows.Forms
            [Microsoft.VisualBasic.Interaction]::AppActivate($proc.Id)
            (Find-Control 'SlideRoll' -ById).SetFocus()
            Send-TestKey '{ESC}'
            Start-Sleep -Milliseconds 450
            Assert-Visible 'Talk actions'
            $null=Find-Control 'Slide 20 / 96'
            Invoke-Control 'Slide tools and navigation'
            Capture-Review 'reader-tools'
            Invoke-Control 'Zoom in'
            Start-Sleep -Milliseconds 350
            $null=Find-Control 'Slide 20 / 96'
            Invoke-Control 'Fit'
            Start-Sleep -Milliseconds 350
            $null=Find-Control 'Slide 20 / 96'
            Write-Output 'PASS wrapped navigation, zoom and Fit on slide 20.'
        }
        if($KeyboardNavigator){Tab-To 'Show only annotated slides';Send-TestKey ' '}
        else {Invoke-Control 'Show only annotated slides'}
        $marks=Find-Control 'SlideNumbers' -ById
        $last=$marks.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Slide 96, annotated'))
        if(!$last){throw 'Last annotated slide is missing.'}
        if($KeyboardNavigator){
            # Tab onto the selected item within this list, then activate the second annotation.
            for($i=0;$i -lt 100;$i++){
                $focus=[System.Windows.Automation.AutomationElement]::FocusedElement
                if($marks.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.Condition]::TrueCondition) -contains $focus){break}
                Send-TestKey '{TAB}'
            }
            Send-TestKey '{RIGHT}'
            Send-TestKey ' '
        } else {Invoke-Element $last}
        $null=Find-Control 'Slide 96 / 96'
        # With only two visible pages, the last page can start well before 99% scroll.
        $roll=Find-Control 'SlideRoll' -ById
        $destination=Find-Control 'SlidePage96' -ById
        for($i=0;$i -lt 50;$i++){
            $visible=$destination.Current.BoundingRectangle
            $viewport=$roll.Current.BoundingRectangle
            if(!$visible.IsEmpty -and $visible.Height -gt 0 -and $visible.Top -ge $viewport.Top-2 -and
                ($visible.Top -le $viewport.Top+2 -or $visible.Bottom -le $viewport.Bottom+2)){break}
            Start-Sleep -Milliseconds 100
        }
        if($i -eq 50){throw 'The animated jump did not reach the final slide.'}
        Capture-Review 'long-deck-last-slide'
        foreach($name in 'Pen','Text','Eraser','Pan','Pen color','Pen thickness'){Assert-Visible $name}
        if($KeyboardNavigator){Tab-To 'Back to agenda';Send-TestKey '{ENTER}'} else {Invoke-Control 'Back to agenda'}
        # The title and deck picker are also present while the reader drains its saves.
        $null=Find-Control 'Conference day'
        $null=Find-Control 'Tracking workshop'
        if($LongNavigator){
            $cancelled=$listener.AcceptTcpClientAsync()
            Invoke-Control 'Choose slide deck for Tracking workshop'
            Invoke-Control 'Supplementary slides'
            if(!$cancelled.Wait(5000)){throw 'Cancellation fixture did not start.'}
            try {
                $stream=$cancelled.Result.GetStream()
                $stream.Write([Text.Encoding]::ASCII.GetBytes("HTTP/1.1 200 OK`r`nConnection: close`r`n`r`n"))
                $stream.Write([byte[]]::new(131072))
                $unknown=Find-Control 'OperationActivity' -ById
                if($unknown.Current.Name -notmatch 'MB' -or $unknown.Current.Name -match ' of '){throw 'Incorrect unknown-size feedback.'}
                $barCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Slide download progress')
                if($win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$barCondition)){throw 'Unexpected download bar for unknown size.'}
                Invoke-Control 'Cancel operation'
                $null=Find-Control 'Operation canceled.'
                $null=Find-Control 'Tracking workshop'
            } finally {$cancelled.Result.Dispose()}
            Invoke-Control 'Actions for Tracking workshop'
            Invoke-Control 'Materials and details'
            Assert-Visible 'Default deck · Conference slides   ·   Available offline'
            Invoke-Control 'Set as default'
            Assert-Visible 'Default deck · Supplementary slides'
            Invoke-Control '‹ Back to Agenda'
            $accept=$listener.AcceptTcpClientAsync()
            Invoke-Control 'Tracking workshop'
            if(!$accept.Wait(5000)){throw 'The selected deck did not start downloading.'}
            $client=$accept.Result
            try {
                $notice=Find-Control 'OperationActivity' -ById
                if($notice.Current.IsOffscreen -or $notice.Current.Name -notmatch 'Supplementary slides'){throw 'Missing visible slide download notice.'}
                Capture-Review 'download-feedback'
                $stream=$client.GetStream()
                $stream.ReadTimeout=5000
                $request=[IO.StreamReader]::new($stream)
                while($request.ReadLine()){} # Consume the request headers before closing the connection.
                $pdf=[IO.File]::ReadAllBytes("$PSScriptRoot/Fixtures/multi-page.pdf")
                $reply=[Text.Encoding]::ASCII.GetBytes("HTTP/1.1 200 OK`r`nContent-Type: application/pdf`r`nContent-Length: $($pdf.Length)`r`nConnection: close`r`n`r`n")
                $stream.Write($reply)
                $half=[int][Math]::Floor($pdf.Length/2)
                $stream.Write($pdf,0,$half)
                $bar=Find-Control 'Slide download progress'
                $range=$bar.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).Current
                if($range.Value -lt .49 -or $range.Value -gt .51 -or $notice.Current.Name -notmatch ' of '){throw 'Expected a half-full progress bar and both amounts.'}
                $stream.Write($pdf,$half,$pdf.Length-$half)
            } finally {$client.Dispose()}
            $null=Find-Control 'No slides to show'
            if($win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$barCondition)){throw 'Download bar survived opening.'}
            $null=Find-Control 'No annotated slides yet.'
            Invoke-Control 'Show all slides'
            $null=Find-Control 'Slide 1 / 3'
            Invoke-Control 'Choose slide deck for Tracking workshop'
            Invoke-Control 'Conference slides'
            $null=Find-Control 'Slide 96 / 96'
            Invoke-Control 'Back to agenda'
            $null=Find-Control 'Conference day'
            Invoke-Control 'Tracking workshop'
            $null=Find-Control 'Slide 1 / 3'
            Invoke-Control 'Back to agenda'
            $null=Find-Control 'Conference day'
            Invoke-Control 'Choose slide deck for Tracking workshop'
            Invoke-Control 'Conference slides'
            $null=Find-Control 'Slide 96 / 96'
            Invoke-Control 'Choose slide deck for Tracking workshop'
            $null=Find-Control 'Default deck · Supplementary slides'
            Invoke-Control 'Set as default'
            Invoke-Control 'Back to agenda'
            $null=Find-Control 'Conference day'
            Invoke-Control 'Tracking workshop'
            $null=Find-Control 'Slide 96 / 96'
            Write-Output 'PASS deck browsing preserves the default, explicit changes persist, delayed download feedback and saved reading position.'
        }
        Write-Output 'PASS navigation to the last annotated slide in a 96-page deck and return to agenda.'
        return
    }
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
            $shortcut=[System.Windows.Automation.OrCondition]::new(
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Ctrl+Z',[System.Windows.Automation.PropertyConditionFlags]::IgnoreCase),
                [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Alt+L',[System.Windows.Automation.PropertyConditionFlags]::IgnoreCase))
            $owner=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$proc.Id)
            $timer=[Diagnostics.Stopwatch]::StartNew()
            while($timer.ElapsedMilliseconds -lt 2500){
                $windows=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,$owner)
                foreach($w in $windows){
                    if($w.FindFirst([System.Windows.Automation.TreeScope]::Subtree,$shortcut)){
                        throw 'A pane or window shortcut tooltip appeared over the slide.'
                    }
                }
                Start-Sleep -Milliseconds 100
            }
        }
        Add-Type -AssemblyName System.Windows.Forms
        $previousCursor=[System.Windows.Forms.Cursor]::Position
        try {
            [System.Windows.Forms.Cursor]::Position=[Drawing.Point]::new($x,$y)
            $checkHover.Invoke()
        } finally {[System.Windows.Forms.Cursor]::Position=$previousCursor}
        $eraser=(Find-Control 'Eraser').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $penTool=(Find-Control 'Pen').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        [SmokePointer]::HoverEraser($proc.MainWindowHandle,$x,$y,[Action[bool]]{
            param($erasing)
            for($i=0;$i -lt 30;$i++){
                if(($eraser.Current.ToggleState -eq 'On') -eq $erasing -and ($penTool.Current.ToggleState -eq 'On') -ne $erasing){return}
                Start-Sleep -Milliseconds 50
            }
            throw "Unexpected tool indicator during pen hover (erasing=$erasing)."
        })
        [SmokePointer]::DigitizerDrag($proc.MainWindowHandle,$x,$y,$true,$checkHover)
        if([Math]::Abs($scroll.Current.VerticalScrollPercent-$pos) -gt .2){throw 'The pen scrolled the slide.'}
        Invoke-Control 'Text'
        [SmokePointer]::DigitizerDrag($proc.MainWindowHandle,$x,$y,$false)
        Start-Sleep -Milliseconds 350
        if($scroll.Current.VerticalScrollPercent -le $pos+.2){throw 'The finger swipe did not scroll the slide.'}
        $editorCondition=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Note text on page 1')
        if($win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$editorCondition)){throw 'A swipe in Text opened a note.'}
        Invoke-Control 'Pen'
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
        if($talkMarkdown -match '### Note page'){throw 'An empty notebook was exported.'}
        Invoke-Control 'Back to agenda'
        Invoke-Control 'Conference actions'
        Invoke-Control 'Export event notes…'
        $null=Find-Control 'Export' -Button
        Invoke-Control 'Cancel'
        Start-Sleep -Milliseconds 400
        if(Test-Path (Join-Path $env:INDICOINK_NATIVE_DATA $eventFile)){throw 'Cancelled selection wrote an export.'}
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
        Close-TestWindow
        Rename-Item -LiteralPath (Join-Path $env:INDICOINK_NATIVE_DATA $eventFile) -NewName 'with-slide.md'
        Rename-Item -LiteralPath (Join-Path $env:INDICOINK_NATIVE_DATA 'decks') -NewName 'unavailable'
        Open-TestWindow
        Invoke-Control 'Open agenda for Native test conference'
        $recovered=Export-TestTalk -Event
        if($recovered -notmatch 'Original PDF unavailable' -or $recovered -notmatch '!\[Slide 1\]\(data:image/png;base64,'){
            throw 'Expected an annotations-only image and a missing original warning.'
        }
        Write-Output 'PASS desktop recovers annotations with a warning when the PDF is unavailable.'
        return
    }
    if($TextGestures){
        Open-Deck
        Set-TestSize 1080 800
        Invoke-Control 'Text'
        $paper=(Find-Control 'SlidePage1' -ById).Current.BoundingRectangle
        $roll=(Find-Control 'SlideRoll' -ById).Current.BoundingRectangle
        # Use blank paper, away from the PDF link in the upper left.
        $x=[int]($paper.Left+$paper.Width*.55)
        $y=[int]($paper.Top+$paper.Height*.32)
        $link=(Find-Control 'Slide1Link1' -ById).Current.BoundingRectangle
        if($link.Contains([double]$x,[double]$y)){throw 'Text placement fixture overlaps a PDF link.'}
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
        for($i=0;$i -lt 10 -and $editor.Current.BoundingRectangle.Width -le $bounds.Width+10;$i++){Start-Sleep -Milliseconds 50}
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
        Invoke-Control 'Text'
        $viewport=Find-Control 'SlideRoll' -ById
        $scroll=$viewport.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        $page=Find-Control 'SlidePage1' -ById
        for($i=0;$i -lt 15 -and $page.Current.BoundingRectangle.Bottom -gt $viewport.Current.BoundingRectangle.Bottom-8;$i++){
            $scroll.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount,[System.Windows.Automation.ScrollAmount]::SmallIncrement)
            Start-Sleep -Milliseconds 120
        }
        $paper=$page.Current.BoundingRectangle
        [SmokePointer]::Click($proc.MainWindowHandle,[int]($paper.Right-48),[int]($paper.Bottom-32))
        $editor=Find-Control 'Note text on page 1'
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue(("Long line near the corner`r`n"*70)+'End')
        Start-Sleep -Milliseconds 300
        $paper=$page.Current.BoundingRectangle
        foreach($label in 'Note text','Done note','Cancel note','Resize note'){
            $bounds=(Find-Control "$label on page 1").Current.BoundingRectangle
            if($bounds.IsEmpty -or $bounds.Right -gt $paper.Right+2 -or $bounds.Bottom -gt $paper.Bottom+2 -or
                $bounds.Left -lt $paper.Left-2 -or $bounds.Top -lt $paper.Top-2){throw "$label outside paper at lower right. Bounds $bounds, paper $paper, viewport $($viewport.Current.BoundingRectangle)"}
        }
        Invoke-Control 'Cancel note on page 1'
        if((Find-Control 'Undo').Current.IsEnabled){throw 'Cancelling an oversized note created a history entry.'}
        Write-Output 'PASS edge placement, oversized editor controls, cancel, resize, blur, move in Pen and no stray ink.'
        return
    }
    if($BrowserLink){
        Open-Deck
        Invoke-Control 'Next page'
        $target=Find-Control 'Slide2Link1' -ById
        $accept=$listener.AcceptTcpClientAsync()
        Invoke-Element $target
        $null=Find-Control ("Destination · 127.0.0.1:" + $port)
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
        $open=Find-Control 'Open event'
        for($i=0;$i -lt 30 -and !$open.Current.IsEnabled;$i++){Start-Sleep -Milliseconds 100}
        Invoke-Element $open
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
    $addressPattern=[System.Windows.Automation.ValuePattern]::Pattern
    (Find-Control 'Conference or agenda URL').GetCurrentPattern($addressPattern).SetValue('invalid')
    $null=Find-Control 'Enter an HTTPS address or a local loopback URL without embedded credentials.'
    if((Find-Control 'Open event').Current.IsEnabled){throw 'Invalid address enabled Open event.'}
    $draft='https://example.org/workshop'
    (Find-Control 'Conference or agenda URL').GetCurrentPattern($addressPattern).SetValue($draft)
    Invoke-Control 'Settings'
    $null=Find-Control 'Open data folder'
    $obsolete=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Import from Electron')
    if($win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$obsolete)){throw 'Settings still offers Electron import.'}
    Invoke-Control 'Library'
    if((Find-Control 'Conference or agenda URL').GetCurrentPattern($addressPattern).Current.Value -ne $draft -or
        !(Find-Control 'Open event').Current.IsEnabled){throw 'Valid address lost across Settings.'}
    Invoke-Control 'Open agenda for Native test conference'
    $null=Find-Control 'Tracking workshop'
    Capture-Review 'conference-wide'
    Invoke-Control 'Bookmark Tracking workshop'
    $null=Find-Control 'Remove bookmark for Tracking workshop'
    Set-TestSize 740 800
    $star=(Find-Control 'Remove bookmark for Tracking workshop').Current.BoundingRectangle
    $notebookButton=(Find-Control 'Open notebook for Tracking workshop').Current.BoundingRectangle
    $more=(Find-Control 'Actions for Tracking workshop').Current.BoundingRectangle
    if($star.Right -ge $notebookButton.Left -or $notebookButton.Right -ge $more.Left){
        throw 'Adjacent talk controls have no gap in the compact agenda.'
    }
    Assert-Visible 'Computing  ·  Hall A'
    Assert-Visible '10:00–11:00'
    # Compact mode stacks parallel sessions vertically. Scroll the later
    # session into view before checking that its actions fit horizontally.
    $timeline=(Find-Control 'DaySchedule' -ById).GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
    $later=Find-Control 'Actions for Open data for the next run'
    for($i=0;$i -lt 20 -and $timeline.Current.VerticallyScrollable -and
        ($later.Current.IsOffscreen -or $later.Current.BoundingRectangle.IsEmpty);$i++){
        $timeline.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount,[System.Windows.Automation.ScrollAmount]::SmallIncrement)
        Start-Sleep -Milliseconds 100
    }
    Assert-Visible 'Actions for Open data for the next run'
    if($timeline.Current.VerticallyScrollable){$timeline.SetScrollPercent(-1,0)}
    Capture-Review 'conference-compact'
    Invoke-Control 'Bookmarks'
    Invoke-Control 'Actions for Tracking workshop'
    Invoke-Control 'Open notebook'
    Invoke-Control 'Back to bookmarks'
    $null=Find-Control 'Tracking workshop'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'Conference day'
    Invoke-Control 'Search'
    $inputBox=Find-Control 'Search talks'
    $inputBox.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('roundtable')
    $null=Find-Control '1 talk'
    Invoke-Control 'Next-day roundtable'
    $null=Find-Control 'SlideRoll' -ById
    Invoke-Control 'Back to search'
    $null=Find-Control '1 talk'
    Invoke-Control 'Agenda'
    Invoke-Control 'Next day'
    $null=Find-Control 'Next-day roundtable'
    Invoke-Control 'Previous day'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'SlideRoll' -ById
    foreach($name in @('Previous page','Next page','Text','Page links','Notebook','Pen color','Fit')){
        Assert-Visible $name
    }
    Capture-Review 'slides-compact'
    foreach($width in 1200,740){
        Set-TestSize $width 800
        foreach($tool in 'Text','Eraser','Pan','Pen'){
            Invoke-Control $tool
            $color=switch($tool){'Text'{'Text note color'} 'Pen'{'Pen color'} default{'Annotation color'}}
            $boxes=@{}
            foreach($name in 'Back to agenda','Slide tools and navigation','Notebook','Export talk notes…','Talk actions','Pen','Text','Eraser','Pan',$color,'Pen thickness'){
                $box=(Find-Control $name -Button).Current.BoundingRectangle
                $boxes[$name]=$box
                $anchor=if($width -eq 740 -and $boxes.ContainsKey('Pen')){$boxes['Pen']}else{$boxes['Back to agenda']}
                if($box.IsEmpty -or [Math]::Abs($box.Top-$anchor.Top) -gt 2 -or [Math]::Abs($box.Bottom-$anchor.Bottom) -gt 2){
                    Capture-Review "misaligned-$width"
                    throw "Misaligned $name at width $width with $tool selected. Bounds $box vs $anchor."
                }
            }
            foreach($name in 'Back to agenda','Talk actions','Text','Eraser','Pan'){
                if([Math]::Abs($boxes[$name].Width-$boxes['Pen'].Width) -gt 2){throw "Unexpected icon width for $name."}
            }
            if([Math]::Abs($boxes[$color].Width-$boxes['Pen thickness'].Width) -gt 2){throw 'Pen menu widths differ.'}
            foreach($name in 'Pen','Text','Eraser','Pan',$color,'Pen thickness'){
                if([Math]::Abs($boxes[$name].Height-$boxes['Notebook'].Height) -gt 2){throw "$name and Notebook differ in height at width $width."}
            }
        }
    }
    $all=Find-Control 'SlideNumbers' -ById
    $number=$all.FindFirst([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Slide 2'))
    if(!$number){throw 'Missing slide 2 in the persistent navigator.'}
    Invoke-Element $number
    $null=Find-Control 'Slide 2 / 3'
    # Wait for the animated jump to settle before changing the slide list.
    Start-Sleep -Milliseconds 750
    $null=Find-Control 'Slide 2 / 3'
    Invoke-Control 'Show only annotated slides'
    $null=Find-Control 'No annotated slides yet.'
    Invoke-Control 'Show only annotated slides'
    # Wait for the empty roll to finish reflowing before checking its destination.
    Start-Sleep -Milliseconds 450
    $null=Find-Control 'Slide 2 / 3'
    Invoke-Control 'Previous page'
    $null=Find-Control 'Slide 1 / 3'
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
    # Leave Undo available for the separate -Pointer link drag test.
    if(!$Pointer){
        Assert-Visible 'Full screen'
        Invoke-Control 'Full screen'
        Assert-Visible 'Exit full screen'
        Assert-Visible 'Full screen slide tools'
        Start-Sleep -Milliseconds 450
        $pen=(Find-Control 'Pen').Current.BoundingRectangle
        foreach($name in 'Text','Eraser','Pan','Pen color','Pen thickness'){
            Assert-Visible $name
            $box=(Find-Control $name).Current.BoundingRectangle
            if([Math]::Abs($box.Top-$pen.Top) -gt 2 -or [Math]::Abs($box.Bottom-$pen.Bottom) -gt 2){
                throw "Misaligned $name in full screen."
            }
        }
        # UI Automation can find both buttons even when the text and glyph
        # disappear on white paper. Check inside the borders before invoking.
        if($ReviewDirectory){
            Capture-Review 'fullscreen-white-page'
            $image=[Drawing.Bitmap]::new((Join-Path $ReviewDirectory 'fullscreen-white-page.png'))
            try {
                $window=$win.Current.BoundingRectangle
                foreach($name in 'Full screen slide tools','Exit full screen'){
                    $box=(Find-Control $name).Current.BoundingRectangle
                    $box.Offset(-$window.Left,-$window.Top)
                    $box.Inflate(-$box.Width*.2,-$box.Height*.2)
                    $min=1.0
                    $max=0.0
                    for($y=[int]$box.Top;$y -lt $box.Bottom;$y++){
                        for($x=[int]$box.Left;$x -lt $box.Right;$x++){
                            $brightness=$image.GetPixel($x,$y).GetBrightness()
                            $min=[Math]::Min($min,$brightness)
                            $max=[Math]::Max($max,$brightness)
                        }
                    }
                    if($max-$min -lt .3){throw "$name blends into the page (brightness range $min to $max)."}
                }
            } finally {$image.Dispose()}
        }
    }
    $target=Find-Control 'Slide1Link1' -ById
    if($Pointer){
        $bounds=$target.Current.BoundingRectangle
        # A stroke starting on the link must reach the paper and leave the menu closed.
        [SmokePointer]::Stroke($proc.MainWindowHandle,[int]($bounds.Left+$bounds.Width/2),[int]($bounds.Top+$bounds.Height/2))
        $undo=Find-Control 'Undo'
        for($i=0;$i -lt 20 -and !$undo.Current.IsEnabled;$i++){Start-Sleep -Milliseconds 100}
        if(!$undo.Current.IsEnabled){throw 'Dragging over a PDF link did not draw.'}
        Invoke-Element $undo
        for($i=0;$i -lt 20 -and $undo.Current.IsEnabled;$i++){Start-Sleep -Milliseconds 100}
        if($undo.Current.IsEnabled){throw 'Undo did not remove the link stroke.'}
        # Undo scrolls to the annotated page. Read the link at its new position.
        Start-Sleep -Milliseconds 200
        $bounds=(Find-Control 'Slide1Link1' -ById).Current.BoundingRectangle
        if($bounds.IsEmpty){throw 'PDF link disappeared after undo.'}
        [SmokePointer]::Click($proc.MainWindowHandle,[int]($bounds.Left+$bounds.Width/2),[int]($bounds.Top+$bounds.Height/2))
    } else {Invoke-Element $target}
    $null=Find-Control 'Destination · indico.example'
    $null=Find-Control 'Copy link'
    Invoke-Control 'Open in IndicoInk'
    $null=Find-Control 'Conference day'
    if(!$Pointer){
        Assert-Visible 'Exit full screen'
        Invoke-Control 'Exit full screen'
    }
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
    Invoke-Control 'Pen thickness'
    Invoke-Control '4 px'
    Write-Output 'PASS conference days, inline bookmarks, compact controls, active PDF hotspot and palette.'
    $el=Find-Control 'SlidePage1' -ById
    $r=$el.Current.BoundingRectangle
    if($r.Width -lt 50 -or $r.Height -lt 50){throw "Empty ink surface: $r"}
    if($Pointer){
        [SmokePointer]::Stroke($proc.MainWindowHandle,[int]($r.Left+$r.Width*.4),[int]($r.Top+$r.Height*.25))
    } else {
        Invoke-Control 'Text'
        $placement=Find-Control 'Place text on page 1'
        Assert-Visible 'Text note color'
        for($i=0;$i -lt 30 -and $placement.Current.BoundingRectangle.IsEmpty;$i++){Start-Sleep -Milliseconds 100}
        $surface=$placement.Current.BoundingRectangle
        if($surface.IsEmpty -or [Math]::Abs($surface.Width - $r.Width) -gt 2 -or [Math]::Abs($surface.Height - $r.Height) -gt 2){throw "Text placement does not cover the page ($surface versus $r)."}
        Invoke-Element $placement
        $editor=Find-Control 'Note text on page 1'
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Native export acceptance')
        (Find-Control 'Pen').SetFocus()
        $null=Find-Control 'Native export acceptance'
        Invoke-Control 'Pen'
        Invoke-SavedNote 'Native export acceptance'
        $editor=Find-Control 'Note text on page 1'
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('   ')
        (Find-Control 'Pen').SetFocus()
        $null=Find-Control 'Slide 1'
        Invoke-Control 'Undo'
        Invoke-SavedNote 'Native export acceptance'
        Send-EmptyEditKey '{ESC}'
        Invoke-SavedNote 'Native export acceptance'
        Send-EmptyEditKey '{ENTER}'
        $null=Find-Control 'Slide 1'
        Invoke-Control 'Undo'
        Invoke-SavedNote 'Native export acceptance'
        $editor=Find-Control 'Note text on page 1'
        $editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("Edited note`r`nwith a second line")
        if($editor.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value -notmatch 'with a second line'){throw 'The inline editor lost the second line.'}
        Capture-Review 'inline-text-edit'
        Invoke-Control 'Done note on page 1'
        Invoke-Control 'Undo'
        Invoke-Control 'Redo'
        $null=Find-Control 'Slide 1, annotated'
        Invoke-Control 'Next page'
        $null=Find-Control 'Slide 2 / 3'
        Invoke-Control 'Show only annotated slides'
        $null=Find-Control 'Slide 1 / 3'
        if((Find-Control 'Next page').Current.IsEnabled){throw 'Filtered navigation exposes unmarked slides.'}
        $hidden=$win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,'SlidePage2'))
        if($hidden -and !$hidden.Current.BoundingRectangle.IsEmpty){throw 'Slide 2 still occupies the annotated roll.'}
        Invoke-SavedNote "Edited note`nwith a second line"
        Invoke-Control 'Cancel note on page 1'
        Invoke-SavedNote "Edited note`nwith a second line"
        Invoke-Control 'Delete note on page 1'
        $null=Find-Control 'No annotated slides yet.'
        $null=Find-Control 'No slides to show'
        Assert-Visible 'Show all slides'
        Invoke-Control 'Undo'
        $null=Find-Control 'Slide 1, annotated'
        $null=Find-Control 'Slide 1 / 3'
    }
    Start-Sleep -Milliseconds 300
    if($Pointer){Invoke-Control 'Undo';Invoke-Control 'Redo'}
    Close-TestWindow
    Open-TestWindow
    Open-Deck
    if(!$Pointer){
        $filter=Find-Control 'Show only annotated slides'
        if($filter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'On'){throw 'Annotated only was lost on restart.'}
        Invoke-Control 'Back to agenda'
        Invoke-Control 'Open data for the next run'
        Invoke-Control 'Page 1 / 1'
        $filter=Find-Control 'List only annotated pages'
        if($filter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'Off'){throw 'Notebook inherited the slide filter.'}
        Invoke-Element $filter
        Add-Type -AssemblyName System.Windows.Forms
        [Microsoft.VisualBasic.Interaction]::AppActivate($proc.Id)
        if([SmokePointer]::GetForegroundWindow() -ne $proc.MainWindowHandle){throw 'The test window lost focus.'}
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        Invoke-Control 'Back to agenda'
        Invoke-Control 'Tracking workshop'
        $filter=Find-Control 'Show only annotated slides'
        if($filter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'On'){throw 'Slide preference was lost.'}
        if((Find-Control 'Next page').Current.IsEnabled){throw 'Next should be disabled after the last annotated slide.'}
    }
    Export-TestTalk -Cancel
    $markdown=Export-TestTalk
    if($markdown -notmatch '### Slide 1' -or $markdown -notmatch 'data:image/png;base64,iVBOR' -or $markdown -match '### Slide 2'){throw 'Unexpected Markdown content.'}
    Write-Output 'PASS annotate, undo, redo, restart, reopen cached slides and export a single annotated page.'
    Move-Item -LiteralPath (Join-Path $env:INDICOINK_NATIVE_DATA $talkFile) -Destination (Join-Path $env:INDICOINK_NATIVE_DATA 'slides-only.md')
    Invoke-Control 'Notebook'
    Set-TestSize 680 900
    $null=Find-Control 'Reference 1 / 3'
    Capture-Review 'notebook-portrait'
    if(!$Pointer){
        Invoke-Control 'Page 1 / 1'
        $filter=Find-Control 'List only annotated pages'
        if($filter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -ne 'On'){throw 'Notebook list preference was lost.'}
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')
        if((Find-Control 'Next reference slide').Current.IsEnabled){throw 'The reference deck did not inherit the slide filter.'}
        Invoke-Control 'Reference 1 / 3'
        Invoke-Control 'Annotated only'
        [System.Windows.Forms.SendKeys]::SendWait('{ESC}')

        Set-TestSize 579 405
        Invoke-Control 'Next reference slide'
        $null=Find-Control 'Reference 2 / 3'
        Invoke-Control 'Next reference slide'
        function Assert-ThirdReference {
            # Allow the deferred viewport refresh to update both counters.
            Start-Sleep -Milliseconds 500
            $null=Find-Control 'Page 1 / 1'
            $null=Find-Control 'Reference 3 / 3'
            if((Find-Control 'SlidePage3' -ById).Current.IsOffscreen){throw 'Reference slide 3 is off screen.'}
        }
        Assert-ThirdReference
        foreach($pass in 1..2){
            Invoke-Control 'Talk actions'
            Invoke-Control 'Full screen (F11)'
            $null=Find-Control 'Exit full screen'
            Assert-ThirdReference
            Invoke-Control 'Exit full screen'
            $null=Find-Control 'Talk actions'
            Assert-ThirdReference
        }
        Write-Output 'PASS full screen preserves reference slide 3 alongside notebook page 1.'
        Invoke-Control 'Previous reference slide'
        $null=Find-Control 'Reference 2 / 3'
        Invoke-Control 'Previous reference slide'
        $null=Find-Control 'Reference 1 / 3'
        Set-TestSize 680 900
    }
    Invoke-Control 'Text'
    Invoke-Control 'Place text on page 1'
    $field=Find-Control 'Note text on page 1'
    $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('First notebook page')
    (Find-Control 'Pen').SetFocus()
    $null=Find-Control 'Page 1 / 2'
    Invoke-SavedNote 'First notebook page'
    Send-EmptyEditKey '{ENTER}'
    $savedNote=[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'First notebook page')
    if($win.FindFirst([System.Windows.Automation.TreeScope]::Descendants,$savedNote)){throw 'Cleared notebook note was restored.'}
    Invoke-Control 'Undo'
    $null=Find-Control 'First notebook page'
    $null=Find-Control 'Page 1 / 2'
    if($ReviewDirectory){
        # In dark mode compare with inline-text-edit. All three actions should
        # be legible against the note paper before hovering on either surface.
        Invoke-SavedNote 'First notebook page'
        foreach($action in 'Delete','Cancel','Done'){Assert-Visible "$action note on page 1"}
        Capture-Review 'notebook-text-edit'
        Invoke-Control 'Cancel note on page 1'
    }
    Invoke-Control 'Next page'
    $null=Find-Control 'Page 2 / 2'
    if((Find-Control 'Next page').Current.IsEnabled){throw 'Next should be disabled on the trailing blank page.'}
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
    Invoke-Control 'Previous reference slide'
    $null=Find-Control 'Reference 1 / 3'
    Invoke-Control 'Slide 2 on notebook page 2'
    $null=Find-Control 'Reference 2 / 3'
    Invoke-Control 'Previous reference slide'
    $null=Find-Control 'Reference 1 / 3'
    Close-TestWindow
    Open-TestWindow
    Open-Deck
    Invoke-Control 'Notebook'
    $null=Find-Control 'Page 2 / 3'
    $null=Find-Control 'Reference 2 / 3'
    $combined=Export-TestTalk
    if($combined -notmatch '### Note page 2' -or $combined -notmatch 'Reference slide: 1 .*PDF version `[a-f0-9]{64}`' -or $combined -notmatch 'Reference slide: 2 .*PDF version `[a-f0-9]{64}`' -or ([regex]::Matches($combined,'data:image/png;base64,')).Count -ne 4 -or $combined -notmatch '### Slide 2'){throw 'Notebook export lost a page or its slide reference.'}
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
    # The first day's label now includes the annotation suffix. Check the
    # actual bounds because UI Automation can invoke a clipped Next button.
    foreach($width in 472,396,338){
        Set-TestSize $width 405
        Assert-Visible 'Previous day'
        Assert-Visible 'Conference day'
        Assert-Visible 'Next day'
    }
    Capture-Review 'conference-narrow-annotated'
    Invoke-Control 'Next day'
    $null=Find-Control 'Next-day roundtable'
    Assert-Visible 'Previous day'
    Invoke-Control 'Previous day'
    $null=Find-Control 'Tracking workshop'
    Set-TestSize 680 900
    Assert-Visible 'Next day'
    Invoke-Control 'Settings'
    $null=Find-Control 'Edit color 1, Black'
    $selection=(Find-Control 'Settings').GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
    if(!$selection.Current.IsSelected){throw 'Settings is open but its navigation item is not selected.'}
    Capture-Review 'settings'
    Invoke-Control 'Webpage agenda extraction'
    $null=Find-Control 'Save extraction settings'
    Invoke-Control 'Save extraction settings'
    $null=Find-Control 'Extraction settings saved.'
    $null=Find-Control 'Save extraction settings'
    Write-Output 'PASS saving keeps the extraction expander open.'
    Invoke-Control 'MCP startup command'
    $null=Find-Control 'Transport: stdio · No arguments'
    $null=Find-Control 'Copy executable path'
    $base=Split-Path $app
    $command=if(Test-Path (Join-Path $base 'AppxManifest.xml')){
        Join-Path $env:LOCALAPPDATA 'Microsoft/WindowsApps/IndicoInk.Mcp.exe'
    }else{Join-Path $base 'Mcp/IndicoInk.Mcp.exe'}
    $null=Find-Control $command
    Write-Output 'PASS Settings shows the direct MCP command and transport without installing a client.'
    Write-Output 'PASS automatic notebook growth on two pages, restart, reference slide and combined export.'
} finally {if($listener){$listener.Stop()};Close-TestWindow;Write-Output "Test data: $env:INDICOINK_NATIVE_DATA"}
