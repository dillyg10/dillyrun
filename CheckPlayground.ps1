# Run from PowerShell 7 after building. No game process or campaign file is used.
[CmdletBinding()]
param([string]$GameDir)
$ErrorActionPreference='Stop'
if(!$GameDir){
    [xml]$project=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'mod/dillyrun.csproj') -Raw
    $GameDir=$project.Project.PropertyGroup.GameDir.InnerText
}
$g=Join-Path $GameDir 'MelonLoader'
foreach($dir in "$g/net6","$g/Il2CppAssemblies"){
    foreach($file in Get-ChildItem -LiteralPath $dir -Filter *.dll){
        try { [void][Reflection.Assembly]::LoadFrom($file.FullName) } catch [BadImageFormatException] {}
    }
}
$ts=foreach($a in [AppDomain]::CurrentDomain.GetAssemblies()){
    if($a.GetName().Name -notmatch 'Ember|leyline|Assembly-CSharp'){continue}
    try { $a.GetTypes() | Where-Object FullName -like 'Il2CppEmber.*' }
    catch [Reflection.ReflectionTypeLoadException] { $_.Exception.Types | Where-Object FullName -like 'Il2CppEmber.*' }
}
$asm=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $PSScriptRoot 'outputs/dillyrun.dll')))
if($asm.GetReferencedAssemblies().Name -contains 'GuildrunSandboxing'){ throw 'Unexpected dependency on the standalone tools' }
if($asm.GetManifestResourceNames() -notcontains 'Dillyrun.SummaryIcons.rgba.gz'){ throw 'Missing post-combat icons' }
$editor=$asm.GetType('Dillyrun.Playground.Editor',$true)
# The interop interface exposes SetSeed, but the game's run provider throws
# when called directly. Inspect the built startup path without launching Unity.
$module=[Mono.Cecil.ModuleDefinition]::ReadModule((Join-Path $PSScriptRoot 'outputs/dillyrun.dll'))
try {
    $entry=$module.GetType('Dillyrun.Playground.Editor').Methods | Where-Object Name -eq EnterBattle
    $calls=$entry.Body.Instructions | ForEach-Object { if ($_.Operand -is [Mono.Cecil.MethodReference]) { $_.Operand.Name } }
    if ($calls -contains 'SetSeed') { throw 'Playground startup directly calls SetSeed, which RunSessionRandomProvider rejects.' }
    if ($calls -notcontains 'DebugSetCombatSeedOverride') { throw 'Playground lost its combat seed override.' }
    $recorderType=$module.GetType('Dillyrun.UtilityMod')
    $recordFight=$recorderType.Methods | Where-Object Name -eq BeginRecordedFight
    $recordCalls=$recordFight.Body.Instructions | ForEach-Object { if ($_.Operand -is [Mono.Cecil.MethodReference]) { $_.Operand.Name } }
    foreach($method in @('GetAllHeroIds','GetActiveActBossRelics','HasActiveActBossRelic')){
        if($recordCalls -contains $method){throw "Campaign fight start uses the unsafe IL2CPP reader $method"}
    }
    if($recordCalls -notcontains 'get_ActiveActBossRelics' -or $recordCalls -notcontains 'get_Heroes'){
        throw 'Campaign snapshot is missing the concrete roster or act boss data.'
    }
    'Checked campaign fight start uses the concrete hero registry and act boss list.'
    'Checked Playground startup uses the combat seed override without directly seeding the run provider.'
} finally { $module.Dispose() }
$pgHost=$asm.GetType('Dillyrun.Playground.Host',$true)
$source=Get-Content (Join-Path $PSScriptRoot 'mod/Playground/Host.cs') -Raw
$guards=[regex]::Matches($source,'Guard\(typeof\((\w+)\), nameof\((\w+)\),([^;]+)\);')
$guardCount=0
foreach($group in $guards){
    $owner=$ts|Where-Object Name -eq $group.Groups[1].Value
    $handler=$pgHost.GetMethod($group.Groups[2].Value,42)
    foreach($name in [regex]::Matches($group.Groups[3].Value,'"(\w+)"')){
        $method=$owner.GetMethod($name.Groups[1].Value,62)
        if(!$method -or !$handler){ throw "Missing guard $group" }
        if($handler.Name -eq 'AllowPersistence' -and $method.ReturnType.MakeByRefType() -ne $handler.GetParameters()[0].ParameterType){
            throw "Persistence return type changed for $method"
        }
        $guardCount++
    }
}
if($guardCount -lt 20){ throw 'Incomplete campaign isolation' }
foreach($pair in @(@('SandboxBattleUIController','StageReady'),@('MainMenuUIController','MenuReady'))){
    $owner=$ts|Where-Object Name -eq $pair[0]
    $handler=$pgHost.GetMethod($pair[1],42)
    if(!$owner.GetMethod('OnStart',62) -or $handler.GetParameters()[0].ParameterType -ne $owner){ throw "Invalid menu hook $pair" }
}
$session=$pgHost.GetField('editor',42)
$campaign=$pgHost.GetMethod('AllowCampaign',42)
if(!$campaign.Invoke($null,@())){ throw 'Campaign initially disabled' }
try {
    $session.SetValue($null,[System.Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($editor))
    if($campaign.Invoke($null,@())){ throw 'Campaign writes allowed during Playground' }
} finally { $session.SetValue($null,$null) }
if(!$campaign.Invoke($null,@())){ throw 'Campaign access not restored' }
"Checked both menu hooks, $guardCount guards, campaign isolation and standalone independence."
$utility=$asm.GetType('Dillyrun.UtilityMod',$true)
$mod=[System.Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($utility)
$mayRecord=$utility.GetProperty('MayRecord',38)
if(!$mayRecord.GetValue($mod)){throw 'Campaign match recording disabled'}
try {
    $session.SetValue($null,[System.Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($editor))
    if($mayRecord.GetValue($mod)){throw 'Playground can write to campaign history'}
} finally { $session.SetValue($null,$null) }
if(!$mayRecord.GetValue($mod)){throw 'Campaign recording stayed disabled after Playground'}
$recorder=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'mod/HistoryRecorder.cs') -Raw
$bindings=[regex]::Matches($recorder,'(?:Patch|DeclaredMethod)\(typeof\((\w+)\),"([^"]+)"\)?,\s*(?:prefix:Hook\()?nameof\((\w+)\)')
$recorderTargets=$bindings | ForEach-Object { $_.Groups[1].Value+'.'+$_.Groups[2].Value }
foreach($required in 'BattleSimulationService.CreateBattleConfig','BattleSimulationService.OnBattleFinished',
                     'RunSessionService.AbandonRunAsync','EndScreenController.Show'){
    if($recorderTargets -notcontains $required){throw "Missing campaign recording hook $required"}
}
foreach($unsafe in 'RunSessionService.SetRunState','GameRunPersistenceService.OnPlayerDefeated',
                   'RunSessionService.OnChallengeStateChanged'){
    if($recorderTargets -contains $unsafe){throw "Match History still intercepts defeat processing via $unsafe"}
}
foreach($binding in $bindings){
    $owner=$ts|Where-Object Name -eq $binding.Groups[1].Value
    $method=$owner.GetMethod($binding.Groups[2].Value,62)
    $hook=$utility.GetMethod($binding.Groups[3].Value,42)
    if(!$method -or !$hook){throw "Missing match recording hook $binding"}
    if($hook.Name -eq 'HistoryEndScreen' -and $method.GetParameters()[0].Name -ne 'isVictory'){
        throw 'The first end screen argument no longer identifies the run result.'
    }
    foreach($arg in $hook.GetParameters()){
        $expected=switch($arg.Name){
            '__instance' { $owner }
            '__result' { $method.ReturnType }
            default { $method.GetParameters()[[int]$arg.Name.Substring(2)].ParameterType }
        }
        if($arg.ParameterType -ne $expected){throw "Invalid hook parameter $binding $arg"}
    }
}
"Checked $($bindings.Count) match recording hooks and Playground exclusion."
$hooks=[regex]::Matches((Get-Content (Join-Path $PSScriptRoot 'mod/Playground/Editor.cs') -Raw),'Hook\(typeof\((\w+)\),"([^"]+)",nameof\((\w+)\)')
if($hooks.Count -eq 0){throw 'No editor hooks found.'}
foreach($h in $hooks) {
 $t=$ts|Where-Object Name -eq $h.Groups[1].Value
 $method=$t.GetMethod($h.Groups[2].Value,62)
 $patch=$editor.GetMethod($h.Groups[3].Value,42)
 if(!$method -or !$patch){throw "$h missing"}
 foreach($p in $patch.GetParameters()){
 $type=if($p.Name -eq '__instance'){$t}elseif($p.Name -eq '__result'){$method.ReturnType.MakeByRefType()}else{$method.GetParameters()[[int]$p.Name.Substring(2)].ParameterType}
 if($type -ne $p.ParameterType){throw "Mismatch $h $type $p"}
 }
}
$slot=$ts|Where-Object Name -eq 'PlaceholderSlotView'
$item=$ts|Where-Object Name -eq 'IReadOnlyItemData'
$bind=$slot.GetMethod("SetItemSlot",62,$null,[type[]]@($item,[bool],[bool]),$null)
$postfix=$editor.GetMethod("ItemBound",42)
if(!$bind -or !$postfix -or $postfix.GetParameters()[0].ParameterType -ne $slot -or $postfix.GetParameters()[1].ParameterType -ne $item){throw "Item binding mismatch"}
"Checked $($hooks.Count+1) hook signatures."

# Exercise the actual Harmony prefix without constructing any Unity UI.
$gate=$editor.GetMethod('AllowCampaignChallenges',42)
$live=$editor.GetField('live',42)
if(!$gate.Invoke($null,@())){throw 'Challenge initialization blocked outside Playground'}
try {
    $live.SetValue($null,[System.Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($editor))
    if($gate.Invoke($null,@())){throw 'Sandbox inherited campaign challenge initialization'}
} finally {
    $live.SetValue($null,$null)
}
if(!$gate.Invoke($null,@())){throw 'Campaign challenges stayed disabled after leaving'}
"Campaign challenge initialization allowed before and after the editor, skipped inside it."

# The game's delayed result callback has an inlined boss check. Model only
# its scope here so the tests can run without creating a Unity scene.
$flowType=$ts | Where-Object Name -eq 'BattleFlowUIStateController'
$callback=$flowType.GetNestedType('__c__DisplayClass30_0',48)
$beforePanels=$editor.GetMethod('BeforeResultPanels',42)
$afterPanels=$editor.GetMethod('AfterResultPanels',42)
if(!$callback.GetMethod('_OnStart_b__2',62) -or $beforePanels.GetParameters()[0].ParameterType -ne $callback -or
    $beforePanels.GetParameters()[1].ParameterType -ne [bool].MakeByRefType() -or
    $afterPanels.GetParameters()[0].ParameterType -ne [bool]){throw 'Invalid result panel hooks'}
$inPanels=$editor.GetField('showingResultPanels',42)
$bossCheck=$editor.GetMethod('ShowOrdinaryResults',42)
$sandbox=[System.Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($editor)
try {
    foreach($inPlayground in $false,$true){
        if($inPlayground){$live.SetValue($null,$sandbox)}
        foreach($won in $false,$true){
            $editor.GetField('won',36).SetValue($sandbox,$won)
            foreach($boss in $false,$true){
                $inPanels.SetValue($null,$true)
                $flag=[object[]]@($boss)
                $bossCheck.Invoke($null,$flag)
                if($flag[0] -ne ($boss -and !($inPlayground -and $won))){throw 'Wrong boss victory presentation'}
                $afterPanels.Invoke($null,@($false))
                $flag=[object[]]@($boss)
                $bossCheck.Invoke($null,$flag)
                if($flag[0] -ne $boss){throw 'Result presentation changed boss gameplay'}
            }
        }
    }
} finally {
    $inPanels.SetValue($null,$false)
    $live.SetValue($null,$null)
}
"Verified ordinary Playground victory presentation and unchanged boss flags outside results, on defeat and in campaign."

# Reward restoration is local to the editor. Startup must never patch native
# reward actions or the overloaded quest payout methods.
if($editor.GetMethod('RelicPayoutMethods',42) -or $editor.GetMethod('AllowRelicPayout',42)){
    throw 'Unexpected native reward interception'
}
$instant=$editor.GetMethod('InstantRelic',42)
$payout=$editor.GetMethod('PayoutQuest',42)
foreach($id in @(720,726,731,4039,6001,6005,6013,6018,6029,6034,6038)){
    if(!$instant.Invoke($null,@($id))){throw "Repeat pickup for relic $id"}
}
foreach($id in @(719,723,771,2028,4007,4038,4500,6002,6009,6012,6014,6016,6017)){
    if($instant.Invoke($null,@($id))){throw "Missing native effects for relic $id"}
}
foreach($id in @(701,710,1029,2017,2041,3057,3058,6002)){
    if(!$payout.Invoke($null,@($id))){throw "Repeated quest payout for relic $id"}
}
foreach($id in @(719,1025,2029,3059,4007,4034)){
    if($payout.Invoke($null,@($id))){throw "Missing permanent quest effect for relic $id"}
}
"Verified local relic restore, one-time payouts, recurring effects and party capacity."

# Exercise the picker directly, with no Unity objects or populated tooltips.
$optionType=$asm.GetType('Dillyrun.Playground.Option',$true)
$optionCtor=$optionType.GetConstructors(38)[0]
$optionKind=$asm.GetType('Dillyrun.Playground.Kind',$true)
$addStat=$optionType.GetMethod('AddItemStat',38)
$statType=$addStat.GetParameters()[0].ParameterType
$matchOption=$optionType.GetMethod('Matches',38)
function New-SearchOption([string]$description,[string[]]$stats,[string]$kind='Item'){
    $entry=$optionCtor.Invoke(@([Enum]::Parse($optionKind,$kind),1,'Test Blade',$description,$null,$null))
    foreach($stat in $stats){[void]$addStat.Invoke($entry,@([Enum]::Parse($statType,$stat)))}
    return $entry
}
function Assert-SearchMatch($entry,[string]$text,[bool]$expected){
    $terms=$text.Trim().Split(' ',[StringSplitOptions]::RemoveEmptyEntries)
    if($matchOption.Invoke($entry,@($terms,$null)) -ne $expected){throw "Unexpected picker result for '$text'"}
}
foreach($stat in [Enum]::GetNames($statType)){
    if($stat -eq 'None'){continue}
    $caption=$editor.GetMethod('StatCaption',42).Invoke($null,@([Enum]::Parse($statType,$stat)))
    Assert-SearchMatch (New-SearchOption '' @($stat)) $caption $true
}
$speedOnly=New-SearchOption 'On [auto attack,]<bold> inflict Burn.' @('AttackSpeed','OmniVamp')
Assert-SearchMatch $speedOnly 'omnivamp' $true
Assert-SearchMatch $speedOnly '  Attack  SPEED ' $true
Assert-SearchMatch $speedOnly 'blade omnivamp burn' $true
Assert-SearchMatch $speedOnly 'attack' $false
Assert-SearchMatch (New-SearchOption 'Gain [8 Attack Speed]<attackspeed>.' @('AttackRange')) 'attack' $false
Assert-SearchMatch (New-SearchOption 'Gain [4 Attack]<attack>.' @('MoveSpeed')) 'attack speed' $false
Assert-SearchMatch (New-SearchOption 'Gain [4 Attack]<attack>.' @('AttackSpeed')) 'attack' $true
Assert-SearchMatch (New-SearchOption '' @('Attack','AttackSpeed')) ' ATTACK ' $true
Assert-SearchMatch (New-SearchOption 'Gain attack speed.' @() 'Relic') 'attack' $true
"Verified all base stat captions, multi-word item search and the Attack exception."

# Exercise the same histories used by live Advanced Stats and Show recap.
$historyType=$utility.GetNestedType('DamageHistory',32)
$chooseMode=$utility.GetMethod('SelectStatMode',36)
$chartValue=$utility.GetMethod('Value',36)
$fieldHero=[Activator]::CreateInstance($historyType)
foreach($mode in 0..3){
    if(!$fieldHero.VisibleIn($mode)){throw 'Field hero hidden in Advanced Stats'}
}
foreach($column in 0,4,5,6,7,8){
    $series=[Activator]::CreateInstance($historyType)
    $series.IsBackup=$true
    $relic=[Activator]::CreateInstance($historyType)
    $relic.IsRelic=$true
    $series.AddSample([int[]]::new(9))
    foreach($mode in 0..3){
        if($series.ShowPortrait($mode) -or $relic.ShowPortrait($mode)){throw 'Inactive reserve or relic appeared in Advanced Stats'}
    }
    $sample=[int[]]::new(9)
    $sample[$column]=12
    $series.AddSample($sample)
    $relic.AddSample($sample)
    $expected=if($column -eq 0){0}elseif($column -lt 7){1}else{2}
    $category=$column-@(0,4,7)[$expected]
    foreach($mode in 0..3){
        if(!$series.ShowPortrait($mode)){throw "Contributing reserve disappeared on tab $mode"}
        if($relic.ShowPortrait($mode) -ne ($mode -eq $expected)){throw "Wrong relic visibility on tab $mode"}
        if($series.VisibleIn($mode) -ne ($mode -eq $expected)){
            throw "Wrong visibility for chart column $column in mode $mode"
        }
    }
    $chooseMode.Invoke($mod,@($expected))
    if($chartValue.Invoke($mod,@($series,$category,0)) -ne 0 -or
       $chartValue.Invoke($mod,@($series,$category,1)) -ne 12){throw 'Incorrect backup total'}
}
"Verified backup and relic visibility and totals across chart categories."

$upgradeType=$utility.GetNestedType('UpgradeCounts',32)
foreach($keyword in 'Rush','Stall'){
    $card=[Activator]::CreateInstance($upgradeType)
    $card.Counts="<color=#f9f39a>$keyword</color> Active: 3"
    $summary="On $keyword trigger, gain 2 Defense."
    $detail="$summary`n$keyword Triggered: 15"
    $card.LastText=$card.Remember($summary)
    $null=$card.Remember($detail)
    foreach($body in $detail,$summary,"On <b>$keyword</b> trigger, gain 2 Defense.",$detail,$summary){
        $card.LastText=$card.Restore($body)
        if($card.LastText -cne "$body`n$($card.Counts)"){throw "Lost $keyword count while switching upgrade text"}
        if($card.Restore($card.LastText) -cne $card.LastText){throw "Duplicate $keyword count"}
    }
    if($card.Restore("$summary`n$keyword Active: 1") -cne "$summary`n$($card.Counts)"){throw 'Stale upgrade count'}
    if($card.Restore('Gain 5 Magic.') -cne 'Gain 5 Magic.'){throw 'Counts leaked to another upgrade'}
    if($card.Remember('') -ne ''){throw 'Empty upgrade details gained a counter'}
}
"Verified Rush and Stall counts through hover, Shift, repeated updates and card reuse."

$format=$asm.GetType('Dillyrun.Playground.TrackingText',$true).GetMethod('Format',40)
$tracking=[Collections.Generic.Dictionary[string,long]]::new()
$tracking['channel1']=50
$key=[Func[int,string]]{param($id) "channel$id"}
$text='Stone Skin Triggers: [1]<datatracking> / [{0}]<datatracking> / [rush+stall]<globaldatatracking>'
$actual=$format.Invoke($null,@($text,([string[]]@('rush','stall')),([int[]]@(3,7)),$tracking,$key))
if($actual -ne 'Stone Skin Triggers: 50 / 50 / 10'){throw "Wrong tracked text $actual"}
"Stone Skin, numeric channels, localization slots and combined counters OK."

$adjust=$asm.GetType('Dillyrun.Playground.StatAdjustment',$true)
$find=$adjust.GetMethod('Find',40)
$commit=$adjust.GetMethod('Commit',40)
# Q16 flat-bonus and total multipliers round separately in CharacterStat.
$preview=[Func[int,int]]{param($n)
  $flat=([long]$state.bonus+$n)*($state.flat+65536L)
  [int](((($state.base*65536L+$flat)*($state.total+65536L))+32768L) -shr 32)
}
$read=[Func[int]]{$preview.Invoke(0)}
$add=[Action[int]]{param($n) $state.writes++; $state.bonus+=$n}
foreach($pair in @(@(0,0,8,0,0),@(35,0,127,0,0),@(1068,0,456,0,0),@(5,0,14,0,0),
                   @(40,0,93,0,-13107),@(40,0,20,16384,0),@(40,0,8,16384,-13107),
                   @(0,0,101,0,65536),@(0,0,33,0,-65536),@(0,524288,8,0,0))){
 $state=@{base=$pair[0];bonus=$pair[1];flat=[long]$pair[3];total=[long]$pair[4];writes=0}
 $goal=[int]$pair[2]
 $delta=$find.Invoke($null,@($goal,$read.Invoke(),$state.flat,$state.total,$preview))
 if($state.writes -or $state.bonus -ne $pair[1]){throw 'Stat preview modified the live hero'}
 if($state.total -in @(65536,-65536)){
   if($null -ne $delta){throw 'Impossible edit returned a bonus'}
 }elseif($null -eq $delta -or !$commit.Invoke($null,@($goal,$delta,$add,$read)) -or
          $read.Invoke() -ne $goal -or $state.writes -ne 1){throw "Setting stat failed $pair"}
}
$state=@{base=0;bonus=0;flat=0L;total=0L;writes=0}
foreach($goal in 89,8,8,0,8){
 $delta=$find.Invoke($null,@($goal,$read.Invoke(),0L,0L,$preview))
 if(!$commit.Invoke($null,@($goal,$delta,$add,$read)) -or $state.bonus -ne $goal){throw "Incorrect Magic adjustment for $goal"}
}
if($state.writes -ne 4){throw 'An unchanged stat added a bonus'}
$bad=[Func[int,int]]{param($n) [int]($n -shr 16)}
if($null -ne $find.Invoke($null,@(8,0,0L,0L,$bad))){throw 'Tiny apparent response amplified into a huge bonus'}
$mismatch=[Func[int]]{if($state.bonus -eq 9){524288}else{$state.bonus}}
if($commit.Invoke($null,@(9,1,$add,$mismatch)) -or $state.bonus -ne 8){throw 'Refresh mismatch was not rolled back'}
"Magic 89 to 8, oversized prior edits, HP, mana regen, percentages and post-refresh rollback OK."
$targets=$asm.GetType('Dillyrun.Playground.CardTargets',$true)
$mana=$targets.GetMethod('ManaStat',40)
foreach($left in -100,0){
 foreach($offset in 0,100,129,135,180,200){
  $expected=if($offset -gt 130){'ManaRegen'}else{'MaxMana'}
  $actual=$mana.Invoke($null,@([single]($left+$offset),[single]$left,[single]200))
  if($actual.ToString() -ne $expected){throw "Wrong mana target at offset $offset"}
 }
}
$resolve=$targets.GetMethod('EquipmentIndex',40)
# A recycled placeholder can report index zero on the second copy of an item.
if($resolve.Invoke($null,@($false,0,1,2)) -ne 1 -or $resolve.Invoke($null,@($true,1,0,2)) -ne 1){throw 'Wrong occupied slot'}
if($resolve.Invoke($null,@($true,0,1,2)) -ne 0 -or $resolve.Invoke($null,@($true,5,4,2)) -ne -1){throw 'Invalid slot mapping'}
$scaling=$editor.GetNestedType('ItemScaling',32)
$rule=$scaling.GetConstructor(52,$null,[type[]]@([int],[int]),$null).Invoke(@(4,3))
$bonus=$scaling.GetMethod('Bonus',36)
if($bonus.Invoke($rule,@(2)) -ne 0 -or $bonus.Invoke($rule,@(3)) -ne 4 -or $bonus.Invoke($rule,@(8)) -ne 8){throw 'Incorrect item bonus intervals'}
"Mana hit regions, native and fallback equipment slot indices, and item bonus intervals OK."

$type=$asm.GetType('Dillyrun.Playground.Setup',$true)
$historySetup=[Activator]::CreateInstance($type,$true)
$historyBattle=$asm.GetType('Dillyrun.Playground.HistoryBattle',$true)
$type.GetField('History',36).SetValue($historySetup,[Activator]::CreateInstance($historyBattle,$true))
$canOpen=$pgHost.GetProperty('CanOpen',42)
$playHistory=$pgHost.GetMethod('Play',42)
if($canOpen.GetValue($null) -or $playHistory.Invoke($null,@($historySetup)) -or $session.GetValue($null)){
    throw 'History replay accepted without a live main menu'
}
if($source -match 'QuitToMenuButton|NavigationUIController|queuedBattle'){
    throw 'Playground must not quit a campaign to launch a replay'
}
try {
    $session.SetValue($null,[System.Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($editor))
    if($canOpen.GetValue($null) -or $playHistory.Invoke($null,@($historySetup))){throw 'Nested Playground launch accepted'}
} finally { $session.SetValue($null,$null) }
"History replay blocked outside the main menu and during Playground."
$holdType=$asm.GetType('Dillyrun.Playground.ClearHold',$true)
$hold=[Activator]::CreateInstance($holdType,$true)
$updateHold=$holdType.GetMethod('Update',36)
$progress=$holdType.GetProperty('Progress',36)
function Test-ClearFrame([single]$now,[bool]$pressed,[bool]$held,[bool]$allowed,[bool]$expected,[single]$fill){
 if($updateHold.Invoke($hold,@($now,$pressed,$held,$allowed)) -ne $expected -or
    [Math]::Abs($progress.GetValue($hold)-$fill) -gt 0.0001){throw "Unexpected Clear button behavior at $now"}
}
Test-ClearFrame 0 $true $true $false $false 0
Test-ClearFrame 3 $false $true $true $false 0
Test-ClearFrame 4 $true $true $true $false 0
Test-ClearFrame 5 $false $true $true $false 0.5
Test-ClearFrame 5.99 $false $false $true $false 0
Test-ClearFrame 6 $true $true $true $false 0
Test-ClearFrame 7 $false $true $false $false 0
Test-ClearFrame 9 $false $true $true $false 0
Test-ClearFrame 10 $true $true $true $false 0
Test-ClearFrame 11.99 $false $true $true $false 0.995
Test-ClearFrame 12 $false $true $true $true 1
Test-ClearFrame 13 $false $true $true $false 1
Test-ClearFrame 14 $false $false $true $false 0
"Clear requires a fresh two-second hold, cancels on release or exit, and fires once."
$path=Join-Path $PSScriptRoot "outputs/test-$([guid]::NewGuid()).json"
try {
 $load=$type.GetMethod('Load',40)
 $save=$type.GetMethod('Save',36)
 $blank=$load.Invoke($null,@([string]$path))
 if($blank.Heroes.Count -or $blank.Relics.Count -or $blank.Inventory.Count -or $blank.Stage -ne 30000 -or $blank.EndlessFloor -ne 1){throw "Not empty"}
 $json='{"Stage":101301,"Heroes":[{"Id":3,"B":301,"A":12,"S":34,"X":2,"Y":1,"Reserve":-1,"Equipment":[0,1002,1003]},{"Id":8,"B":801,"Reserve":1}],"Inventory":[1004],"Relics":[2001,2002],"Counters":[5,8,93]}'
 [IO.File]::WriteAllText($path,$json)
 $layout=$load.Invoke($null,@([string]$path))
 $save.Invoke($layout,@([string]$path))
 $s=$load.Invoke($null,@([string]$path))
 if($s.Heroes[0].Rank -ne 4 -or $s.Heroes[1].Rank -ne 2 -or $s.Heroes[1].Reserve -ne 1 -or $s.Heroes[0].Equipment[1] -ne 1002 -or $s.Counters[2] -ne 93 -or $s.Relics.Count -ne 2 -or $s.Stage -ne 101301){throw 'Roundtrip mismatch'}
 "Setup round trip OK."
 if($s.Counters.Length -ne 4 -or $s.Counters[3] -ne 0 -or $s.Heroes[0].Triggers.Length -ne 4){throw 'Legacy counter migration failed'}
 if($s.InventoryTriggers.Count -ne 1 -or $s.Heroes[0].EquipmentTriggers.Length -ne 3){throw 'Missing legacy item counts'}
 $s.Inventory.Add(1002)
 $s.InventoryTriggers.Add(7)
 $s.Heroes[0].EquipmentTriggers[1]=23
 $s.Heroes[0].StatBonuses[1]=-100
 $s.Heroes[0].StatBonuses[12]=9
 $s.Shards=73
 $s.Counters[3]=12
 $s.Heroes[0].Triggers=[int[]]@(8,7,6,5)
 $save.Invoke($s,@([string]$path))
 $s=$load.Invoke($null,@([string]$path))
 if($s.Shards -ne 73 -or $s.Counters[2] -ne 93 -or $s.Counters[3] -ne 12 -or $s.Heroes[0].Triggers[2] -ne 6){throw 'Trigger and shard persistence failed'}
 if($s.Heroes[0].EquipmentTriggers[1] -ne 23 -or $s.InventoryTriggers[1] -ne 7 -or $s.Heroes[0].StatBonuses[1] -ne -100 -or $s.Heroes[0].StatBonuses[12] -ne 9){throw 'Item and stat persistence failed'}
 "Duplicate equipment, independent item counts, max HP and mana regen edits persisted."
 "Independent shard balance, generated shards, rerolls, triggers and legacy migration OK."
 $position=$type.GetMethod("FloorPosition",40)
 foreach($floor in 1..12){
   $result=$position.Invoke($null,@($floor,([int[]]@(6,6))))
   if($result.Item1 -ne [math]::Floor(($floor-1)/6) -or $result.Item2 -ne (($floor-1)%6)){throw "Incorrect floor cursor $floor"}
 }
 "All 12 floor positions OK."
 if($null -ne $s.Enemies){throw 'Legacy layout should use the original enemies'}
 $plan=$asm.GetType('Dillyrun.Playground.EnemyPlan',$true)
 $drop=$plan.GetMethod('Drop',40)
 $valid=$plan.GetMethod('Valid',40)
 $match=$plan.GetMethod('Match',40)
 $scale=$plan.GetMethod('ScaleBonus',40)
 foreach($x in -1..7){
   foreach($y in -1..8){
     $inside=$plan.GetMethod('InBounds',40).Invoke($null,@($x,$y,7,8))
     if($inside -ne ($x -ge 0 -and $x -lt 7 -and $y -ge 4 -and $y -lt 8)){throw "Bad enemy half at $x, $y"}
   }
 }
 $group=[Activator]::CreateInstance($type.GetProperty('Enemies').PropertyType)
 $first=[Activator]::CreateInstance($plan)
 $first.Id=302001
 $first.X=3
 $first.Y=4
 $first.Direction=5
 $first.Bonuses[2]=101
 $group.Add($first)
 $second=[Activator]::CreateInstance($plan)
 $second.Id=302001
 $second.Bonuses[2]=-13
 $second.Scaling[3]=20
 foreach($cell in @(@(3,4),@(3,3),@(-1,4),@(6,8))){
   if($null -ne $drop.Invoke($null,@($group,$second,$cell[0],$cell[1],7,8,$false))){throw 'Accepted occupied or off-board drop'}
 }
 $both=$drop.Invoke($null,@($group,$second,6,7,7,8,$false))
 if($group.Count -ne 1 -or $both.Count -ne 2 -or !$valid.Invoke($null,@($both,7,8))){throw 'Failed to add second enemy'}
 $moved=$drop.Invoke($null,@($both,$both[1],0,4,7,8,$false))
 if($both[1].X -ne 6 -or $moved[1].X -ne 0 -or $moved[1].Y -ne 4 -or $moved[0].X -ne 3){throw 'Move changed the wrong instance'}
 $s.Enemies=$moved
 $save.Invoke($s,@([string]$path))
 $s=$load.Invoke($null,@([string]$path))
 if($s.Enemies.Count -ne 2 -or $s.Enemies[0].Direction -ne 5 -or $s.Enemies[0].Bonuses[2] -ne 101 -or $s.Enemies[1].Bonuses[2] -ne -13 -or $s.Enemies[1].Scaling[3] -ne 20){throw 'Independent enemy stats did not persist'}
 $one=$drop.Invoke($null,@($s.Enemies,$s.Enemies[0],0,0,7,8,$true))
 if($one.Count -ne 1 -or $one[0].Bonuses[2] -ne -13){throw 'Deleted the wrong enemy'}
 $none=$drop.Invoke($null,@($one,$one[0],0,0,7,8,$true))
 $blank.Enemies=$none
 $save.Invoke($blank,@([string]$path))
 $emptyBoard=$load.Invoke($null,@([string]$path))
 if($null -eq $emptyBoard.Enemies -or $emptyBoard.Enemies.Count -ne 0){throw 'Lost a deliberately empty formation'}
 $both[1].X=3
 $both[1].Y=4
 if($valid.Invoke($null,@($both,7,8))){throw 'Accepted overlapping saved positions'}
 "Enemy half, duplicate monsters, invalid drops, move, delete and per-instance stats OK."
 if($match.Invoke($null,@(1,10,3,1,10,3)) -ne 0 -or
    $match.Invoke($null,@(1,10,3,1,10,2)) -le $match.Invoke($null,@(1,10,3,1,9,3)) -or
    $match.Invoke($null,@(2,8,1,2,8,1)) -ne 0 -or
    $match.Invoke($null,@(3,1,0,3,1,0)) -ne 0 -or
    $match.Invoke($null,@(0,1,3,2,1,3)) -le $match.Invoke($null,@(0,1,3,0,3,3))){throw 'Wrong floor or variant preference'}
 if($scale.Invoke($null,@(125,100.0,200.0)) -ne 125 -or $scale.Invoke($null,@(75,150.0,50.0)) -ne -50 -or
    $scale.Invoke($null,@(0,0.0,50.0)) -ne 0 -or $scale.Invoke($null,@(50,50.0,50.0)) -ne 0){throw 'Incorrect enemy scaling'}
 "Native stage, trial and Endless preferences and fallback scaling OK."
 if($s.EndlessFloor -ne 1){throw "Legacy floor should default to one"}
 $index=$type.GetProperty("EndlessIndex",36)
 foreach($floor in 1,2,3,4,40,101){
   $s.EndlessFloor=$floor
   $save.Invoke($s,@([string]$path))
   $s=$load.Invoke($null,@([string]$path))
   if($s.EndlessFloor -ne $floor -or $index.GetValue($s) -ne ($floor-1)){throw "Endless floor $floor failed"}
 }
 "Endless floor persistence and zero-based conversion OK."
 $empty=$type.GetMethod('WithoutTeam',36).Invoke($s,@(81))
 if($s.Heroes.Count -ne 2 -or $s.Inventory.Count -ne 2 -or $s.Relics.Count -ne 2){throw "Clear mutated the existing layout before saving"}
 $save.Invoke($empty,@([string]$path))
 $cleared=$load.Invoke($null,@([string]$path))
 if($cleared.Enemies.Count -ne 2 -or $cleared.Enemies[1].Bonuses[2] -ne -13){throw "Clear changed enemy layout"}
 if($cleared.Heroes.Count -or $cleared.Inventory.Count -or $cleared.InventoryTriggers.Count -or $cleared.Relics.Count){throw "Clear left heroes, items, triggers or relics behind"}
 if($cleared.Stage -ne 101301 -or $cleared.EndlessFloor -ne 101 -or $cleared.Shards -ne 81){throw "Clear changed the fight, floor or shard balance"}
 if(($cleared.Counters -join ',') -ne '0,0,0,0' -or ($s.Counters -join ',') -ne '5,8,93,12'){throw "Clear must reset all four counters only in the new layout"}
 "Clear zeroed Rushes, Stalls, Shards Generated and Rerolls, preserving the fight, floor and balance."
 $unit=$s.Heroes[0]
 $set=$unit.GetType().GetMethod("SetUpgrade",36)
 $set.Invoke($unit,@(4,0))
 if(($unit.Triggers -join ',') -ne '8,7,6,0'){throw "Removing S left a trigger"}
 if($unit.Rank -ne 3 -or $unit.A -ne 12 -or $unit.S){throw "S removal failed"}
 $set.Invoke($unit,@(4,34))
 $set.Invoke($unit,@(3,0))
 if(($unit.Triggers -join ',') -ne '8,7,0,0'){throw "Removing A left a trigger"}
 if($unit.Rank -ne 2 -or $unit.B -ne 301 -or $unit.A -or $unit.S){throw "A cascade failed"}
 $set.Invoke($unit,@(3,12))
 $set.Invoke($unit,@(4,34))
 $set.Invoke($unit,@(2,0))
 if(($unit.Triggers -join ',') -ne '8,0,0,0'){throw "Removing B left a trigger"}
 if($unit.Rank -ne 1 -or $unit.B -or $unit.A -or $unit.S -or $unit.Equipment[2] -ne 1003){throw "B cascade failed"}
 "Upgrade removals, dependent ranks and equipment OK."
}finally{if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path}}

try {
 $fit=$type.GetMethod("FitParty",36)
 foreach($max in 3,4,5) {
   $heroList=1..6 | ForEach-Object { @{Id=$_;Reserve=$(if($_ -eq 6){0}else{-1});Equipment=@($_+100)} }
   [IO.File]::WriteAllText($path,(@{Heroes=$heroList}|ConvertTo-Json -Depth 6))
   $s=$load.Invoke($null,@([string]$path))
   $fit.Invoke($s,@($max,(6-$max)))
   $fit.Invoke($s,@($max,(6-$max)))
   $on=@($s.Heroes|Where-Object Reserve -eq -1)
   $bench=@($s.Heroes|Where-Object Reserve -ne -1|ForEach-Object Reserve|Sort-Object -Unique)
   if($on.Length -ne $max -or $bench.Length -ne (6-$max) -or $s.Heroes[5].Reserve -ne 0 -or $s.Heroes[4].Equipment[0] -ne 105){throw "layout migration $max failed"}
   "Verified $max party, $($bench.Length) reserve slots, equipment preserved."
 }
}finally{if(Test-Path -LiteralPath $path){Remove-Item -LiteralPath $path}}
