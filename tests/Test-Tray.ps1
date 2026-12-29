# Run with Windows PowerShell 5.1 after building BatteryTray.exe.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = Split-Path -Parent $PSScriptRoot
$exe = Join-Path $root 'BatteryTray.exe'
$work = Join-Path ([IO.Path]::GetTempPath()) ("battery-tray-" + [guid]::NewGuid())
New-Item -ItemType Directory -Path $work | Out-Null

function Assert-TrayResult($result, $message) {
    if (-not $result) { throw $message }
    Write-Output "PASS $message"
}
try {
    $assembly = [Reflection.Assembly]::Load([IO.File]::ReadAllBytes($exe))
    $type = $assembly.GetType('TrayApp', $true)
    $static = [Reflection.BindingFlags]'Static,NonPublic'
    $tip = $type.GetMethod('FormatTip', $static)
    $now = [DateTime]::SpecifyKind([DateTime]'2026-01-15 16:00:00', 'Local').ToUniversalTime()
    $cases = @(
        @('off|72|17.25|||Off since 06:31', 'GRID OFF since 06:31', 'tomorrow 09:15'),
        @('off|50|1.5|||On since 12:00', 'GRID OFF ', 'today 17:30'),
        @('off|45|49', '49h 00m', '17 Jan 17:00'),
        @('on|76|12.34|61|-3800|On since 16:25', 'Charging 3.8 kW', 'full in 1h 01m'),
        @('on|81||15', 'Grid on', 'Full in 15m'),
        @('on|100|12.5|0|0', '(full)', '12h 30m'),
        @('off|33|NaN', 'GRID OFF', '33%'),
        @('off|33|-2', 'GRID OFF', '33%'),
        @('off|33|unknown', 'GRID OFF', '33%')
    )
    foreach ($case in $cases) {
        $fields = $case[0].Split('|')
        $params = [object[]]::new(4)
        $params[0] = $fields
        $params[1] = $fields[0]
        $params[2] = [int]$fields[1]
        $params[3] = $now
        $value = $tip.Invoke($null, $params)
        Assert-TrayResult ($value.Contains($case[1]) -and $value.Contains($case[2]) -and
            $value.Length -le 63 -and -not $value.Contains('since 12:00') -and
            ($fields[1] -ne '33' -or -not $value.Contains('left'))) $case[0]
    }

    $profile = $assembly.GetType('Profile', $true)
    $configure = $profile.GetMethod('Legacy')
    $settings = Join-Path $work 'settings.ini'
    Copy-Item (Join-Path $root 'settings.example.ini') $settings
    $config = $configure.Invoke($null, [object[]]@([string]$work))
    $query = ($config.Query() | ConvertFrom-Json).template
    Assert-TrayResult ($query.Split('|').Length -eq 6 -and $query.Contains('sensor.inverter_battery_runtime')) 'example settings'
    $custom = Join-Path $work "custom"
    New-Item -ItemType Directory -Path $custom | Out-Null
    [IO.File]::WriteAllLines((Join-Path $custom "settings.ini"), [string[]]@('soc=sensor.example', 'runtime=', 'power=', 'dashboard=/power/overview'))
    $config = $configure.Invoke($null, [object[]]@([string]$custom))
    $query = ($config.Query() | ConvertFrom-Json).template
    Assert-TrayResult ($query.Contains('sensor.example') -and $query.Split('|')[2] -eq '' -and
        $config.Dashboard -eq '/power/overview') 'custom settings'
    foreach ($line in @('soc=', 'grid=bad id', 'wrong=value', 'dashboard=https://example.invalid')) {
        $invalid = Join-Path $work ([guid]::NewGuid().ToString())
        New-Item -ItemType Directory -Path $invalid | Out-Null
        [IO.File]::WriteAllText((Join-Path $invalid "settings.ini"), $line)
        $failed = $false
        try { $configure.Invoke($null, [object[]]@([string]$invalid)) }
        catch { $failed = $_.Exception.GetBaseException() -is [FormatException] }
        Assert-TrayResult $failed "reject $line"
    }

    $config.Token = 'fake.demo.test'
    $config.Server = 'https://example.org'
    $config.Save($work)
    $loaded = $profile::Load($root, $work)
    Assert-TrayResult ($loaded.Token -eq $config.Token -and $loaded.Query() -eq $config.Query() -and
        $loaded.Dashboard -eq $config.Dashboard -and $loaded.Server -eq $config.Server) 'protected profile round trip'
    Assert-TrayResult (-not [IO.File]::ReadAllText((Join-Path $work 'profile.dat')).Contains($config.Token)) 'no plain token'
    Assert-TrayResult ($profile::ResolveToken('https://example.org/', '', $loaded) -eq $config.Token) 'reuse for same server'
    foreach ($server in @('http://example.org','https://elsewhere.invalid','https://example.org:123','https://example.org/other','https://user@example.org')) {
        $failed = $false
        try { $profile::ResolveToken($server, '', $loaded) }
        catch { $failed = $_.Exception.GetBaseException() -is [FormatException] }
        Assert-TrayResult $failed "do not send token to $server"
    }
    $config.Token = 'new.value'
    $config.Save($work)
    Assert-TrayResult ($profile::Load($custom, $work).Token -eq 'new.value') 'replace saved profile'

    $updates = $assembly.GetType('Updates', $true)
    $bytes = [IO.File]::ReadAllBytes($exe)
    $hash = $updates::Hash($bytes)
    $sum = [Text.Encoding]::ASCII.GetBytes("$hash *BatteryTray.exe")
    $version = $assembly.GetName().Version
    $tag = 'v' + $version.ToString(3)
    $data = @{
        tag_name = $tag
        draft = $false
        prerelease = $false
        assets = @(
            @{name='BatteryTray.exe';digest="sha256:$hash"},
            @{name='SHA256SUMS.txt';digest=('sha256:' + $updates::Hash($sum))}
        )
    }
    $release = $updates::Parse(($data | ConvertTo-Json -Depth 5))
    $updates::Verify($release,$bytes,$sum)
    Assert-TrayResult ($updates::VersionOf($tag) -eq $version) 'stable version and verified hashes'
    $client = $updates::Client()
    try {
        Assert-TrayResult ($null -eq $client.DefaultRequestHeaders.Authorization) 'no HA credentials in update requests'
    } finally { $client.Dispose() }
    Assert-TrayResult ($updates::Trusted([Uri]'https://release-assets.githubusercontent.com/file') -and
        -not $updates::Trusted([Uri]'https://github.com.example.org/file') -and
        -not $updates::Trusted([Uri]'http://github.com/file')) 'HTTPS release host allowlist'
    function Assert-Rejected([scriptblock]$test, $label) {
        $rejected = $false
        try { & $test | Out-Null } catch { $rejected = $true }
        Assert-TrayResult $rejected $label
    }
    Assert-Rejected { $updates::VersionOf('v1.0.0-beta') } 'reject beta tag'
    Assert-Rejected { $updates::Verify($release,[byte[]]@(0,1),$sum) } 'reject damaged executable'
    Assert-Rejected { $updates::Verify($release,$bytes,[byte[]]@(0,1)) } 'reject damaged checksum list'
    $data.prerelease = $true
    Assert-Rejected { $updates::Parse(($data | ConvertTo-Json -Depth 5)) } 'reject prerelease'
    $target = Join-Path $work 'test.exe'
    [IO.File]::WriteAllText($target,'previous')
    Assert-Rejected { $updates::Replace($target,$bytes,[version]'9.9.9.0') } 'reject mismatched assembly version'
    $backup = $updates::Replace($target,$bytes,$version)
    Assert-TrayResult ([IO.File]::ReadAllText($backup) -eq 'previous' -and
        (Get-FileHash $target).Hash -eq $hash) 'install verified binary and retain previous file'
    $profile::CheckReadings('off|0||||')
    $profile::CheckReadings('on|100||||')
    foreach ($bad in @('off|NaN','off|101','off|unknown','unknown|60','on|-1')) {
        Assert-Rejected { $profile::CheckReadings($bad) } "reject unusable readings $bad"
    }

    $alertsType = $assembly.GetType('PowerAlerts',$true)
    $alerts = $alertsType::Load($work)
    Assert-TrayResult ($alerts.Grid -and $alerts.Threshold -eq 20) 'default alerts'
    Assert-TrayResult ($alerts.Observe('off',15) -eq '') 'quiet startup during outage'
    Assert-TrayResult ($alerts.Observe('on',40) -match 'restored') 'grid restored'
    Assert-TrayResult ($alerts.Observe('unknown',0) -eq '') 'ignore missing states'
    Assert-TrayResult ($alerts.Observe('off',30) -match 'lost') 'grid loss'
    Assert-TrayResult ($alerts.Observe('off',30) -eq '') 'no repeat on stable grid'
    Assert-TrayResult ($alerts.Observe('off',20.1) -eq '') 'do not round trigger threshold'
    Assert-TrayResult ($alerts.Observe('off',20) -match 'Low battery') 'inclusive low alert'
    Assert-TrayResult ($alerts.Observe('off',24) -eq '' -and $alerts.Observe('off',19) -eq '') 'no repeated alerts near threshold'
    Assert-TrayResult ($alerts.Observe('off',25) -eq '' -and $alerts.Observe('off',19) -match 'Low battery') 'rearm after five points'
    $alerts.Reset()
    $null = $alerts.Observe('on',80)
    Assert-TrayResult ($alerts.Observe('off',10) -match 'lost.*Low battery') 'coalesce simultaneous alerts'
    $alerts.Save($work,$false,0)
    $alerts = $alertsType::Load($work)
    $null = $alerts.Observe('on',90)
    Assert-TrayResult ($alerts.Observe('off',5) -eq '') 'both preferences persist'
    $alerts.Save($work,$false,30)
    $null = $alerts.Observe('on',90)
    Assert-TrayResult ($alerts.Observe('off',30) -match '^Low battery') 'independent low charge alert'

    $legacy = Join-Path $work 'legacy'
    New-Item -ItemType Directory -Path $legacy | Out-Null
    $fake = [Text.Encoding]::UTF8.GetBytes('demo.legacy.test')
    $blob = [Security.Cryptography.ProtectedData]::Protect($fake,$null,[Security.Cryptography.DataProtectionScope]::CurrentUser)
    [IO.File]::WriteAllBytes((Join-Path $legacy 'token.dat'),$blob)
    $first = $profile::Load($legacy,$legacy)
    Assert-TrayResult ($first.Token -eq 'demo.legacy.test') 'default legacy server migration'
    [IO.File]::WriteAllText((Join-Path $legacy 'url.txt'),'https://other.example.org')
    $changed = $profile::Load($legacy,$legacy)
    Assert-TrayResult ($changed.Token -eq '' -and $changed.Server -eq 'https://other.example.org') 'custom legacy URL requires fresh token'
    $bound = $profile::Load($legacy,$work)
    Assert-TrayResult ($bound.Server -eq 'https://example.org') 'legacy URL cannot override bound profile'
    foreach($invalid in @('//outside','file:///example','https://example.org?x=1','https://example.org/#test')) {
        Assert-Rejected { $profile::Normalize($invalid) } 'reject invalid server'
    }
    Assert-Rejected { $profile::ResolveToken($loaded.Server,"bad token",$loaded) } 'reject malformed token'
    $data.prerelease = $false
    $data.draft = $true
    Assert-Rejected { $updates::Parse(($data | ConvertTo-Json -Depth 5)) } 'reject draft release'
    $data.draft = $false
    $data.assets += $data.assets[0]
    $duplicate = $updates::Parse(($data | ConvertTo-Json -Depth 5))
    Assert-Rejected { $updates::Verify($duplicate,$bytes,$sum) } 'reject duplicate release asset'
    $wrong = [Text.Encoding]::ASCII.GetBytes("$hash *Other.exe")
    $release.assets[1].digest = 'sha256:' + $updates::Hash($wrong)
    Assert-Rejected { $updates::Verify($release,$bytes,$wrong) } 'verify binary name in checksum list'
    [IO.File]::WriteAllText((Join-Path $work 'alerts.txt'),"off" + [Environment]::NewLine + "105")
    $fallback = $alertsType::Load($work)
    Assert-TrayResult ($fallback.Grid -and $fallback.Threshold -eq 20) 'corrupt alert preferences fall back to defaults'

    # Autonomy settings live outside the protected profile.
    $planType = $assembly.GetType('Autonomy',$true)
    $plan = $planType::Load($work)
    Assert-TrayResult ($plan.Target -eq 'input_datetime.grid_autonomy_target' -and $plan.House -eq '' -and
        $plan.Energy -eq '' -and $plan.Loads.Length -eq 0) 'autonomy defaults for existing setups'
    $query = ($plan.Query($config) | ConvertFrom-Json).template
    Assert-TrayResult ($query.Contains("states('input_datetime.grid_autonomy_target')") -and
        $query.Contains("'house': none") -and $query.Contains("'loads': []") -and
        -not $query.Contains($config.Token)) 'autonomy query without optional sensors or token'
    Assert-TrayResult (($config.Query() | ConvertFrom-Json).template.Split('|').Length -eq 6) 'six field query is unchanged'
    $plan.Target = '8:00'
    $plan.House = 'sensor.house_power'
    $plan.Energy = 'sensor.usable_energy'
    $plan.Loads = $planType::ParseLoads('sensor.heater_power, sensor.lamp_power,sensor.heater_power')
    $plan.Save($work)
    $plan = $planType::Load($work)
    $query = ($plan.Query($config) | ConvertFrom-Json).template
    Assert-TrayResult ($plan.Target -eq '08:00' -and $plan.House -eq 'sensor.house_power' -and
        $plan.Energy -eq 'sensor.usable_energy' -and $plan.Loads.Length -eq 2 -and
        $query.Contains("set t = '08:00'") -and $query.Contains("states('sensor.lamp_power')")) 'autonomy settings round trip'
    Assert-TrayResult ($profile::Load($custom,$work).Query() -eq $config.Query()) 'protected profile stays readable'
    foreach ($bad in @('24:00','08:60','sensor.target',"input_datetime.x') }}",'tomorrow')) {
        $plan.Target = $bad
        Assert-Rejected { $plan.Validate() } "reject target $bad"
    }
    $plan.Target = ''
    $plan.Validate()
    Assert-Rejected { $plan.Query($config) } 'no request without a target'
    $plan.Loads = [string[]]@("sensor.x') }}")
    Assert-Rejected { $plan.Validate() } 'reject template text in noncritical loads'
    [IO.File]::WriteAllText((Join-Path $work 'autonomy.ini'),'target=broken')
    Assert-TrayResult ($planType::Load($work).Target -eq 'input_datetime.grid_autonomy_target') 'corrupt autonomy settings fall back to defaults'

    # All advice cases start at 22:00 local time and aim for 08:00, ten hours later.
    $adviceType = $assembly.GetType('Advice',$true)
    $start = [DateTimeOffset]::new([DateTime]'2026-01-15 22:00:00').ToUnixTimeSeconds()
    $end = [DateTimeOffset]::new([DateTime]'2026-01-16 08:00:00').ToUnixTimeSeconds()
    function Get-Advice([bool]$gridOn, [string]$fields) {
        $adviceType::Evaluate('{"now":' + $start + ',"target":' + $end + ',' + $fields + '}', $gridOn)
    }
    $loads = '"loads":[["140","W","Dehumidifier"],["0.3","kW","Heater & fan"],["900","W","Boiler"],["2","W","Lamp"]]'
    $a = Get-Advice $false ('"runtime":["6","h"],"battery":["500","W"],"energy":["3","kWh"],' + $loads)
    Assert-TrayResult ($a.HasTarget -and $a.Menu -eq 'Until 08:00: cut 200 W' -and $a.Hint -eq 'cut 200 W for 08:00' -and
        $a.Detail -match 'below 300 W\. Now 500 W' -and $a.Detail -match 'until tomorrow 04:00' -and
        $a.Detail -match 'switching off: Heater & fan \(300 W\)\.') 'cut with the smallest sufficient load'
    $a = Get-Advice $false ('"runtime":["360","min"],"battery":["0.5","kW"],"energy":["3000","Wh"],' +
        '"loads":[["90","W","Lamp"],["50","W","Fan"],["unavailable","W","Pump"],["5","kWh","Meter"]]')
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: cut 200 W' -and $a.Detail -match 'Lamp \(90 W\), Fan \(50 W\)' -and
        $a.Detail -match 'another 60 W' -and $a.Detail -match 'usable watt reading: 2') 'convert units and report uncovered watts'
    $a = Get-Advice $false '"runtime":["6","h"],"battery":["500","W"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: cut 200 W') 'scale current load without an energy sensor'
    $a = Get-Advice $false '"runtime":["6","h"],"battery":["500","W"],"house":["800","W"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: cut at least 200 W' -and $a.Hint -eq '' -and
        $a.Detail -match 'battery discharge below 300 W\. Now 500 W' -and $a.Detail -match 'cover about 300 W now') 'limit the battery while solar helps'
    $a = Get-Advice $false '"runtime":["12","h"],"battery":["500","W"],"house":["2500","W"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: on track' -and $a.Detail -match 'cover about 2\.0 kW now') 'warn that solar may stop'
    $a = Get-Advice $false '"runtime":["6","h"],"battery":["250","W"],"house":["800","W"],"energy":["3","kWh"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: battery below 300 W' -and $a.Hint -eq '') 'battery limit with solar and a low draw'
    $a = Get-Advice $false '"runtime":["6","h"],"battery":["530","W"],"house":["500","W"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: cut 220 W' -and $a.Detail -match 'load below 280 W\. Now 500 W' -and
        $a.Detail -notmatch 'Other sources') 'conversion losses are not another source'
    $a = Get-Advice $false ('"runtime":["6","h"],' + $loads)
    Assert-TrayResult ($a.Hint -eq 'cut 40% for 08:00' -and $a.Detail -match 'loads now: Boiler') 'percentage without a watt reading'
    $a = Get-Advice $false '"runtime":["6","h"],"battery":["250","W"],"energy":["3","kWh"]'
    Assert-TrayResult ($a.Hint -eq 'max 300 W for 08:00') 'momentary load below the average limit'
    $a = Get-Advice $false '"runtime":["12","h"],"battery":["500","W"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: on track' -and $a.Hint -eq '' -and $a.Detail -match '2h 00m to spare') 'target covered'
    $a = Get-Advice $false '"runtime":["10.5","h"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: just enough') 'small margin'
    $a = Get-Advice $false '"runtime":["0","h"],"battery":["500","W"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: out of reach' -and $a.Hint -eq '') 'no impossible watt limit'
    $a = Get-Advice $false '"runtime":["6","h"],"battery":["-300","W"]'
    Assert-TrayResult ($a.Menu -match 'not discharging' -and $a.Hint -eq '') 'no reduction while another source charges'
    $a = Get-Advice $true ('"runtime":["6","h"],"battery":["-3000","W"],"house":["500","W"],' + $loads)
    Assert-TrayResult ($a.Menu -eq 'If the grid fails, until 08:00: cut 200 W' -and $a.Hint -eq '' -and
        $a.Headline -cmatch '^If the grid failed now: cut') 'hypothetical outage while the grid is on'
    $a = Get-Advice $true '"runtime":["unknown","h"],"house":["500","W"],"energy":["3","kWh"]'
    Assert-TrayResult ($a.Detail -match 'before conversion losses' -and $a.Menu -match 'cut 200 W') 'runtime from usable energy'
    foreach ($fields in @('"runtime":["unavailable","h"]','"runtime":["6","%"]','"runtime":["-1","h"]','"runtime":["NaN","h"]',
        '"runtime":null,"house":["500","W"],"energy":["3",null]','"runtime":null,"house":["5","kWh"],"energy":["3","kWh"]',
        '"runtime":null,"house":["0","W"],"energy":["3","kWh"]')) {
        $a = Get-Advice $false $fields
        Assert-TrayResult ($a.Menu -eq 'Until 08:00: no estimate' -and $a.Hint -eq '') "no estimate from $fields"
    }
    $a = $adviceType::Evaluate('{"now":' + $start + ',"raw":"unknown","target":null,"runtime":["6","h"]}', $false)
    Assert-TrayResult (-not $a.HasTarget -and $a.Menu -eq 'Autonomy target' -and $a.Hint -eq '' -and
        $a.Detail -match 'Create the time-only helper') 'missing helper stays quiet'
    $a = $adviceType::Evaluate('{"now":' + $start + ',"raw":"2026-01-16 08:00:00","target":null}', $false)
    Assert-TrayResult (-not $a.HasTarget -and $a.Detail -match 'without a date') 'reject dated helper'
    # The end time must allow for a clock change on the way. Skip zones without one.
    $zone = [TimeZoneInfo]::Local
    $change = 1..365 | ForEach-Object { ([DateTime]'2026-01-01 22:00:00').AddDays($_) } |
        Where-Object { $zone.GetUtcOffset($_) -ne $zone.GetUtcOffset($_.AddHours(10)) } | Select-Object -First 1
    if ($change) {
        $from = [DateTimeOffset]::new($change).ToUnixTimeSeconds()
        $clock = [DateTimeOffset]::FromUnixTimeSeconds($from + 28800).LocalDateTime.ToString('HH:mm')
        $a = $adviceType::Evaluate('{"now":' + $from + ',"target":' + ($from + 36000) + ',"runtime":["8","h"]}', $false)
        Assert-TrayResult ($a.Detail -match "until tomorrow $clock\.") 'end time across a clock change'
    }
    foreach ($seconds in @(0,-60,172800)) {
        $a = $adviceType::Evaluate('{"now":' + $start + ',"target":' + ($start + $seconds) + ',"runtime":["6","h"]}', $false)
        Assert-TrayResult (-not $a.HasTarget -and $a.Hint -eq '') "ignore target $seconds seconds away"
    }
    foreach ($bad in @('','not json','[]','{"target":1}')) {
        Assert-Rejected { $adviceType::Evaluate($bad,$false) } "reject autonomy response '$bad'"
    }

    $params[0] = 'off|52|6|||Off since 21:10'.Split('|')
    $params[1] = 'off'
    $params[2] = 52
    $value = $tip.Invoke($null,$params)
    $short = $adviceType::Tooltip($value,'cut 200 W for 08:00')
    Assert-TrayResult ($short.EndsWith('6h 00m left ' + [char]0xB7 + ' cut 200 W for 08:00') -and
        $short.StartsWith('GRID OFF since 21:10') -and $short.Length -le 63) 'action in the outage tooltip'
    Assert-TrayResult ($adviceType::Tooltip($value,'') -eq $value -and
        $adviceType::Tooltip($value,('x' * 40)) -eq $value -and
        $adviceType::Tooltip('Grid on','cut 200 W for 08:00') -eq 'Grid on') 'keep the usual tooltip otherwise'

    Add-Type -AssemblyName System.Drawing
    foreach ($size in @(16, 24, 32, 48)) {
        $png = Join-Path $work "icon-$size.png"
        $process = Start-Process $exe -ArgumentList "--render off 100 `"$png`" $size" -PassThru -Wait
        $image = [Drawing.Image]::FromFile($png)
        try {
            Assert-TrayResult ($process.ExitCode -eq 0 -and $image.Width -eq $size -and
                $image.Height -eq $size) "render at $size px"
        } finally { $image.Dispose() }
    }
    $form = Join-Path $work 'settings.png'
    $process = Start-Process $exe -ArgumentList "--settings-preview `"$form`"" -PassThru -Wait
    $image = [Drawing.Image]::FromFile($form)
    try {
        Assert-TrayResult ($process.ExitCode -eq 0 -and $image.Width -gt 500 -and $image.Height -gt 450) 'settings form'
    } finally { $image.Dispose() }
    # The settings window fits a 1366x768 screen with a taskbar, and scrolls only vertically on a smaller one.
    $formType = $assembly.GetType('SettingsForm',$true)
    $fit = $formType.GetMethod('FitScreen',[Reflection.BindingFlags]'Instance,NonPublic')
    foreach ($height in @(728,560)) {
        $window = [Activator]::CreateInstance($formType,[object[]]@($config,[Activator]::CreateInstance($planType),$true))
        try {
            $graphics = $window.CreateGraphics()
            try { $scale = $graphics.DpiX / 96 } finally { $graphics.Dispose() }
            $fit.Invoke($window,[object[]]@([Drawing.Size]::new([int](1366 * $scale),[int]($height * $scale)))) | Out-Null
            $window.ShowInTaskbar = $false
            $window.Opacity = 0
            $window.Show()
            $window.PerformLayout()
            Assert-TrayResult (-not $window.HorizontalScroll.Visible -and
                $window.VerticalScroll.Visible -eq ($height -lt 728)) "settings window on a $height px screen ($($window.Width)x$($window.Height))"
        } finally { $window.Dispose() }
    }
    $form = Join-Path $work 'autonomy.png'
    $process = Start-Process $exe -ArgumentList "--autonomy-preview `"$form`"" -PassThru -Wait
    $image = [Drawing.Image]::FromFile($form)
    try {
        Assert-TrayResult ($process.ExitCode -eq 0 -and $image.Width -gt 400 -and $image.Height -gt 150) 'autonomy window'
    } finally { $image.Dispose() }
    $preview = Join-Path $work 'preview.png'
    $process = Start-Process $exe -ArgumentList "--preview `"$preview`"" -PassThru -Wait
    Assert-TrayResult ($process.ExitCode -eq 0 -and (Get-Item $preview).Length -gt 0) 'preview'
} finally {
    for ($retry = 0; $retry -lt 6; $retry++) {
        try { Remove-Item -LiteralPath $work -Recurse -Force; break }
        catch {
            if ($retry -eq 5) { throw }
            Start-Sleep -Milliseconds 400
        }
    }
}
