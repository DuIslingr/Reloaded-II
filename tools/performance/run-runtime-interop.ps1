param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$scratch=Join-Path $env:TEMP ('reloaded-runtime-interop-'+[Guid]::NewGuid().ToString('N'))
$result=[ordered]@{success=$false;rows=@()}
$p=$null
try {
    $manifest=Get-Content (Join-Path $Share 'interop-manifest.json') -Raw | ConvertFrom-Json
    $archive=Join-Path $Share 'interop.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $manifest.sha256){throw 'Bundle hash mismatch'}
    New-Item -ItemType Directory $scratch | Out-Null
    Copy-Item $archive (Join-Path $scratch 'interop.zip')
    Expand-Archive (Join-Path $scratch 'interop.zip') (Join-Path $scratch 'bin')
    $bin=Join-Path $scratch 'bin'
    foreach($variant in $manifest.variants) {
        $folder=Join-Path $bin $variant
        $runtime=Join-Path $folder 'dotnet'
        $env:DOTNET_ROOT=$runtime;$env:DOTNET_ROOT_X64=$runtime;$env:DOTNET_ROOT_X86=$runtime
        [Environment]::SetEnvironmentVariable('DOTNET_ROOT(x86)',$runtime,'Process')
        $trace=Join-Path $folder 'probe.jsonl'
        $s=[Diagnostics.ProcessStartInfo]::new();$s.FileName=Join-Path $runtime 'dotnet.exe'
        $s.WorkingDirectory=Join-Path $folder 'mod'
        $s.Arguments='"'+(Join-Path $folder 'probe\RuntimeInteropProbe.dll')+'" "'+(Join-Path $folder 'mod\Reloaded.Assembler.dll')+'" "'+$trace+'"'
        $loader=Join-Path $folder 'loader\Reloaded.Mod.Loader.dll'
        if($variant -like '*-x64' -and -not (Test-Path $loader)){throw ('Loader DLL missing for '+$variant)}
        if(Test-Path $loader){$s.Arguments+=' "'+$loader+'"'}
        $s.UseShellExecute=$false;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true;$s.CreateNoWindow=$true
        # Assign $p only after a successful start so cleanup never touches an unstarted process.
        $proc=[Diagnostics.Process]::new();$proc.StartInfo=$s;[void]$proc.Start();$p=$proc
        $stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
        if(-not $p.WaitForExit(30000)){$p.Kill();$p.WaitForExit();throw ('Probe timeout: '+$variant)}
        $events=if(Test-Path $trace){@(Get-Content $trace | ForEach-Object {$_|ConvertFrom-Json})}else{@()}
        $result.rows+=@{variant=$variant;exitCode=$p.ExitCode;events=$events;stdout=$stdout.GetAwaiter().GetResult();stderr=$stderr.GetAwaiter().GetResult()}
        $p.Dispose();$p=$null
    }
    $expected=@('net9-x64','net10-x64','net11-x64','net10-x86','net11-x86')
    $names=@($result.rows | ForEach-Object {$_.variant})
    $complete=$names.Count -eq $expected.Count -and @($expected | Where-Object {$names -notcontains $_}).Count -eq 0
    # Every x64 variant must also have run the process-exit hook test.
    $result.success=$complete -and @($result.rows | Where-Object {$_.exitCode -ne 0 -or @($_.events | Where-Object {$_.stage -eq 'passed'}).Count -ne 1 -or ($_.variant -like '*-x64' -and @($_.events | Where-Object {$_.stage -eq 'exit-hook-passed'}).Count -ne 1)}).Count -eq 0
    $result.manifest=$manifest
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if($p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    $result.scratchAbsentAfter=-not(Test-Path $scratch)
    [IO.File]::WriteAllText((Join-Path $Share 'interop-results.json'),($result|ConvertTo-Json -Depth 15))
}
