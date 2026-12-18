param([string]$Share='\\tsclient\reloaded-perf')
$ErrorActionPreference='Stop'
$options=Get-Content (Join-Path $Share 'layout-options.json') -Raw | ConvertFrom-Json
$scratch=Join-Path $env:TEMP ('reloaded-layout-'+[Guid]::NewGuid().ToString('N'))
$profile=Join-Path $env:APPDATA 'Reloaded-Mod-Loader-II'
$localProfile=Join-Path $env:LOCALAPPDATA 'Reloaded-Mod-Loader-II'
$result=[ordered]@{success=$false}
$registryBackup=@{}
$p=$null
try {
    if((Test-Path $profile) -or (Test-Path $localProfile)){throw 'Existing Reloaded profile/cache; refusing to overwrite.'}
    New-Item -ItemType Directory $scratch | Out-Null
    foreach($key in @('R2','R2Pack','.r2pack')) {
        $path="HKCU\Software\Classes\$key"; $save=Join-Path $scratch ($key.Replace('.','_')+'.reg')
        if(Test-Path "Registry::$path") { & reg.exe export $path $save /y | Out-Null; if($LASTEXITCODE){throw 'Registry backup failed'}; $registryBackup[$path]=$save }
        else {$registryBackup[$path]=$null}
    }
    $archive=Join-Path $Share 'layout.zip'
    if((Get-FileHash $archive -Algorithm SHA256).Hash -ne $options.sha256){throw 'Bundle hash mismatch'}
    Copy-Item $archive (Join-Path $scratch 'layout.zip')
    Expand-Archive (Join-Path $scratch 'layout.zip') (Join-Path $scratch 'bin')
    $bin=Join-Path $scratch 'bin';$launcher=Join-Path $bin 'launcher'
    $env:DOTNET_ROOT=Join-Path $bin 'dotnet';$env:DOTNET_ROOT_X64=$env:DOTNET_ROOT
    Copy-Item (Join-Path $bin 'app-local-vc\*.dll') $launcher
    foreach($folder in @($profile,$localProfile)) {
        New-Item -ItemType Directory $folder | Out-Null
        Set-Content (Join-Path $folder '.reloaded-layout-owned') $scratch
    }
    $config=@{FirstLaunch=$false;ShowConsole=$false;UseOpaqueWindows=[bool]$options.opaque;LauncherPath=(Join-Path $launcher 'Reloaded-II.exe')}
    foreach($pair in @(@('ApplicationConfigDirectory','Apps'),@('ModConfigDirectory','Mods'),@('ModUserConfigDirectory','UserMods'),@('MiscConfigDirectory','Misc'),@('PluginConfigDirectory','Plugins'))) {
        $folder=Join-Path $scratch $pair[1];New-Item -ItemType Directory $folder | Out-Null;$config[$pair[0]]=$folder
    }
    [IO.File]::WriteAllText((Join-Path $profile 'ReloadedII.json'),($config|ConvertTo-Json))
    $capture=Join-Path $scratch 'capture';New-Item -ItemType Directory $capture | Out-Null
    $env:RELOADED_CLIENT_PROFILE=Join-Path $capture 'client.jsonl';$env:RELOADED_PROFILE_LAYOUT_ONLY='1'
    $s=[Diagnostics.ProcessStartInfo]::new();$s.FileName=$config.LauncherPath;$s.WorkingDirectory=$launcher
    $s.UseShellExecute=$false;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true
    # Assign $p only after a successful start so cleanup never touches an unstarted process.
    $proc=[Diagnostics.Process]::new();$proc.StartInfo=$s;[void]$proc.Start();$p=$proc
    $stdout=$p.StandardOutput.ReadToEndAsync();$stderr=$p.StandardError.ReadToEndAsync()
    if(-not $p.WaitForExit(90000)){$p.Kill();$p.WaitForExit();throw 'Layout capture timeout'}
    $result.exitCode=$p.ExitCode;$result.stdout=$stdout.GetAwaiter().GetResult();$result.stderr=$stderr.GetAwaiter().GetResult()
    if(Test-Path (Join-Path $capture 'layout.json')) {
        $result.layout=Get-Content (Join-Path $capture 'layout.json') -Raw | ConvertFrom-Json
        Copy-Item (Join-Path $capture 'settings.png') (Join-Path $Share ($options.completion+'.png'))
    }
    Copy-Item (Join-Path $capture 'client.jsonl') (Join-Path $Share ($options.completion+'.jsonl'))
    $result.success=$p.ExitCode -eq 0 -and $null -ne $result.layout
} catch {$result.error=$_.ToString();$result.scriptStack=$_.ScriptStackTrace}
finally {
    if($p){if(-not $p.HasExited){$p.Kill();$p.WaitForExit()};$p.Dispose()}
    foreach($path in $registryBackup.Keys) {
        if(Test-Path "Registry::$path"){Remove-Item "Registry::$path" -Recurse -Force}
        if($registryBackup[$path]){& reg.exe import $registryBackup[$path] | Out-Null}
    }
    foreach($folder in @($profile,$localProfile)) {
        $marker=Join-Path $folder '.reloaded-layout-owned'
        if((Test-Path $marker) -and (Get-Content $marker -Raw).Trim() -eq $scratch){Remove-Item -LiteralPath $folder -Recurse -Force}
    }
    $result.profileAbsentAfter=-not (Test-Path $profile)
    $result.localCacheAbsentAfter=-not (Test-Path $localProfile)
    if(Test-Path $scratch){Remove-Item -LiteralPath $scratch -Recurse -Force}
    [IO.File]::WriteAllText((Join-Path $Share $options.completion),($result|ConvertTo-Json -Depth 12))
}
