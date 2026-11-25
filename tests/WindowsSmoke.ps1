param([string]$Configuration='Debug', [switch]$Pointer, [string]$Executable)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,WindowsBase
Add-Type -Path "$PSScriptRoot/SmokePointer.cs"
$null=[SmokePointer]::SetThreadDpiAwarenessContext([IntPtr](-4))
$repo=Split-Path $PSScriptRoot
$app=(Get-ChildItem "$repo/src/IndicoInk/bin/$Configuration" -Recurse -Filter IndicoInk.exe | Select-Object -First 1).FullName
if($Executable){$app=(Resolve-Path $Executable).Path}
$checks=(Get-ChildItem "$repo/tests/CoreChecks/bin" -Recurse -Filter CoreChecks.exe | Select-Object -First 1).FullName
$env:INDICOINK_NATIVE_DATA=Join-Path ([IO.Path]::GetTempPath()) ("IndicoInk-smoke-"+[guid]::NewGuid())
& $checks --seed $env:INDICOINK_NATIVE_DATA "$PSScriptRoot/Fixtures/multi-page.pdf"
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
    (Find-Control $name).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}
function Open-Deck {
    Invoke-Control 'Open agenda'
    Invoke-Control 'Tracking workshop'
    $null=Find-Control 'SlideRoll' -ById
}
function Export-TestTalk {
    Invoke-Control 'Export talk'
    $path=Join-Path $env:INDICOINK_NATIVE_DATA 'Tracking workshop.md'
    for($i=0;$i -lt 150;$i++){
        if([SmokePointer]::SaveDialog($proc.Id,$path)){break}
        Start-Sleep -Milliseconds 100
    }
    for($i=0;$i -lt 100;$i++){if((Test-Path $path) -and (Get-Item $path).Length -gt 1000){break};Start-Sleep -Milliseconds 100}
    if(!(Test-Path $path)){
        $tops=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$proc.Id))
        foreach($top in $tops){
            Write-Output ("Test window: "+$top.Current.Name+" "+$top.Current.ClassName)
            $texts=$top.FindAll([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ControlTypeProperty,[System.Windows.Automation.ControlType]::Text))
            $texts | ForEach-Object {$_.Current.Name} | Select-Object -Last 14 | Write-Output
        }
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
    Open-Deck
    $el=Find-Control 'SlidePage1' -ById
    $r=$el.Current.BoundingRectangle
    if($r.Width -lt 50 -or $r.Height -lt 50){throw "Empty ink surface: $r"}
    if($Pointer){
        [SmokePointer]::Stroke($proc.MainWindowHandle,[int]($r.Left+$r.Width*.4),[int]($r.Top+$r.Height*.25))
    } else {
        Invoke-Control 'Add text'
        $field=Find-Control 'Text'
        $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Native export acceptance')
        Invoke-Control 'Save'
    }
    Start-Sleep -Milliseconds 300
    Invoke-Control 'Undo'
    Invoke-Control 'Redo'
    Close-TestWindow
    Open-TestWindow
    Open-Deck
    $markdown=Export-TestTalk
    if($markdown -notmatch '### Slide 1' -or $markdown -notmatch 'data:image/png;base64,iVBOR' -or $markdown -match '### Slide 2'){throw 'Unexpected Markdown content.'}
    Write-Output 'PASS annotate, undo, redo, restart, reopen cached slides and export a single annotated page.'
    Move-Item -LiteralPath (Join-Path $env:INDICOINK_NATIVE_DATA 'Tracking workshop.md') -Destination (Join-Path $env:INDICOINK_NATIVE_DATA 'slides-only.md')
    Invoke-Control 'Notebook'
    Invoke-Control 'Add note page'
    Invoke-Control 'Add text'
    $field=Find-Control 'Text'
    $field.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue('Native notebook acceptance')
    Invoke-Control 'Save'
    $null=Find-Control 'Native notebook acceptance'
    $combined=Export-TestTalk
    if($combined -notmatch '### Note page 2' -or $combined -notmatch 'Reference slide: 1' -or ([regex]::Matches($combined,'data:image/png;base64,')).Count -ne 2){throw 'Notebook export lost a page or its slide reference.'}
    Write-Output 'PASS second notebook page, reference slide and combined export.'
} finally {Close-TestWindow;Write-Output "Test data: $env:INDICOINK_NATIVE_DATA"}
