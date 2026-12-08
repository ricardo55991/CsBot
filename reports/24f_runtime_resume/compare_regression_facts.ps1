param([ValidateSet('baseline','candidate')][string]$Mode)
$ErrorActionPreference='Stop'
$bin=(Resolve-Path 'tests/CsBotManager.Tests/bin/Release/net10.0').Path
[AppContext]::SetData('APP_CONTEXT_BASE_DIRECTORY', $bin)
foreach($dep in 'xunit.abstractions.dll','xunit.core.dll','xunit.assert.dll'){
 [void][Reflection.Assembly]::LoadFrom((Join-Path $bin $dep))
}
$addon='H:/CS2_AI_Server/game/csgo/addons/counterstrikesharp'
[void][Reflection.Assembly]::LoadFrom("$addon/api/CounterStrikeSharp.API.dll")
[void][Reflection.Assembly]::LoadFrom("$addon/shared/BotControllerApi/BotControllerApi.dll")
$dll=if($Mode -eq 'baseline'){'reports/24f_runtime_resume/predeploy_24e/CsBotManager.dll'}else{Join-Path $bin 'CsBotManager.dll'}
$prod=[Reflection.Assembly]::LoadFrom((Resolve-Path $dll).Path)
$tests=[Reflection.Assembly]::LoadFrom((Join-Path $bin 'CsBotManager.Tests.dll'))
$groups=@{
 PositioningV3TrTeamDistributionStaleFix2B1024BTests=@('*')
 GeometricTransitionWaypointProgress2B1024DTests=@('*')
 LastMileExecutionResolution2B1024ETests=@('*')
 PositioningV3LocalRecovery2B1017_3Tests=@('RecoveryNodeReachedIsNotRecoveryCompleted','AwaitingMainRouteProgressCountsAgainstRecoveryTimeout','RecoveryCompletionDoesNotEmitDestinationReached')
 PositioningV3TrSingleAuthority2B1019Tests=@('TrAuthorityCannotGrantCt','TrAuthorityAllowsAtMostOneBot','BombCarrierCannotReceiveAuthority')
}
$results=@(foreach($name in ($groups.Keys | Sort-Object)){
 $type=$tests.GetType("CsBotManager.Tests.$name", $true)
 foreach($method in ($type.GetMethods() | Sort-Object Name)){
  if($method.GetParameters().Count -ne 0 -or !$method.CustomAttributes.Where({$_.AttributeType.FullName -eq 'Xunit.FactAttribute'})){continue}
  if('*' -notin $groups[$name] -and $method.Name -notin $groups[$name]){continue}
  try{
   [void]$method.Invoke([Activator]::CreateInstance($type),@())
   @{method="$name.$($method.Name)";status='passed'}
  }catch{
   @{method="$name.$($method.Name)";status='failed';error=$_.Exception.GetBaseException().ToString()}
  }
 }
})
$loaded=@([AppDomain]::CurrentDomain.GetAssemblies() | Where-Object { $_.GetName().Name -eq 'CsBotManager' })
if($loaded.Count -ne 1 -or $loaded[0].Location -ne $prod.Location){throw 'Unexpected assembly binding'}
$failed=@($results | Where-Object status -eq 'failed')
@{mode=$Mode;data_nature='REAL';runner='Direct compiled xUnit Fact invocation';production_sha256=(Get-FileHash $dll).Hash.ToLowerInvariant();test_assembly_sha256=(Get-FileHash (Join-Path $bin 'CsBotManager.Tests.dll')).Hash.ToLowerInvariant();discovered=$results.Count;passed=$results.Count-$failed.Count;failed=$failed.Count;results=$results} | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 "$PSScriptRoot/regression_$Mode.json"
Write-Output "$Mode $($results.Count-$failed.Count)/$($results.Count)"
$failed | ForEach-Object { $_.method + ': ' + ($_.error -split [Environment]::NewLine)[0] }


