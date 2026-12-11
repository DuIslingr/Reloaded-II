param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$scratch=Join-Path $env:TEMP ('reloaded-readiness-'+[Guid]::NewGuid().ToString('N'))
$profile=Join-Path $env:APPDATA 'Reloaded-Mod-Loader-II'
$localProfile=Join-Path $env:LOCALAPPDATA 'Reloaded-Mod-Loader-II'
$options=Get-Content (Join-Path $Share 'readiness-options.json') -Raw | ConvertFrom-Json
$manifest=Get-Content (Join-Path $Share 'readiness-manifest.json') -Raw | ConvertFrom-Json
$result=[ordered]@{success=$false;cases=@();manifest=$manifest}
$previousMods=[Environment]::GetEnvironmentVariable('RELOADEDIIMODS','User')
$p=$null
function Run([string]$exe,[string[]]$arguments,[int]$timeout=90) {
    $s=[Diagnostics.ProcessStartInfo]::new();$s.FileName=$exe
    $s.Arguments=($arguments|ForEach-Object{'"'+$_+'"'}) -join ' '
    $s.UseShellExecute=$false;$s.CreateNoWindow=$true;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true
    $script:p=[Diagnostics.Process]::new();$script:p.StartInfo=$s
    try {
        [void]$script:p.Start();$stdout=$script:p.StandardOutput.ReadToEndAsync();$stderr=$script:p.StandardError.ReadToEndAsync()
        if(-not $script:p.WaitForExit($timeout*1000)){$script:p.Kill();$script:p.WaitForExit();throw "Timeout: $exe"}
        $text=$stdout.GetAwaiter().GetResult();$errors=$stderr.GetAwaiter().GetResult()
        if($script:p.ExitCode -ne 0){throw "Probe exit $($script:p.ExitCode): $text $errors"}
        return $text
    } finally {$script:p.Dispose();$script:p=$null}
}
try {
    if((Test-Path $profile) -or (Test-Path $localProfile)){throw 'Existing Reloaded profile; refusing to overwrite.'}
    New-Item -ItemType Directory $scratch | Out-Null
    $archive=Join-Path $Share 'readiness.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $manifest.sha256){throw 'Bundle hash mismatch'}
    Copy-Item $archive (Join-Path $scratch 'readiness.zip')
    Expand-Archive (Join-Path $scratch 'readiness.zip') (Join-Path $scratch 'bin')
    $bin=Join-Path $scratch 'bin'
    $env:DOTNET_ROOT=Join-Path $bin 'dotnet';$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT
    Copy-Item (Join-Path $bin 'app-local-vc\*.dll') (Join-Path $bin 'end-to-end')
    New-Item -ItemType Directory $localProfile | Out-Null
    Set-Content (Join-Path $localProfile '.reloaded-readiness-owned') $scratch
    foreach($case in $options.cases) {
        $fixture=Join-Path $scratch $case
        [void](Run (Join-Path $bin 'portable\Reloaded.Mod.Performance.exe') @('generate',$fixture,'1','clean'))
        Copy-Item (Join-Path $bin 'hooks') (Join-Path $fixture 'Mods\hooks') -Recurse
        $text=Run (Join-Path $bin 'end-to-end\Reloaded.Mod.Performance.EndToEnd.exe') @('readiness',$fixture,$bin,$case)
        [IO.File]::WriteAllText((Join-Path $Share ($case+'.log')),$text)
        $line=@($text -split "`n"|Where-Object{$_.StartsWith('RELOADED_READINESS_RESULT:')})[-1]
        if(-not $line){throw 'Probe result missing'}
        $row=$line.Substring('RELOADED_READINESS_RESULT:'.Length)|ConvertFrom-Json
        $native=($text -split "`n"|Where-Object{-not $_.StartsWith('RELOADED_READINESS_RESULT:')}) -join "`n"
        $row|Add-Member -NotePropertyName nativeRan -NotePropertyValue ($native.Contains('Hello World!'))
        if($case -in @('failure','cancel','exit','legacy-loading','unsupported','injection-failure','ui-cancel','bootstrap-config','bootstrap-runtime') -and $row.nativeRan){$row.passed=$false}
        if(-not $row.targetExited){$row.passed=$false}
        if(Test-Path (Join-Path $fixture 'loader-progress.png')){Copy-Item (Join-Path $fixture 'loader-progress.png') (Join-Path $Share ($case+'.png'))}
        $result.cases+=@($row)
        [IO.File]::AppendAllText((Join-Path $Share ($options.completion+'.progress.jsonl')),($row|ConvertTo-Json -Depth 8 -Compress)+"`n")
        if(Test-Path $profile){throw 'Probe left its owned profile behind.'}
    }
    $result.success=@($result.cases|Where-Object{-not $_.passed}).Count -eq 0
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if($p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    $owned=@(Get-Process|Where-Object{try{$_.Path -and $_.Path.StartsWith($scratch+'\',[StringComparison]::OrdinalIgnoreCase)}catch{$false}})
    $result.leftoverOwnedProcesses=$owned.Count
    foreach($process in $owned){try{$process.Kill();$process.WaitForExit(5000)|Out-Null}catch{}}
    if(Test-Path $profile) {
        $marker=Join-Path $profile '.reloaded-perf-owned'
        if((Test-Path $marker) -and (Get-Content $marker -Raw).StartsWith($scratch+'\',[StringComparison]::OrdinalIgnoreCase)) {Remove-Item -LiteralPath $profile -Recurse -Force}
    }
    $marker=Join-Path $localProfile '.reloaded-readiness-owned'
    if((Test-Path $marker) -and (Get-Content $marker -Raw).Trim() -eq $scratch){Remove-Item -LiteralPath $localProfile -Recurse -Force}
    $result.profileAbsentAfter=-not (Test-Path $profile)
    $result.localCacheAbsentAfter=-not (Test-Path $localProfile)
    $result.userModsUnchanged=[Environment]::GetEnvironmentVariable('RELOADEDIIMODS','User') -eq $previousMods
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    [IO.File]::WriteAllText((Join-Path $Share $options.completion),($result|ConvertTo-Json -Depth 16))
}
