param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$options=Get-Content (Join-Path $Share 'remaining-options.json') -Raw | ConvertFrom-Json
$manifest=Get-Content (Join-Path $Share 'remaining-manifest.json') -Raw | ConvertFrom-Json
$scratch=Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('Temp\reloaded-phase0-'+[Guid]::NewGuid().ToString('N'))
$profile=Join-Path $env:APPDATA 'Reloaded-Mod-Loader-II'
$localProfile=Join-Path $env:LOCALAPPDATA 'Reloaded-Mod-Loader-II'
$result=[ordered]@{success=$false; manifest=$manifest; rows=@(); ui=@()}
$ownedProcesses=[Collections.Generic.List[Diagnostics.Process]]::new()
$ownedFirewallRules=[Collections.Generic.List[string]]::new()
$registryBackup=@{}
$previousMods=[Environment]::GetEnvironmentVariable('RELOADEDIIMODS','User')

function Run([string]$exe,[string[]]$arguments,[int]$timeout=90) {
    $s=[Diagnostics.ProcessStartInfo]::new()
    $s.FileName=$exe; $s.Arguments=($arguments | ForEach-Object {'"'+$_.Replace('"','\"')+'"'}) -join ' '
    $s.UseShellExecute=$false; $s.CreateNoWindow=$true; $s.RedirectStandardOutput=$true; $s.RedirectStandardError=$true
    $p=[Diagnostics.Process]::new();$p.StartInfo=$s
    try {
        [void]$p.Start();$stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
        if(-not $p.WaitForExit($timeout*1000)) {$p.Kill();$p.WaitForExit();throw "Timeout: $exe"}
        $text=$stdout.GetAwaiter().GetResult();$errorText=$stderr.GetAwaiter().GetResult()
        if($p.ExitCode -ne 0) {throw "Exit $($p.ExitCode): $errorText $text"}
        return $text
    } finally {$p.Dispose()}
}
function Save-Progress($value) {
    [IO.File]::AppendAllText((Join-Path $Share ($options.completion+'.progress.jsonl')),($value|ConvertTo-Json -Depth 15 -Compress)+"`n")
}
function Install-OwnedProfile([string]$fixture,[string]$launcher) {
    if(Test-Path $profile){throw 'Existing Reloaded profile; refusing to overwrite.'}
    New-Item -ItemType Directory $profile | Out-Null
    Set-Content (Join-Path $profile '.reloaded-perf-owned') $scratch
    $config=Get-Content (Join-Path $fixture 'ReloadedII.json') -Raw | ConvertFrom-Json
    $config.FirstLaunch=$false;$config.ShowConsole=$false;$config.LauncherPath=$launcher
    [IO.File]::WriteAllText((Join-Path $profile 'ReloadedII.json'),($config|ConvertTo-Json -Depth 12))
}
function Remove-OwnedProfile {
    $marker=Join-Path $profile '.reloaded-perf-owned'
    if(Test-Path $marker) {
        $owner=(Get-Content $marker -Raw).Trim()
        if($owner -eq $scratch -or $owner -eq (Join-Path $scratch 'inject')) {Remove-Item -LiteralPath $profile -Recurse -Force}
    }
}

