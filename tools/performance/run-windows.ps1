param([string]$Share = '\\tsclient\reloaded-perf')
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$options = Get-Content (Join-Path $Share 'options.json') -Raw | ConvertFrom-Json
$completion = Join-Path $Share $options.completion
$scratch = Join-Path $env:TEMP ('reloaded-phase0-' + [Guid]::NewGuid().ToString('N'))
$rows = [Collections.Generic.List[object]]::new()
$result = [ordered]@{ success=$false; rows=$rows; samplesPerCase=$options.samples; fixtureFilesystem='NTFS'; isolatedProfileAbsentBefore=$false }
$profile = Join-Path $env:APPDATA 'Reloaded-Mod-Loader-II'

function Invoke-Harness([string]$Exe, [string[]]$Arguments, [int]$TimeoutSeconds = 45) {
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $Exe
    $start.Arguments = ($Arguments | ForEach-Object { '"' + $_.Replace('"','\"') + '"' }) -join ' '
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $p = [Diagnostics.Process]::new()
    $p.StartInfo = $start
    try {
        [void]$p.Start()
        $stdout = $p.StandardOutput.ReadToEndAsync()
        $stderr = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit($TimeoutSeconds * 1000)) {
            $p.Kill()
            $p.WaitForExit()
            throw "Harness timeout: $($Arguments -join ' ')"
        }
        $output = $stdout.GetAwaiter().GetResult()
        $errorText = $stderr.GetAwaiter().GetResult()
        if ($p.ExitCode -ne 0) { throw "Harness failed ($($p.ExitCode)): $errorText $output" }
        return $output
    } finally { $p.Dispose() }
}

function Measure-Case([string]$Exe, [string]$Fixture, [string]$Case, [int]$N, [string]$ProfileName, [bool]$Prepare) {
    $samples = [Collections.Generic.List[object]]::new()
    for ($i = -1; $i -lt $options.samples; $i++) {
        if ($Prepare) { [void](Invoke-Harness $Exe @('prepare', $Fixture, $Case)) }
        $sample = Invoke-Harness $Exe @('measure', $Fixture, $Case) | ConvertFrom-Json
        if ($i -ge 0) { $samples.Add($sample) }
    }
    $expected = switch ($Case) {
        'double-discovery' { 2 * $N }
        'dependencies' { $N - [Math]::Ceiling($N / 10.0) }
        'services' { 2 * $N + 1 }
        'runtime-enumeration' { 1 }
        default { $N }
    }
    foreach ($sample in $samples) {
        if ($sample.resultCount -ne $expected) { throw "Invalid count in $Case : $($sample.resultCount) vs $expected" }
        if ($Case -eq 'refresh') {
            $events = 0
            if ($sample.notifications -ne $events) { throw "Unexpected refresh events" }
        }
        if ($Case -eq 'launcher-refresh-edited' -and ($sample.notifications -ne 1 -or $sample.rebuilds -ne 1)) {
            throw "Edited config snapshot did not publish/rebuild exactly once"
        }
        if ($Case -eq 'launcher-refresh' -and ($sample.notifications -ne 0 -or $sample.rebuilds -ne 0)) {
            throw "Unchanged metadata refresh triggered collection events or view-model rebuilds"
        }
    }
    $times = @($samples | ForEach-Object { $_.elapsedMs } | Sort-Object)
    $allocations = @($samples | ForEach-Object { $_.allocatedBytes } | Sort-Object)
    $middle = [int][Math]::Floor($times.Count/2)
    $median = if ($times.Count % 2) { $times[$middle] } else { ($times[$middle-1]+$times[$middle])/2 }
    $medianAllocated = if ($times.Count % 2) { $allocations[$middle] } else { ($allocations[$middle-1]+$allocations[$middle])/2 }
    $row = [ordered]@{ mods=$N; profile=$ProfileName; case=$Case; medianMs=$median; minMs=$times[0]; maxMs=$times[-1]; medianAllocatedBytes=$medianAllocated; samples=@($samples.ToArray()) }
    $rows.Add($row)
    [IO.File]::AppendAllText((Join-Path $Share ($options.completion + '.progress.jsonl')), (($row | ConvertTo-Json -Depth 8 -Compress) + "`n"))
}

