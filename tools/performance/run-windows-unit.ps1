param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$scratch=Join-Path $env:TEMP ('reloaded-unit-'+[Guid]::NewGuid().ToString('N'))
$profile=Join-Path $env:APPDATA 'Reloaded-Mod-Loader-II'
$localProfile=Join-Path $env:LOCALAPPDATA 'Reloaded-Mod-Loader-II'
$result=[ordered]@{success=$false;groups=@()}
$optionsPath=Join-Path $Share 'unit-options.json'
$options=if(Test-Path $optionsPath){Get-Content $optionsPath -Raw | ConvertFrom-Json}else{$null}
$completion=if($options -and $options.completion){$options.completion}else{'unit-results.json'}
$framework=if($options -and $options.framework){[string]$options.framework}else{'9.0'}
$platform=if($options -and $options.platform){[string]$options.platform}else{'x64'}
$assembly=if($options -and $options.assembly){[string]$options.assembly}else{'Reloaded.Mod.Loader.Tests.dll'}
if($framework -notin @('9.0','10.0','11.0') -or $platform -notin @('x64','x86')){throw 'Unsupported test framework/platform'}
if($assembly -notmatch '^[A-Za-z0-9_.-]+\.dll$'){throw 'Test assembly must be a simple DLL filename'}
$p=$null
try {
    if((Test-Path $profile) -or (Test-Path $localProfile)){throw 'Existing Reloaded profile/cache; refusing to overwrite.'}
    New-Item -ItemType Directory $scratch | Out-Null
    $manifest=Get-Content (Join-Path $Share 'unit-manifest.json') -Raw | ConvertFrom-Json
    $archive=Join-Path $Share 'unit.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $manifest.sha256){throw 'Bundle hash mismatch'}
    Copy-Item $archive (Join-Path $scratch 'unit.zip')
    Expand-Archive (Join-Path $scratch 'unit.zip') (Join-Path $scratch 'bin')
    $bin=Join-Path $scratch 'bin';$tests=Join-Path $bin 'tests'
    $env:DOTNET_ROOT=Join-Path $bin 'dotnet';$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT
    $env:DOTNET_ROOT_X86=$env:DOTNET_ROOT
    [Environment]::SetEnvironmentVariable('DOTNET_ROOT(x86)',$env:DOTNET_ROOT,'Process')
    $env:PATH=$env:DOTNET_ROOT+';'+$env:PATH
    Copy-Item (Join-Path $bin 'app-local-vc\*.dll') $tests
    foreach($folder in @($profile,$localProfile)) {
        New-Item -ItemType Directory $folder | Out-Null
        Set-Content (Join-Path $folder '.reloaded-unit-owned') $scratch
    }
    $runner=Join-Path $bin 'test-platform\tools\net462\Common7\IDE\Extensions\TestPlatform\vstest.console.exe'
    $groups=[ordered]@{
        'loader-io-config'='FullyQualifiedName~Reloaded.Mod.Loader.Tests.Loader.|FullyQualifiedName~Reloaded.Mod.Loader.Tests.IO.|FullyQualifiedName~Reloaded.Mod.Loader.Tests.Launcher.NativeModConfigTests'
        'local-updater'='FullyQualifiedName~Reloaded.Mod.Loader.Tests.Update.UpdaterTests'
    }
    if($options -and $options.groups) {
        $groups=[ordered]@{}
        foreach($property in $options.groups.psobject.Properties){$groups[$property.Name]=[string]$property.Value}
    }
    foreach($name in $groups.Keys) {
        $output=Join-Path $scratch $name;New-Item -ItemType Directory $output | Out-Null
        $s=[Diagnostics.ProcessStartInfo]::new();$s.FileName=$runner;$s.WorkingDirectory=$tests
        $s.Arguments='"'+(Join-Path $tests $assembly)+'" /Platform:'+$platform+' /Framework:.NETCoreApp,Version=v'+$framework+' /TestAdapterPath:"'+$tests+'" /TestCaseFilter:"'+$groups[$name]+'" /Logger:trx;LogFileName=tests.trx /ResultsDirectory:"'+$output+'"'
        $s.UseShellExecute=$false;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true;$s.CreateNoWindow=$true
        # Assign $p only after a successful start so cleanup never touches an unstarted process.
        $proc=[Diagnostics.Process]::new();$proc.StartInfo=$s;[void]$proc.Start();$p=$proc
        $stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
        if(-not $p.WaitForExit(180000)) {$p.Kill();$p.WaitForExit();throw "Test timeout: $name"}
        $text=$stdout.GetAwaiter().GetResult();$errorText=$stderr.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $Share ($name+'.log')),$text+"`n"+$errorText)
        $trx=Join-Path $output 'tests.trx'
        if(Test-Path $trx) {Copy-Item $trx (Join-Path $Share ($name+'.trx'))}
        # vstest exits 0 with a TRX when a filter matches nothing, so count what actually ran.
        $executed=0;if(Test-Path $trx){$executed=[int]([xml](Get-Content $trx -Raw)).TestRun.ResultSummary.Counters.executed}
        $result.groups+=@(@{name=$name;exitCode=$p.ExitCode;trxPresent=(Test-Path $trx);executed=$executed;stdout=$text;stderr=$errorText})
        $p.Dispose();$p=$null
    }
    $result.manifest=$manifest
    $result.success=@($result.groups | Where-Object {$_.exitCode -ne 0 -or -not $_.trxPresent -or $_.executed -lt 1}).Count -eq 0
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if($p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    foreach($folder in @($profile,$localProfile)) {
        $marker=Join-Path $folder '.reloaded-unit-owned'
        if((Test-Path $marker) -and (Get-Content $marker -Raw).Trim() -eq $scratch){Remove-Item -LiteralPath $folder -Recurse -Force}
    }
    $result.profileAbsentAfter=-not (Test-Path $profile)
    $result.localCacheAbsentAfter=-not (Test-Path $localProfile)
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    [IO.File]::WriteAllText((Join-Path $Share $completion),($result|ConvertTo-Json -Depth 15))
}
