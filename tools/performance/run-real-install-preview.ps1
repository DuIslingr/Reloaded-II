param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$scratch=Join-Path $env:TEMP ('reloaded-real-preview-'+[Guid]::NewGuid().ToString('N'))
$result=[ordered]@{success=$false;rows=@()}
$options=Get-Content (Join-Path $Share 'real-preview-options.json') -Raw | ConvertFrom-Json
$p=$null
try {
    New-Item -ItemType Directory $scratch | Out-Null
    $archive=Join-Path $Share 'real-preview-runners.zip'
    $manifest=Get-Content (Join-Path $Share 'real-preview-manifest.json') -Raw | ConvertFrom-Json
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $manifest.sha256){throw 'Runner archive hash mismatch'}
    Copy-Item $archive (Join-Path $scratch 'runners.zip')
    Expand-Archive (Join-Path $scratch 'runners.zip') (Join-Path $scratch 'runners')
    $source=Join-Path $Share 'installation'
    if(-not(Test-Path (Join-Path $source '.reloaded-real-preview-owned'))){throw 'Source is not an owned test copy'}
    # Alternate order to expose drift. Every sample has a fresh process.
    $order=@('before','after','after','before','before','after','after','before','before','after')
    for($i=0;$i -lt $order.Count;$i++) {
        $variant=$order[$i];$folder=Join-Path (Join-Path $scratch 'runners') $variant
        $info=[Diagnostics.ProcessStartInfo]::new();$info.FileName=Join-Path $folder 'Reloaded.Mod.Performance.Windows.exe'
        $info.WorkingDirectory=$folder;$info.Arguments='preview-install "'+$source+'"'
        $info.UseShellExecute=$false;$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true;$info.CreateNoWindow=$true
        # Assign $p only after a successful start so cleanup never touches an unstarted process.
        $proc=[Diagnostics.Process]::new();$proc.StartInfo=$info;[void]$proc.Start();$p=$proc
        $stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
        if(-not $p.WaitForExit(180000)){$p.Kill();$p.WaitForExit();throw 'Real-install preview sample exceeded180seconds'}
        $text=$stdout.GetAwaiter().GetResult();$errors=$stderr.GetAwaiter().GetResult()
        [IO.File]::WriteAllText((Join-Path $Share ('preview-'+$i+'-'+$variant+'.log')),$text+"`n"+$errors)
        if($p.ExitCode -ne 0){throw ('Preview sample failed: '+$variant+' '+$errors)}
        $data=$text | ConvertFrom-Json
        if(@($data.rows).Count -ne $options.configCount){throw 'Real-install config count mismatch'}
        $result.rows+=@{index=$i;variant=$variant;data=$data}
        $p.Dispose();$p=$null
        [IO.File]::WriteAllText((Join-Path $Share 'real-preview-progress.json'),(@{completedSamples=$result.rows.Count;lastVariant=$variant}|ConvertTo-Json))
    }
    $result.success=$true;$result.manifest=$manifest
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if($p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    $result.scratchAbsentAfter=-not(Test-Path $scratch)
    [IO.File]::WriteAllText((Join-Path $Share $options.completion),($result|ConvertTo-Json -Depth 20))
}