try {
    if (Test-Path $profile) { throw 'Existing Reloaded profile found; use an isolated Windows account.' }
    $result.isolatedProfileAbsentBefore = $true
    $result.timestampUtc = [DateTime]::UtcNow.ToString('o')
    $os = Get-CimInstance Win32_OperatingSystem
    $result.windows = $os.Caption
    $result.build = $os.BuildNumber
    $result.memoryBytes = [long]$os.TotalVisibleMemorySize * 1024
    $result.cpu = @(Get-CimInstance Win32_Processor | Select-Object Name, NumberOfCores, NumberOfLogicalProcessors)
    $manifest = Get-Content (Join-Path $Share 'bundle.json') -Raw | ConvertFrom-Json
    $result.sourceCommit = $manifest.sourceCommit
    $result.harnessSourceSha256 = $manifest.harnessSourceSha256
    $archive = Join-Path $Share 'bundle.zip'
    if ((Get-FileHash $archive -Algorithm SHA256).Hash -ne $manifest.sha256) { throw 'Bundle hash mismatch' }
    New-Item -ItemType Directory $scratch | Out-Null
    Copy-Item $archive (Join-Path $scratch 'bundle.zip')
    Expand-Archive (Join-Path $scratch 'bundle.zip') (Join-Path $scratch 'bin')
    $portable = Join-Path $scratch 'bin\portable\Reloaded.Mod.Performance.exe'
    $windows = Join-Path $scratch 'bin\windows\Reloaded.Mod.Performance.Windows.exe'
    $portableCases = @{
        clean=@('discovery','double-discovery','dependencies','sort','app-list','refresh','services','runtime-enumeration')
        metadata=@('discovery','refresh')
        malformed=@('discovery','double-discovery')
        large=@('discovery','services','runtime-enumeration')
    }
    foreach ($n in $options.sizes) {
        foreach ($profileName in $options.profiles) {
            $fixture = Join-Path $scratch ("mods-$n-$profileName")
            [void](Invoke-Harness $portable @('generate', $fixture, "$n", $profileName))
            if ($options.includePortable) {
                $cases = if ($options.smoke) { $portableCases.clean } else { $portableCases[$profileName] }
                foreach ($case in $cases) { Measure-Case $portable $fixture $case $n $profileName $false }
            }
            if ($options.includeWindows -and $profileName -eq 'metadata') {
                $windowsCases = if ($options.windowsCases) { @($options.windowsCases) } else { @('loader-assets','loader-mixed-cached','loader-mixed-fresh','launcher-init','launcher-refresh') }
                foreach ($case in $windowsCases) {
                    Measure-Case $windows $fixture $case $n $profileName $true
                }
            }
            if ($options.includeWindows -and $profileName -in @('malformed','large')) {
                Measure-Case $windows $fixture 'loader-assets' $n $profileName $true
            }
        }
    }
    $result.mappingProbe = Invoke-Harness $windows @('probe', $fixture, 'mapping-probe') | ConvertFrom-Json
    $result.runtimeInstallerNullProbe = Invoke-Harness $portable @('measure', $fixture, 'runtime-install-null') | ConvertFrom-Json
    $result.success = $true
} catch {
    $result.error = $_.ToString()
    $result.scriptStack = $_.ScriptStackTrace
} finally {
    # Clean the exact temporary directory owned by this run. The harness separately owns its profile marker.
    if (Test-Path $scratch) { Remove-Item -LiteralPath $scratch -Recurse -Force }
    $result.reloadedProfileAbsentAfter = -not (Test-Path $profile)
    $result.rows = @($rows.ToArray())
    [IO.File]::WriteAllText($completion, ($result | ConvertTo-Json -Depth 12))
}