try {
    if((Test-Path $profile) -or (Test-Path $localProfile)){throw 'Existing Reloaded profile/cache; use an isolated account.'}
    $result.environment=@{os=[Environment]::OSVersion.VersionString;vcpus=[Environment]::ProcessorCount;memoryBytes=(Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory;privateRuntime='9.0.23';options=$options}
    New-Item -ItemType Directory $scratch | Out-Null
    foreach($key in @('R2','R2Pack','.r2pack')) {
        $path="HKCU\Software\Classes\$key"
        $save=Join-Path $scratch ($key.Replace('.','_')+'.reg')
        if(Test-Path "Registry::$path") { & reg.exe export $path $save /y | Out-Null; if($LASTEXITCODE){throw 'Registry backup failed'}; $registryBackup[$path]=$save }
        else {$registryBackup[$path]=$null}
    }
    $archive=Join-Path $Share 'remaining.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $manifest.sha256){throw 'Bundle hash mismatch'}
    Copy-Item $archive (Join-Path $scratch 'remaining.zip')
    Expand-Archive (Join-Path $scratch 'remaining.zip') (Join-Path $scratch 'bin')
    $bin=Join-Path $scratch 'bin'
    $env:DOTNET_ROOT=Join-Path $bin 'dotnet';$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT
    $portable=Join-Path $bin 'portable\Reloaded.Mod.Performance.exe'
    foreach($label in @('windows','end-to-end','official')) {
        Copy-Item (Join-Path $bin 'app-local-vc\*.dll') (Join-Path $bin $label)
    }
    Copy-Item (Join-Path $bin 'app-local-vc') (Join-Path $bin 'official\app-local-vc') -Recurse

    if('r2r' -in $options.modes) {
        foreach($variant in @('il','r2r')) {
            $hostPath=Join-Path $bin ('host-'+$variant)
            Copy-Item (Join-Path $bin 'windows') $hostPath -Recurse
            Copy-Item (Join-Path $bin ('loader-'+$variant+'\*')) $hostPath -Recurse -Force
        }
        foreach($n in $options.sizes) {
            $fixture=Join-Path $scratch "r2r-$n"
            [void](Run $portable @('generate',$fixture,"$n",'metadata'))
            $cases=if($options.smoke){@('loader-mixed-cached')}else{@('loader-assets','loader-mixed-cached','loader-mixed-fresh')}
            foreach($case in $cases) {
                $samples=@{il=[Collections.Generic.List[object]]::new();r2r=[Collections.Generic.List[object]]::new()}
                for($i=-1;$i -lt $options.samples;$i++) {
                    # Alternate treatment order to limit systematic filesystem/VM drift.
                    $order=if($i%2 -eq 0){@('il','r2r')}else{@('r2r','il')}
                    foreach($variant in $order) {
                        $exe=Join-Path $bin ("host-$variant\Reloaded.Mod.Performance.Windows.exe")
                        [void](Run $exe @('prepare',$fixture,$case))
                        $sample=Run $exe @('measure',$fixture,$case) | ConvertFrom-Json
                        if($sample.resultCount -ne $n){throw 'Loader count mismatch'}
                        if($i -ge 0){$samples[$variant].Add($sample)}
                    }
                }
                foreach($variant in @('il','r2r')) {
                    $values=@($samples[$variant] | ForEach-Object {$_.elapsedMs} | Sort-Object)
                    $row=[ordered]@{mods=$n;case=$case;variant=$variant;medianMs=$values[[int][Math]::Floor($values.Count/2)];minMs=$values[0];maxMs=$values[-1];samples=@($samples[$variant].ToArray())}
                    $result.rows+=@($row);Save-Progress $row
                }
            }
        }
    }
    if('inject' -in $options.modes) {
        $fixture=Join-Path $scratch 'inject'
        [void](Run $portable @('generate',$fixture,'1','clean'))
        Copy-Item (Join-Path $bin 'hooks') (Join-Path $fixture 'Mods\hooks') -Recurse
        $exe=Join-Path $bin 'end-to-end\Reloaded.Mod.Performance.EndToEnd.exe'
        $text=Run $exe @('inject',$fixture,(Join-Path $bin 'official')) 90
        $jsonLine=@($text -split "`n" | Where-Object {$_.StartsWith('RELOADED_PERF_RESULT:')})[-1]
        if(-not $jsonLine){throw 'Launch probe did not produce a result'}
        $result.injection=$jsonLine.Substring('RELOADED_PERF_RESULT:'.Length) | ConvertFrom-Json
        $result.injection | Add-Member -NotePropertyName nativeOutput -NotePropertyValue (($text -split "`n" | Where-Object {-not $_.StartsWith('RELOADED_PERF_RESULT:')}) -join "`n")
        $result.timeoutCliffObserved=$result.injection.slowStarted -and -not $result.injection.slowCompleted -and $result.injection.suspendedObserved -and $result.injection.exitedBeforeCompletion -and $result.injection.nativeOutput.Contains('Hello World!')
        Save-Progress @{injection=$result.injection}
    }
    if('ui' -in $options.modes) {
        New-Item -ItemType Directory $localProfile | Out-Null
        Set-Content (Join-Path $localProfile '.reloaded-perf-owned') $scratch
        $uiSizes=if($options.smoke){@(50)}else{@(50,200,500)}
        $networks=if($options.networks){@($options.networks)}else{@('normal','unreachable-proxy')}
        foreach($n in $uiSizes) {
            foreach($network in $networks) {
                $fixture=Join-Path $scratch "ui-$n-$network"
                [void](Run $portable @('generate',$fixture,"$n",'metadata'))
                Copy-Item (Join-Path $bin 'hooks') (Join-Path $fixture 'Mods\hooks') -Recurse
                $launcher=Join-Path $bin 'official\Reloaded-II.exe'
                if($network -eq 'blocked-outbound') {
                    if(-not (Test-Path -LiteralPath $launcher -PathType Leaf)){throw 'Firewall target executable is missing.'}
                    $profiles=@(Get-NetFirewallProfile)
                    if(@($profiles | Where-Object {-not $_.Enabled}).Count){throw 'Firewall profiles are not all enabled; cannot validate a process-blocking rule.'}
                    $ruleName='ReloadedPhase0-'+[Guid]::NewGuid().ToString('N')
                    $ownedFirewallRules.Add($ruleName)
                    New-NetFirewallRule -Name $ruleName -DisplayName $ruleName -Program $launcher -Direction Outbound -Action Block -Enabled True -Profile Any | Out-Null
                    # Query enum-valued CIM properties with the cmdlet's typed filters.
                    $rules=@(Get-NetFirewallRule -PolicyStore ActiveStore -Enabled True -Action Block | Where-Object {$_.Name -eq $ruleName})
                    if($rules.Count -ne 1){throw 'Process-blocking rule was not enabled in ActiveStore.'}
                    $rule=$rules[0]
                    $result.outboundBlock=@{ruleName=$ruleName;program=$launcher;enabled=[string]$rule.Enabled;action=[string]$rule.Action;validatedInActiveStore=$true;profiles=@($profiles|Select-Object Name,Enabled)}
                }
                Install-OwnedProfile $fixture $launcher
                $output=Join-Path $scratch "ui-output-$n-$network";New-Item -ItemType Directory $output | Out-Null
                $env:DOTNET_STARTUP_HOOKS=Join-Path $bin 'ui-probe.dll';$env:RELOADED_PERF_UI_OUTPUT=$output;$env:RELOADED_PERF_UI_CAPTURE='1'
                $env:RELOADED_PERF_UI_DISMISS_PREREQUISITES=if($options.dismissPrerequisites){'1'}else{'0'}
                if($network -eq 'unreachable-proxy') {$env:HTTP_PROXY='http://127.0.0.1:9';$env:HTTPS_PROXY=$env:HTTP_PROXY}
                else {Remove-Item Env:HTTP_PROXY -ErrorAction SilentlyContinue;Remove-Item Env:HTTPS_PROXY -ErrorAction SilentlyContinue}
                $p=Start-Process $launcher -PassThru;$ownedProcesses.Add($p)
                $deadline=[DateTime]::UtcNow.AddSeconds($options.uiTimeout)
                do {
                    Start-Sleep -Milliseconds 200
                    $events=if(Test-Path (Join-Path $output 'events.jsonl')) {@(Get-Content (Join-Path $output 'events.jsonl') | ForEach-Object {try {$_ | ConvertFrom-Json} catch {}})}else{@()}
                    $done=@($events | Where-Object {$_.kind -eq 'basePageReady'}).Count -gt 0
                } while(-not $p.HasExited -and -not $done -and [DateTime]::UtcNow -lt $deadline)
                if(-not $p.HasExited) {[void]$p.CloseMainWindow();if(-not $p.WaitForExit(3000)){$p.Kill();$p.WaitForExit()}}
                $row=@{mods=$n;network=$network;events=$events;exitCode=$p.ExitCode;mainPageReached=$done;dismissPrerequisites=[bool]$options.dismissPrerequisites}
                $result.ui+=@($row);Save-Progress $row
                foreach($file in Get-ChildItem $output -File){Copy-Item $file.FullName (Join-Path $Share ("ui-$n-$network-"+$file.Name))}
                Remove-Item Env:DOTNET_STARTUP_HOOKS,Env:RELOADED_PERF_UI_OUTPUT -ErrorAction SilentlyContinue
                Remove-OwnedProfile
                # Do not let this case's blocking rule affect the next network case.
                if($network -eq 'blocked-outbound') {
                    if(Get-NetFirewallRule -Name $ruleName -ErrorAction SilentlyContinue){Remove-NetFirewallRule -Name $ruleName}
                    [void]$ownedFirewallRules.Remove($ruleName)
                }
            }
        }
    }
    $result.allMainPagesReached=@($result.ui | Where-Object {-not $_.mainPageReached}).Count -eq 0
    $result.success=$true
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    foreach($p in $ownedProcesses){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    foreach($name in $ownedFirewallRules){if(Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue){Remove-NetFirewallRule -Name $name}}
    $result.firewallRulesRemoved=@(foreach($name in $ownedFirewallRules){Get-NetFirewallRule -Name $name -ErrorAction SilentlyContinue}).Count -eq 0
    # A timed-out driver cannot run its own finally; only terminate our uniquely named fixture.
    foreach($p in @(Get-Process -Name 'ReloadedPerfTarget-*' -ErrorAction SilentlyContinue)) {
        try {if($p.Path.StartsWith($scratch+'\',[StringComparison]::OrdinalIgnoreCase)) {$p.Kill();$p.WaitForExit()}}
        finally {$p.Dispose()}
    }
    foreach($path in $registryBackup.Keys) {
        if(Test-Path "Registry::$path"){Remove-Item "Registry::$path" -Recurse -Force}
        if($registryBackup[$path]){& reg.exe import $registryBackup[$path] | Out-Null}
    }
    [Environment]::SetEnvironmentVariable('RELOADEDIIMODS',$previousMods,'User')
    Remove-OwnedProfile
    $result.profileAbsentAfter=-not (Test-Path $profile)
    $localMarker=Join-Path $localProfile '.reloaded-perf-owned'
    if((Test-Path $localMarker) -and (Get-Content $localMarker -Raw).Trim() -eq $scratch){Remove-Item -LiteralPath $localProfile -Recurse -Force}
    $result.localCacheAbsentAfter=-not (Test-Path $localProfile)
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    [IO.File]::WriteAllText((Join-Path $Share $options.completion),($result|ConvertTo-Json -Depth 20))
}
