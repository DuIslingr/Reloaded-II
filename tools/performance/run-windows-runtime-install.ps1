param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$scratch=Join-Path $env:TEMP ('rti-'+[Guid]::NewGuid().ToString('N'))
$manifest=Get-Content (Join-Path $Share 'installer-tests-manifest.json') -Raw | ConvertFrom-Json
$options=Get-Content (Join-Path $Share 'installer-tests-options.json') -Raw | ConvertFrom-Json
$result=[ordered]@{success=$false;manifest=$manifest}
$framework=if($options.framework){[string]$options.framework}else{'11.0'}
if($framework -notin @('9.0','10.0','11.0')){throw 'Unsupported test framework'}
$p=$null
try {
    New-Item -ItemType Directory $scratch | Out-Null
    $archive=Join-Path $Share 'installer-tests.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $manifest.sha256){throw 'Test bundle hash mismatch'}
    Copy-Item $archive (Join-Path $scratch 'installer-tests.zip')
    Expand-Archive (Join-Path $scratch 'installer-tests.zip') (Join-Path $scratch 'bin')
    $bin=Join-Path $scratch 'bin';$tests=Join-Path $bin 'tests'
    $env:DOTNET_ROOT=Join-Path $bin 'dotnet';$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT
    $env:RELOADED_INSTALLER_DOTNET=Join-Path $env:DOTNET_ROOT 'dotnet.exe'
    $env:RELOADED_INSTALLER_FIXTURE=Join-Path $bin 'worker\Installer.dll'
    # Isolate all test-owned temporary folders below this scratch directory.
    $env:TEMP=Join-Path $scratch 'temp';$env:TMP=$env:TEMP
    New-Item -ItemType Directory $env:TEMP | Out-Null
    $runner=Join-Path $bin 'test-platform\tools\net462\Common7\IDE\Extensions\TestPlatform\vstest.console.exe'
    $info=[Diagnostics.ProcessStartInfo]::new();$info.FileName=$runner;$info.WorkingDirectory=$tests
    $info.Arguments='"'+(Join-Path $tests 'Reloaded.Mod.Installer.DependencyInstaller.Tests.dll')+'" /Platform:x64 /Framework:.NETCoreApp,Version=v'+$framework+' /TestAdapterPath:"'+$tests+'" /Logger:trx;LogFileName=installer.trx /ResultsDirectory:"'+$scratch+'"'
    $info.UseShellExecute=$false;$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true;$info.CreateNoWindow=$true
    # Assign $p only after a successful start so cleanup never touches an unstarted process.
    $proc=[Diagnostics.Process]::new();$proc.StartInfo=$info;[void]$proc.Start();$p=$proc
    $stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
    if(-not $p.WaitForExit(180000)){$p.Kill();$p.WaitForExit();throw 'Installer tests timed out'}
    $text=$stdout.GetAwaiter().GetResult();$errors=$stderr.GetAwaiter().GetResult()
    [IO.File]::WriteAllText((Join-Path $Share 'windows-tests.log'),$text+"`n"+$errors)
    Copy-Item (Join-Path $scratch 'installer.trx') (Join-Path $Share 'windows-tests.trx')
    $result.exitCode=$p.ExitCode
    $result.success=$p.ExitCode -eq 0
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if($p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    $owned=@(Get-Process|Where-Object{try{$_.Path -and $_.Path.StartsWith($scratch+'\',[StringComparison]::OrdinalIgnoreCase)}catch{$false}})
    $result.leftoverOwnedProcesses=$owned.Count
    foreach($process in $owned){try{$process.Kill();$process.WaitForExit(5000)|Out-Null}catch{}}
    $result.leftoverWorkerDirectories=@(Get-ChildItem (Join-Path $scratch 'temp') -Directory -Filter 'reloaded-installer-tests-*' -ErrorAction SilentlyContinue).Count
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    $result.scratchAbsentAfter=-not (Test-Path $scratch)
    [IO.File]::WriteAllText((Join-Path $Share $options.completion),($result|ConvertTo-Json -Depth 10))
}
