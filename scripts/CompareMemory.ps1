param([Parameter(Mandatory)][string]$Electron,[Parameter(Mandatory)][string]$Native,[int]$Runs=3)
$ErrorActionPreference='Stop'
$records=@()
foreach($n in 1..$Runs){
    $order=if($n%2){'Native','Electron'}else{'Electron','Native'}
    foreach($kind in $order){
        $profile=Join-Path ([IO.Path]::GetTempPath()) ("indico-bench-"+[guid]::NewGuid())
        $null=New-Item -ItemType Directory -Path $profile
        $psi=[Diagnostics.ProcessStartInfo]::new()
        $psi.FileName=(Resolve-Path $(if($kind -eq 'Native'){$Native}else{$Electron})).Path
        $psi.UseShellExecute=$false
        $psi.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
        $psi.EnvironmentVariables['INDICOINK_NATIVE_DATA']=$profile
        $psi.EnvironmentVariables['INDICOINK_USER_DATA_DIR']=$profile
        $psi.EnvironmentVariables['INDICOINK_ISOLATED_USER_DATA']='1'
        $psi.EnvironmentVariables['INDICOINK_PERSISTENCE_DB_PATH']=Join-Path $profile 'isolated.sqlite3'
        if($kind -eq 'Electron'){$psi.Arguments='--user-data-dir="'+$profile+'"'}
        $timer=[Diagnostics.Stopwatch]::StartNew()
        $p=[Diagnostics.Process]::Start($psi)
        try {
            $windowMs=$null
            while($timer.Elapsed.TotalSeconds -lt 6){
                Start-Sleep -Milliseconds 50
                $p.Refresh()
                if($p.HasExited){throw "$kind exited before memory sampling (exit $($p.ExitCode))."}
                if($null -eq $windowMs -and $p.MainWindowHandle -ne [IntPtr]::Zero){$windowMs=$timer.ElapsedMilliseconds}
            }
            $timer.Stop()
            $database=if($kind -eq 'Electron'){'isolated.sqlite3'}else{'library.sqlite3'}
            if(!(Test-Path (Join-Path $profile $database))){throw "$kind did not initialize its conference library."}
            $all=Get-CimInstance Win32_Process -Property ProcessId,ParentProcessId
            $ids=[Collections.Generic.HashSet[int]]::new()
            $null=$ids.Add($p.Id)
            do {
                $before=$ids.Count
                foreach($child in $all){if($ids.Contains([int]$child.ParentProcessId)){$null=$ids.Add([int]$child.ProcessId)}}
            }while($ids.Count -ne $before)
            $procs=@(Get-Process -Id ([int[]]$ids) -ErrorAction SilentlyContinue)
            if($p.HasExited -or !$procs.Count){throw "$kind exited before memory sampling."}
            $records+=[pscustomobject]@{
                App=$kind;Run=$n;Processes=$procs.Count;WindowMs=$windowMs
                PrivateMiB=[math]::Round(($procs|Measure-Object PrivateMemorySize64 -Sum).Sum/1MB,1)
                WorkingSetMiB=[math]::Round(($procs|Measure-Object WorkingSet64 -Sum).Sum/1MB,1)
            }
        }finally{
            if(!$p.HasExited){$null=$p.CloseMainWindow();if(!$p.WaitForExit(2500)){$p.Kill($true)}}
        }
    }
}
$records | Format-Table -AutoSize
