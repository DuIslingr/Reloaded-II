param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$scratch=Join-Path $env:TEMP ('reloaded-r2r-compat-'+[Guid]::NewGuid().ToString('N'))
$result=[ordered]@{success=$false;rows=@()}
function Run-Probe([string]$label,[string]$exe,[string]$arguments='') {
    $s=[Diagnostics.ProcessStartInfo]::new();$s.FileName=$exe;$s.Arguments=$arguments
    $s.UseShellExecute=$false;$s.CreateNoWindow=$true;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true
    $p=[Diagnostics.Process]::new();$p.StartInfo=$s
    try {
        [void]$p.Start();$stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
        if(-not $p.WaitForExit(20000)){$p.Kill();$p.WaitForExit();throw 'Probe timeout'}
        return @{label=$label;exitCode=$p.ExitCode;stdout=$stdout.GetAwaiter().GetResult();stderr=$stderr.GetAwaiter().GetResult()}
    } finally {$p.Dispose()}
}
try {
    $options=Get-Content (Join-Path $Share 'compat-options.json') -Raw | ConvertFrom-Json
    $archive=Join-Path $Share 'compat.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $options.sha256){throw 'Bundle hash mismatch'}
    New-Item -ItemType Directory $scratch | Out-Null
    Copy-Item $archive (Join-Path $scratch 'compat.zip')
    Expand-Archive (Join-Path $scratch 'compat.zip') (Join-Path $scratch 'bin')
    $bin=Join-Path $scratch 'bin';$x86=Join-Path $bin 'x86'
    # Set the ReadyToRun mode explicitly for each probe; do not inherit it from the parent.
    Remove-Item Env:COMPlus_ReadyToRun -ErrorAction SilentlyContinue
    $result.rows+=@(Run-Probe 'x86-IL-control' (Join-Path $x86 'CompatProbe.exe'))
    Copy-Item (Join-Path $bin 'r2r\CompatProbe.dll') (Join-Path $x86 'CompatProbe.dll') -Force
    $result.rows+=@(Run-Probe 'x86-x64-R2R-overlay' (Join-Path $x86 'CompatProbe.exe'))
    $env:COMPlus_ReadyToRun='0'
    $result.rows+=@(Run-Probe 'x86-x64-R2R-disabled' (Join-Path $x86 'CompatProbe.exe'))
    Remove-Item Env:COMPlus_ReadyToRun -ErrorAction SilentlyContinue
    $result.rows+=@(Run-Probe 'x64-R2R-control' (Join-Path $bin 'dotnet\dotnet.exe') ('"'+(Join-Path $bin 'r2r\CompatProbe.dll')+'"'))
    $result.success=$result.rows[0].exitCode -eq 0 -and $result.rows[3].exitCode -eq 0
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    [IO.File]::WriteAllText((Join-Path $Share $options.completion),($result|ConvertTo-Json -Depth 10))
}
