param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$options=Get-Content (Join-Path $Share 'interop-options.json') -Raw | ConvertFrom-Json
$scratch=Join-Path $env:TEMP ('reloaded-trash-interop-'+[Guid]::NewGuid().ToString('N'))
$result=[ordered]@{success=$false}
$p=$null
try {
    $archive=Join-Path $Share 'interop.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $options.sha256){throw 'Bundle hash mismatch'}
    New-Item -ItemType Directory $scratch | Out-Null
    Copy-Item $archive (Join-Path $scratch 'interop.zip')
    Expand-Archive (Join-Path $scratch 'interop.zip') (Join-Path $scratch 'bin')
    $s=[Diagnostics.ProcessStartInfo]::new();$s.FileName=Join-Path $scratch 'bin\TrashProbe.exe'
    $s.UseShellExecute=$false;$s.CreateNoWindow=$true;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true
    # Assign $p only after a successful start so cleanup never touches an unstarted process.
    $proc=[Diagnostics.Process]::new();$proc.StartInfo=$s;[void]$proc.Start();$p=$proc
    $stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
    if(-not $p.WaitForExit(30000)){$p.Kill();$p.WaitForExit();throw 'Owned recycle probe timeout'}
    $result.exitCode=$p.ExitCode;$result.stdout=$stdout.GetAwaiter().GetResult();$result.stderr=$stderr.GetAwaiter().GetResult()
    $result.success=$p.ExitCode -eq 0
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if($p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    [IO.File]::WriteAllText((Join-Path $Share $options.completion),($result|ConvertTo-Json -Depth 10))
}
