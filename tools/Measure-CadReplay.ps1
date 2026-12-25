param(
    [Parameter(Mandatory=$true)][string]$Plan,
    [Parameter(Mandatory=$true)][string]$Name,
    [string]$PluginDll,
    [string]$AutoCADPath='D:\AutoCAD 2024',
    [ValidateRange(3,40)][int]$Samples=9
)
$ErrorActionPreference = 'Stop'
if ($Name -notmatch '^[a-zA-Z0-9_-]+$') { throw 'Invalid name.' }
$root = Split-Path $PSScriptRoot -Parent
if (-not $PluginDll) { $PluginDll = Join-Path $root 'bin\Release\AutoCAD.AI.Assistant.dll' }
$scratch = Join-Path $env:TEMP ('cadai-time-' + [guid]::NewGuid().ToString('N'))
$output = Join-Path $root 'artifacts\replay-timing'
New-Item -ItemType Directory -Path $scratch,$output -Force | Out-Null
$env:CADAI_PLUGIN_DLL = Join-Path $scratch 'AutoCAD.AI.Assistant.dll'
$env:CADAI_DATA_DIR = Join-Path $scratch 'plugin-data'
$env:CADAI_BENCH_PLAN = Join-Path $scratch 'input.json'
$env:CADAI_BENCH_RESULT = Join-Path $scratch 'samples.jsonl'
Copy-Item -LiteralPath $PluginDll -Destination $env:CADAI_PLUGIN_DLL
Copy-Item -LiteralPath $Plan -Destination $env:CADAI_BENCH_PLAN
$helper = Join-Path $scratch 'NativeReplayTiming.dll'
& (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe') /nologo /target:library /r:System.Web.Extensions.dll "/r:$AutoCADPath\acmgd.dll" "/r:$AutoCADPath\acdbmgd.dll" "/r:$AutoCADPath\accoremgd.dll" "/out:$helper" (Join-Path $PSScriptRoot 'NativeReplayTiming.cs')
if ($LASTEXITCODE -ne 0) { throw 'Cannot build replay helper.' }
$script = Join-Path $scratch 'time.scr'
# No user drawing is opened. Each command checks that the previous undo emptied model space.
$lines = @('FILEDIA','0','(setq timing_paths (getvar "TRUSTEDPATHS"))',
    ('(setvar "TRUSTEDPATHS" (strcat timing_paths ";' + $scratch.Replace('\','/') + '"))'),
    '_.NETLOAD',('"' + $env:CADAI_PLUGIN_DLL.Replace('\','/') + '"'),
    '_.NETLOAD',('"' + $helper.Replace('\','/') + '"'),'(setvar "TRUSTEDPATHS" timing_paths)')
$lines += @('AIREPLAYTIME','_.U') * ($Samples + 2)
$lines += @('_.QUIT','_Y','')
$lines | Set-Content -LiteralPath $script -Encoding ASCII
$log = Join-Path $output ($Name+'.log')
& python (Join-Path $PSScriptRoot 'run_console.py') (Join-Path $AutoCADPath 'accoreconsole.exe') $script $log
if ($LASTEXITCODE -ne 0) { throw "CoreConsole failed. See $log" }
$rows = @(Get-Content -LiteralPath $env:CADAI_BENCH_RESULT -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
foreach ($row in $rows) { if ($row.error) { throw $row.error } }
if ($rows.Count -ne $Samples + 2) { throw "Missing samples. See $log" }
foreach ($key in 'entities','dimensions','hatches','compared','hash') {
    if (@($rows | Select-Object -ExpandProperty $key -Unique).Count -ne 1) { throw "Inconsistent $key across runs." }
}
$measured = @($rows | Select-Object -Skip 2)
$median = [ordered]@{}
foreach ($key in 'prepare_ms','execute_ms','total_ms') {
    $times = @($measured | Select-Object -ExpandProperty $key | Sort-Object)
    $median[$key] = ($times[[int][Math]::Floor(($Samples-1)/2)] + $times[[int][Math]::Floor($Samples/2)]) / 2
}
[ordered]@{ version=[Diagnostics.FileVersionInfo]::GetVersionInfo($env:CADAI_PLUGIN_DLL).FileVersion
    plugin_sha256=(Get-FileHash -LiteralPath $env:CADAI_PLUGIN_DLL).Hash
    input_sha256=(Get-FileHash -LiteralPath $env:CADAI_BENCH_PLAN).Hash
    warmup=2; samples=$measured; median=$median
    scope='Isolated warm CoreConsole. Includes preparation, native drawing, verification and receipt. Excludes startup, network, undo and export.'
} | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output ($Name+'.json')) -Encoding UTF8
$median | ConvertTo-Json
