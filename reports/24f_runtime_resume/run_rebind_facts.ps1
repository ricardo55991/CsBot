$ErrorActionPreference='Stop'
$testSource='tests/CsBotManager.Tests/CertifiedRouteRebind2B1024FTests.cs'
$tests=[regex]::Matches((Get-Content $testSource -Raw),'\[Fact\]\s+public void (\w+)\(') | ForEach-Object { $_.Groups[1].Value }
$bin=(Resolve-Path 'tests/CsBotManager.Tests/bin/Release/net10.0').Path
foreach($dep in 'xunit.abstractions.dll','xunit.core.dll','xunit.assert.dll','CsBotManager.dll'){
 [void][Reflection.Assembly]::LoadFrom((Join-Path $bin $dep))
}
$assembly=[Reflection.Assembly]::LoadFrom((Join-Path $bin 'CsBotManager.Tests.dll'))
$type=$assembly.GetType('CsBotManager.Tests.PositioningV3TrSingleAuthority2B1019Tests', $true)
$results=@(foreach($name in $tests){
 try {
  $method=$type.GetMethod($name)
  if($null -eq $method){throw "Test method missing: $name"}
  [void]$method.Invoke([Activator]::CreateInstance($type),@())
  @{method=$name;status='passed'}
 } catch {
  @{method=$name;status='failed';error=$_.Exception.GetBaseException().ToString()}
 }
})
$failed=@($results | Where-Object status -eq 'failed')
$report=@{data_nature='REAL'; fixture_nature='SYNTHETIC'; runner='Direct invocation of compiled parameterless xUnit Facts'; discovered=$tests.Count; passed=$results.Count-$failed.Count; failed=$failed.Count; results=$results; assembly_sha256=(Get-FileHash (Join-Path $bin 'CsBotManager.Tests.dll')).Hash.ToLowerInvariant(); production_sha256=(Get-FileHash (Join-Path $bin 'CsBotManager.dll')).Hash.ToLowerInvariant()}
$report | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 "$PSScriptRoot/test_result.json"
$failed | ForEach-Object { $_.method + ': ' + ($_.error -split [Environment]::NewLine)[0] }
Write-Output "$($report.passed)/$($report.discovered) passed"
if($failed.Count -ne 0 -or $results.Count -ne 20){exit 1}

