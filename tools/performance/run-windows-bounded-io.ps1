param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$scratch=Join-Path $env:TEMP ('io-'+[Guid]::NewGuid().ToString('N'))
$manifest=Get-Content (Join-Path $Share 'io-tests-manifest.json') -Raw | ConvertFrom-Json
$options=Get-Content (Join-Path $Share 'io-tests-options.json') -Raw | ConvertFrom-Json
$result=[ordered]@{success=$false;manifest=$manifest;variants=@()}
$p=$null
try {
    New-Item -ItemType Directory $scratch | Out-Null
    $archive=Join-Path $Share 'io-tests.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $manifest.sha256){throw 'Test bundle hash mismatch'}
    Copy-Item $archive (Join-Path $scratch 'io-tests.zip')
    Expand-Archive (Join-Path $scratch 'io-tests.zip') (Join-Path $scratch 'bin')
    $bin=Join-Path $scratch 'bin'
    $env:DOTNET_ROOT=Join-Path $bin 'dotnet';$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT
    $env:TEMP=Join-Path $scratch 'temp';$env:TMP=$env:TEMP
    New-Item -ItemType Directory $env:TEMP | Out-Null
    $runner=Join-Path $bin 'test-platform\tools\net462\Common7\IDE\Extensions\TestPlatform\vstest.console.exe'
    foreach($variant in @('tests-net7','tests-net5')) {
        $tests=Join-Path $bin $variant
        if((Get-FileHash (Join-Path $tests 'Reloaded.Mod.Loader.IO.dll') -Algorithm SHA256).Hash -ne $manifest.variants.$variant.ioSha256){throw 'IO assembly hash mismatch'}
        $info=[Diagnostics.ProcessStartInfo]::new();$info.FileName=$runner;$info.WorkingDirectory=$tests
        $info.Arguments='"'+(Join-Path $tests 'Reloaded.Mod.Loader.IO.Tests.dll')+'" /Platform:x64 /Framework:.NETCoreApp,Version=v9.0 /TestAdapterPath:"'+$tests+'" /Logger:trx;LogFileName='+$variant+'.trx /ResultsDirectory:"'+$scratch+'"'
        $info.UseShellExecute=$false;$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true;$info.CreateNoWindow=$true
        # Assign $p only after a successful start so cleanup never touches an unstarted process.
        $proc=[Diagnostics.Process]::new();$proc.StartInfo=$info;[void]$proc.Start();$p=$proc
        $stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
        if(-not $p.WaitForExit(180000)){$p.Kill();$p.WaitForExit();throw 'IO tests timed out'}
        [IO.File]::WriteAllText((Join-Path $Share ($variant+'.log')),($stdout.GetAwaiter().GetResult()+"`n"+$stderr.GetAwaiter().GetResult()))
        Copy-Item (Join-Path $scratch ($variant+'.trx')) (Join-Path $Share ($variant+'.trx'))
        $result.variants+=@{variant=$variant;exitCode=$p.ExitCode}
        $p.Dispose();$p=$null
    }
    $result.success=@($result.variants|Where-Object{$_.exitCode -ne 0}).Count -eq 0
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if($p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    $owned=@(Get-Process|Where-Object{try{$_.Path -and $_.Path.StartsWith($scratch+'\',[StringComparison]::OrdinalIgnoreCase)}catch{$false}})
    $result.leftoverOwnedProcesses=$owned.Count
    foreach($process in $owned){try{$process.Kill();$process.WaitForExit(5000)|Out-Null}catch{}}
    $result.leftoverTestDirectories=@(Get-ChildItem (Join-Path $scratch 'temp') -Directory -Filter 'reloaded-io-tests-*' -ErrorAction SilentlyContinue).Count
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    $result.scratchAbsentAfter=-not (Test-Path $scratch)
    [IO.File]::WriteAllText((Join-Path $Share $options.completion),($result|ConvertTo-Json -Depth 10))
}
