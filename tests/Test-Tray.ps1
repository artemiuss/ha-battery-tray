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
        @('on|87|2|190|-500|On since 18:45 (planned outage ended)', '87%', 'full in 3h 10m'),
        @('off|100|17.25|||Off since 06:31 (planned maintenance)', '100%', 'tomorrow 09:15'),
        @(('off|30||||Off ' + ('x' * 80)), 'GRID OFF', '30%'),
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

    $displayCharge = $type.GetMethod('DisplayCharge', $static)
    Assert-TrayResult ($displayCharge.Invoke($null,@(99.5)) -eq 99 -and
        $displayCharge.Invoke($null,@(99.99)) -eq 99 -and $displayCharge.Invoke($null,@(100.0)) -eq 100) 'only mark a fully charged battery as full'
    Assert-TrayResult ($displayCharge.Invoke($null,@(20.9)) -eq 21) 'round intermediate charge readings as before'

    $failures = [Activator]::CreateInstance($assembly.GetType('PollFailures',$true))
    Assert-TrayResult ($null -eq $failures.Record($now)) 'tolerate a single failed poll'
    Assert-TrayResult ($failures.Record($now.AddSeconds(13)) -eq $now -and
        $failures.Record($now.AddMinutes(3)) -eq $now) 'keep the first failure time regardless of polling delays'
    $failures.Reset()
    Assert-TrayResult ($null -eq $failures.Record($now.AddMinutes(8)) -and
        $failures.Record($now.AddMinutes(9)) -eq $now.AddMinutes(8)) 'recovery starts a fresh failure window'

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
    $protocols = [Net.ServicePointManager]::SecurityProtocol
    $handler = $profile.GetMethod('CreateHandler', $static).Invoke($null, $null)
    try {
        Assert-TrayResult (($handler.SslProtocols -band [Security.Authentication.SslProtocols]::Tls12) -eq
            [Security.Authentication.SslProtocols]::Tls12) 'HTTPS Home Assistant supports TLS 1.2 independently of host defaults'
        Assert-TrayResult (-not $handler.UseProxy -and -not $handler.AllowAutoRedirect -and
            -not $handler.UseCookies) 'authenticated requests still disable proxies, automatic redirects and cookies'
    } finally { $handler.Dispose() }
    $client = $config.Client()
    try {
        Assert-TrayResult ([Net.ServicePointManager]::SecurityProtocol -eq $protocols -and
            $client.DefaultRequestHeaders.Authorization.ToString() -ceq 'Bearer fake.demo.test') 'Home Assistant authentication stays local to its client'
    } finally { $client.Dispose() }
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
    # PowerShell may already allow TLS 1.2 while the standalone EXE defaults to TLS 1.0.
    $protocols = [Net.ServicePointManager]::SecurityProtocol
    $handler = $updates.GetMethod('CreateHandler', $static).Invoke($null, $null)
    try {
        Assert-TrayResult (($handler.SslProtocols -band [Security.Authentication.SslProtocols]::Tls12) -eq
            [Security.Authentication.SslProtocols]::Tls12) 'GitHub updates support TLS 1.2 independently of host defaults'
        Assert-TrayResult (-not $handler.AllowAutoRedirect -and -not $handler.UseCookies) 'manual GitHub redirects without cookies'
    } finally { $handler.Dispose() }
    $client = $updates::Client()
    try {
        Assert-TrayResult ([Net.ServicePointManager]::SecurityProtocol -eq $protocols) 'updater leaves process TLS settings unchanged'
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

    $alerts.Reset()
    $null = $alerts.Observe('on',80)
    $alerts.Save($work,$true,20)
    Assert-TrayResult ($alerts.Observe('off',79) -match 'Grid power lost') 'changing threshold keeps the grid baseline'
    $alerts.Save($work,$true,0)
    Assert-TrayResult ($alerts.Observe('on',25) -match 'restored') 'disabling battery alerts keeps grid restoration'
    $alerts.Save($work,$true,30)
    Assert-TrayResult ($alerts.Observe('on',24) -eq '') 'raising threshold above current charge is silent'
    $alerts.Save($work,$true,20)
    $null = $alerts.Observe('unknown',0)
    Assert-TrayResult ($alerts.Observe('on',20) -match 'Low battery') 'first crossing after lowering threshold still warns'
    $alerts.Save($work,$true,25)
    Assert-TrayResult ($alerts.Observe('off',19) -match 'lost.*Low battery') 'outage while already low after changing threshold'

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
        $plan.Schedule -eq '' -and $plan.Energy -eq '' -and $plan.Loads.Length -eq 0) 'autonomy defaults for existing setups'
    $query = ($plan.Query($config) | ConvertFrom-Json).template
    Assert-TrayResult ($query.Contains("states('input_datetime.grid_autonomy_target')") -and
        $query.Contains("'house': none") -and $query.Contains("'loads': []") -and
        -not $query.Contains($config.Token)) 'autonomy query without optional sensors or token'
    $sample = [Activator]::CreateInstance($planType)
    $sample.Target = '08:00'
    # tests/test_query.py renders the same file in Home Assistant.
    $plain = [IO.File]::ReadAllText((Join-Path $PSScriptRoot 'query.jinja')).TrimEnd()
    $lean = [Activator]::CreateInstance($profile)
    $lean.Ids = [string[]]@('binary_sensor.g','sensor.s','sensor.a','','','')
    Assert-TrayResult (($sample.Query($lean) | ConvertFrom-Json).template -ceq $plain) 'the request without a schedule matches the template tested in Home Assistant'
    $sample.Schedule = 'sensor.demo_electricity'
    $query = ($sample.Query($lean) | ConvertFrom-Json).template
    Assert-TrayResult ($query -ceq $plain.Replace('{{ {', "{% set ns = namespace(s=[]) %}" +
        "{% for e in device_entities(device_id('sensor.demo_electricity')) %}" +
        "{% set ns.s = ns.s + [[e, states(e), state_attr(e, 'icon')]] %}{% endfor %}{{ {").Replace("'loads'",
        "'schedule': {'state': states('sensor.demo_electricity'), 'end': state_attr('sensor.demo_electricity', 'event_end'), 'sensors': ns.s}, 'loads'")) 'one request reads the schedule and the fixed time'
    $sample.Target = ''
    Assert-TrayResult (($sample.Query($lean) | ConvertFrom-Json).template.StartsWith("{% set t = '' %}")) 'schedule without a fixed time'
    foreach ($bad in @('electricity','binary_sensor.demo','sensor.Demo','sensor.a b',"sensor.x')) }}","sensor.x`n")) {
        $sample.Schedule = $bad
        Assert-Rejected { $sample.Query($lean) } "reject schedule sensor $bad"
    }
    Assert-TrayResult (($config.Query() | ConvertFrom-Json).template.Split('|').Length -eq 6) 'six field query is unchanged'
    $plan.Target = '8:00'
    $plan.Schedule = 'sensor.demo_electricity'
    $plan.House = 'sensor.house_power'
    $plan.Energy = 'sensor.usable_energy'
    $plan.Loads = $planType::ParseLoads('sensor.heater_power, sensor.lamp_power,sensor.heater_power')
    $plan.SaveWithProfile($work,$config)
    $plan = $planType::Load($work)
    $query = ($plan.Query($config) | ConvertFrom-Json).template
    Assert-TrayResult ($plan.Target -eq '08:00' -and $plan.Schedule -eq 'sensor.demo_electricity' -and $plan.House -eq 'sensor.house_power' -and
        $plan.Energy -eq 'sensor.usable_energy' -and $plan.Loads.Length -eq 2 -and
        $query.Contains("set t = '08:00'") -and $query.Contains("states('sensor.lamp_power')")) 'autonomy settings round trip'
    Assert-TrayResult ($profile::Load($custom,$work).Query() -eq $config.Query()) 'protected profile stays readable'
    # Block profile.dat after the plan has been staged. A failed first save must not create defaults.
    $blocked = Join-Path $work 'blocked'
    New-Item -ItemType Directory -Path (Join-Path $blocked 'profile.dat') -Force | Out-Null
    $planPath = Join-Path $blocked 'autonomy.ini'
    Assert-Rejected { $plan.SaveWithProfile($blocked,$config) } 'reject a blocked first profile save'
    Assert-TrayResult (-not (Test-Path -LiteralPath $planPath)) 'failed first save leaves autonomy settings absent'
    [IO.File]::WriteAllText($planPath,"# custom settings`r`ntarget=09:00`r`nextra=value")
    $oldHash = (Get-FileHash $planPath).Hash
    Assert-Rejected { $plan.SaveWithProfile($blocked,$config) } 'reject a blocked profile replacement'
    Assert-TrayResult ((Get-FileHash $planPath).Hash -eq $oldHash -and
        @(Get-ChildItem $blocked -File).Count -eq 1) 'restore exact previous settings without extra files'
    $planPath = Join-Path $work 'autonomy.ini'
    $oldProfileHash = (Get-FileHash (Join-Path $work 'profile.dat')).Hash
    $lock = [IO.File]::Open($planPath,'Open','Read','None')
    try {
        $plan.Target = '09:00'
        Assert-Rejected { $plan.SaveWithProfile($work,$config) } 'reject a locked autonomy settings file'
    } finally { $lock.Dispose() }
    Assert-TrayResult ($planType::Load($work).Target -eq '08:00' -and
        (Get-FileHash (Join-Path $work 'profile.dat')).Hash -eq $oldProfileHash) 'failed plan save leaves both files untouched'
    $plan.SaveWithProfile($work,$config)
    Assert-TrayResult ($planType::Load($work).Target -eq '09:00' -and
        @(Get-ChildItem $work -File | Where-Object Name -Like 'autonomy.ini.*').Count -eq 0) 'retry replaces settings and cleans up temporary files'
    foreach ($bad in @('24:00','08:60','sensor.target',"input_datetime.x') }}",'tomorrow')) {
        $plan.Target = $bad
        Assert-Rejected { $plan.Validate() } "reject target $bad"
    }
    $plan.Target = ''
    $plan.Schedule = ''
    $plan.Validate()
    Assert-Rejected { $plan.Query($config) } 'no request without a target'
    $plan.Loads = [string[]]@("sensor.x') }}")
    Assert-Rejected { $plan.Validate() } 'reject template text in noncritical loads'
    [IO.File]::WriteAllLines((Join-Path $work 'autonomy.ini'),[string[]]@('target=07:30','house=sensor.house_power','energy=','loads=sensor.lamp_power'))
    $plan = $planType::Load($work)
    Assert-TrayResult ($plan.Target -eq '07:30' -and $plan.House -eq 'sensor.house_power' -and $plan.Loads.Length -eq 1 -and
        $plan.Schedule -eq '') 'a v0.7.0 settings file loads without a schedule'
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
    # The exact reduction is 220 W. Binary floating point can produce 220.00000000000006.
    $exact = '"runtime":["5.6","h"],"battery":["500","W"],"loads":'
    $a = Get-Advice $false ($exact + '[["220","W","Lamp"],["250","W","Fan"]]')
    Assert-TrayResult ($a.Detail -match 'switching off: Lamp \(220 W\)\.') 'smallest sufficient appliance at the rounding boundary'
    $a = Get-Advice $false ($exact + '[["120","W","Lamp"],["100","W","Fan"],["30","W","TV"]]')
    Assert-TrayResult ($a.Detail -match 'Fan \(100 W\)\.' -and $a.Detail -notmatch 'TV') 'stop when two loads cover the reduction exactly'
    $a = Get-Advice $false ($exact + '[["220","W","Lamp"]]')
    Assert-TrayResult ($a.Detail -notmatch 'Find another') 'no suggestion to save another zero watts'
    $a = Get-Advice $false ($exact + '[["219","W","Lamp"]]')
    Assert-TrayResult ($a.Detail -match 'Find another 10 W') 'a real one-watt deficit still rounds up'
    $a = Get-Advice $false '"runtime":["6","h"],"battery":["500","W"],"energy":["1e308","kWh"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: cut 200 W') 'ignore an energy reading that overflows after conversion'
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
    # A short runtime at a high load says nothing about the target once the load is reduced.
    $heater = '"runtime":null,"energy":["375","Wh"],"house":["{0}","W"],"battery":["{0}","W"],"loads":[["{1}","W","Heater"]]'
    $a = Get-Advice $false ($heater -f 3030,3000)
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: cut 3.0 kW' -and $a.Hint -eq 'cut 3.0 kW for 08:00' -and
        $a.Detail -match 'below 30 W\. Now 3\.0 kW' -and $a.Detail -match 'switching off: Heater \(3\.0 kW\)\.' -and
        $a.Detail -notmatch 'Find another') 'a reachable target despite a runtime below 2%'
    $a = Get-Advice $false ($heater -f 30,0)
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: on track' -and $a.Detail -match '2h 30m to spare') 'the suggested cut is enough'
    $a = Get-Advice $true ($heater -f 3030,3000)
    Assert-TrayResult ($a.Menu -eq 'If the grid fails, until 08:00: cut 3.0 kW') 'the same reduction before an outage'
    $a = Get-Advice $false '"runtime":["0.1","h"],"battery":["3030","W"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: cut 3.0 kW') 'a reachable target without an energy sensor'
    $a = Get-Advice $false '"runtime":["0.01","h"],"energy":["375","Wh"]'
    Assert-TrayResult ($a.Menu -eq 'Until 08:00: cut load by 99%' -and $a.Detail -match 'average load below 30 W') 'a reachable target without a load reading'
    foreach ($fields in @(($heater -f 3030,3000).Replace('375','60'),'"runtime":["0.1","h"]','"runtime":["0.1","h"],"battery":["500","W"]')) {
        $a = Get-Advice $false $fields
        Assert-TrayResult ($a.Menu -eq 'Until 08:00: out of reach' -and $a.Hint -eq '') "out of reach with $fields"
    }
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
    foreach ($raw in @('03:45','03:45:00')) {
        $a = $adviceType::Evaluate('{"now":' + $start + ',"raw":"' + $raw + '","target":null,"skipped":"2026-03-29","runtime":["6","h"]}', $false)
        Assert-TrayResult (-not $a.HasTarget -and $a.Hint -eq '' -and $a.Menu -ceq 'Target 03:45 does not exist on 29 Mar' -and
            $a.Detail -match '^03:45 does not exist on 29 Mar because the clocks go forward\. Choose a different target') "explain the skipped time $raw"
    }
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

    # Outage schedule. Cases use fixed UTC instants, so they do not depend on the time zone of this computer.
    # The battery lasts two hours at 500 W. The fixed time is always 18 hours away.
    function Get-Epoch([string]$iso) { [DateTimeOffset]::Parse($iso,[Globalization.CultureInfo]::InvariantCulture).ToUnixTimeSeconds() }
    function Get-Clock($epoch) { [DateTimeOffset]::FromUnixTimeSeconds($epoch).LocalDateTime.ToString('HH:mm') }
    # Today, tomorrow or a date, in the time zone of this computer.
    function Get-When($epoch, $now) {
        $time = [DateTimeOffset]::FromUnixTimeSeconds($epoch).LocalDateTime
        $days = ($time.Date - [DateTimeOffset]::FromUnixTimeSeconds($now).LocalDateTime.Date).Days
        $day = if ($days -eq 0) { 'today' } elseif ($days -eq 1) { 'tomorrow' } else { $time.ToString('d MMM',[Globalization.CultureInfo]::InvariantCulture) }
        "$day $($time.ToString('HH:mm'))"
    }
    $icons = @{next_planned_outage='mdi:calendar-remove';next_probable_outage='mdi:calendar-question';next_connectivity='mdi:calendar-check'
        schedule_updated_on='mdi:update';status_today='mdi:calendar-today';status_tomorrow='mdi:calendar';electricity='mdi:transmission-tower'}
    $noon = '2026-12-30T12:00:00Z' # 14:00 in Kyiv, during an outage that ends at 18:00
    function Get-Schedule([hashtable]$change = @{}, [object[]]$extra = @(), $slot = $null) {
        $values = @{electricity='outage';next_planned_outage='2026-12-31T08:00:00+00:00';next_probable_outage='2026-12-30T13:00:00+00:00'
            next_connectivity='2026-12-30T16:00:00+00:00';schedule_updated_on='2026-12-30T09:00:00+00:00'
            status_today='schedule_applies';status_tomorrow='waiting_for_schedule'}
        foreach ($key in $change.Keys) { $values[$key] = $change[$key] }
        # IDs in another language: only the icons identify the sensors.
        $n = 0
        $rows = @(foreach ($key in ($values.Keys | Sort-Object)) { $n++; ,@("sensor.beispiel_$n",$values[$key],$icons[$key]) }) +
            @(,@('calendar.beispiel_1','off','mdi:calendar')) + @(,@('calendar.beispiel_status_today','on','mdi:calendar-today')) + $extra
        ConvertTo-Json @{state=$values.electricity;end=$slot;sensors=$rows} -Depth 5 -Compress
    }
    $base = '"runtime":["2","h"],"battery":["500","W"]'
    function Get-Planned([string]$at, $schedule, [string]$fields = $base, [bool]$gridOn = $false, $fixed = 64800) {
        $now = Get-Epoch $at
        $target = if ($null -eq $fixed) { 'null' } else { $now + $fixed }
        $option = if ($null -eq $schedule) { '' } else { ',"schedule":' + $schedule }
        $adviceType::Evaluate('{"now":' + $now + ',"raw":"","target":' + $target + ',' + $fields + $option + '}', $gridOn)
    }
    function Assert-Scheduled([string]$at, $schedule, [string]$end, [string]$length, [string]$label) {
        $a = Get-Planned $at $schedule
        $from = Get-Epoch $at
        $to = Get-Epoch $end
        $when = Get-When $to $from
        $clock = if ($to - $from -ge 86400) { $when } else { Get-Clock $to }
        Assert-TrayResult ($a.HasTarget -and $a.Menu.StartsWith("Until scheduled return ${clock}: ") -and
            $a.Detail.Contains("Target: ${when}, $length away.`nSource: outage schedule. Power may return earlier or later.") -and
            -not $a.Detail.Contains('fixed time')) "scheduled target: $label"
    }
    # Everything except the source must equal the advice without the option. Texts without a target line gain one.
    function Assert-Fixed([string]$at, $schedule, [string]$reason, [string]$label, [string]$fields = $base, [bool]$gridOn = $false) {
        $a = Get-Planned $at $schedule $fields $gridOn
        $b = Get-Planned $at $null $fields $gridOn
        $line = "`nSource: fixed time. $reason"
        $rest = $a.Detail.Replace($line,'')
        if (-not $b.Detail.Contains("`nTarget: ")) { $rest = $rest -replace "`nTarget: [^`n]+ 18h 00m away\.$",'' }
        Assert-TrayResult ($b.HasTarget -and -not $b.Detail.Contains('Source') -and $a.Detail.Contains("away.$line") -and
            $rest -ceq $b.Detail -and
            $a.Menu -ceq $b.Menu -and $a.Headline -ceq $b.Headline -and $a.Hint -ceq $b.Hint) "fixed target: $label"
    }
    $six = Get-Clock (Get-Epoch '2026-12-30T16:00:00Z')
    $a = Get-Planned $noon (Get-Schedule)
    Assert-TrayResult ($a.Menu -ceq "Until scheduled return ${six}: cut 250 W" -and $a.Hint -ceq "cut 250 W, due $six" -and
        $a.Headline -ceq "Cut about 250 W to last until the scheduled return at $six" -and
        $a.Detail.Contains("4h 00m away.`nSource: outage schedule. Power may return earlier or later.`nKeep the average load below 250 W. Now 500 W.")) 'advice until the scheduled return'
    $a = Get-Planned $noon $null
    $clock = Get-Clock ((Get-Epoch $noon) + 64800)
    Assert-TrayResult ($a.Menu -ceq "Until ${clock}: cut 450 W" -and $a.Hint -ceq "cut 450 W for $clock") 'same outage without the option'
    Assert-Scheduled $noon (Get-Schedule) '2026-12-30T16:00:00Z' '4h 00m' 'sensors found by icon'
    Assert-Scheduled $noon (Get-Schedule @{next_connectivity='2026-12-30T18:30:00+02:00'}) '2026-12-30T16:30:00Z' '4h 30m' 'time with an offset'

    $off = 'The outage schedule is unavailable. Check the Yasno Outages sensors.'
    Assert-Fixed $noon (Get-Schedule) 'The outage schedule is used only while the grid is off.' 'grid on' '"runtime":["2","h"],"house":["500","W"]' $true
    Assert-Fixed $noon (Get-Schedule @{status_today='emergency_shutdowns'}) 'Emergency shutdowns suspend the outage schedule.' 'emergency shutdowns'
    Assert-Fixed $noon (Get-Schedule @{status_today='waiting_for_schedule'}) "Today's outage schedule is not published yet." 'not published'
    Assert-Fixed $noon (Get-Schedule @{status_today='unknown'}) "The status of today's outage schedule is unknown." 'unknown status'
    Assert-Fixed $noon (Get-Schedule @{status_today='no_outages'}) 'No outage is scheduled now.' 'no outages today'
    Assert-Fixed $noon (Get-Schedule @{status_today='unavailable'}) $off 'status unavailable'
    Assert-Fixed $noon (Get-Schedule @{electricity='unavailable'}) $off 'electricity unavailable'
    Assert-Fixed $noon (Get-Schedule @{electricity='unknown';next_planned_outage='2026-12-30T11:00:00Z'}) $off 'unknown electricity with an old planned start'
    foreach ($bad in @('null','{}','[]','"text"','5','{"state":"outage","sensors":null}','{"state":"unknown","sensors":[]}',
        '{"state":["outage"],"sensors":[["sensor.x_status_today","schedule_applies",null]]}',
        '{"state":"outage","sensors":[null,"x",[],["sensor.x_status_today"],[1,2,3],{"a":1}]}')) {
        Assert-Fixed $noon $bad $off "malformed schedule $bad"
    }
    foreach ($bad in @('unknown','unavailable','','18:00','2026-12-30T16:00:00','2026-12-30','2026-12-30T25:00:00+00:00','1798646400','NaN')) {
        Assert-Fixed $noon (Get-Schedule @{next_connectivity=$bad}) 'The outage schedule has no return time.' "return time '$bad'"
    }

    # Outside a scheduled outage both times describe the next one.
    $next = @{electricity='normal';next_planned_outage='2026-12-30T14:00:00+00:00';next_connectivity='2026-12-30T18:00:00+00:00'}
    Assert-Fixed $noon (Get-Schedule $next) 'No outage is scheduled now.' 'unplanned outage before the next scheduled one'
    Assert-Fixed '2026-12-30T13:59:59Z' (Get-Schedule $next) 'No outage is scheduled now.' 'one second before the scheduled start'
    Assert-Scheduled '2026-12-30T14:00:00Z' (Get-Schedule $next) '2026-12-30T18:00:00Z' '4h 00m' 'outage began before the sensors refreshed'
    Assert-Fixed '2026-12-30T18:00:00Z' (Get-Schedule $next) 'The scheduled return time has passed.' 'power is late with old sensors'
    Assert-Fixed $noon (Get-Schedule @{electricity='normal';next_planned_outage='unknown'}) 'No outage is scheduled now.' 'no scheduled start'
    Assert-Fixed $noon (Get-Schedule @{electricity='normal';next_planned_outage='2026-12-30T11:00:00+00:00';next_connectivity='2026-12-30T10:00:00+00:00'}) 'No outage is scheduled now.' 'end before the start'
    Assert-Fixed '2026-12-30T16:00:00Z' (Get-Schedule) 'The scheduled return time has passed.' 'power is late'
    Assert-Scheduled '2026-12-30T15:59:00Z' (Get-Schedule) '2026-12-30T16:00:00Z' '1m' 'last minute'

    # Yasno publishes each Kyiv day separately. Midnight is 22:00 UTC in winter and 21:00 UTC in summer.
    $edge = 'The scheduled outage reaches midnight and tomorrow''s schedule is not confirmed.'
    $over = 'The scheduled outage continues into a day without a confirmed schedule.'
    $night = '2026-12-30T20:00:00Z'
    foreach ($status in @('waiting_for_schedule','emergency_shutdowns','unknown','unavailable')) {
        Assert-Fixed $night (Get-Schedule @{next_connectivity='2026-12-30T22:00:00+00:00';status_tomorrow=$status}) $edge "until midnight, tomorrow $status"
        Assert-Fixed $night (Get-Schedule @{next_connectivity='2026-12-31T00:00:00+00:00';status_tomorrow=$status}) $over "past midnight, tomorrow $status"
    }
    foreach ($status in @('schedule_applies','no_outages')) {
        Assert-Scheduled $night (Get-Schedule @{next_connectivity='2026-12-30T22:00:00+00:00';status_tomorrow=$status}) '2026-12-30T22:00:00Z' '2h 00m' "until midnight, tomorrow $status"
    }
    Assert-Scheduled $night (Get-Schedule @{next_connectivity='2026-12-31T00:00:00+00:00';status_tomorrow='schedule_applies'}) '2026-12-31T00:00:00Z' '4h 00m' 'across midnight'
    Assert-Fixed $night (Get-Schedule @{next_connectivity='2026-12-31T00:00:00+00:00';status_tomorrow='no_outages'}) $over 'past midnight into a day without outages'
    Assert-Scheduled $night (Get-Schedule @{next_connectivity='2026-12-30T21:59:00+00:00'}) '2026-12-30T21:59:00Z' '1h 59m' 'one minute before midnight'
    Assert-Scheduled '2026-12-30T22:30:00Z' (Get-Schedule @{next_connectivity='2026-12-31T00:00:00+00:00'}) '2026-12-31T00:00:00Z' '1h 30m' 'after midnight'
    # Just after midnight "today" may still be yesterday, so its status proves nothing. event_end shows how old the slot is.
    $stale = 'The outage schedule may still describe yesterday.'
    foreach ($status in @('waiting_for_schedule','emergency_shutdowns','no_outages','unknown','unavailable')) {
        $late = @{next_connectivity='2026-12-31T00:00:00+00:00';status_tomorrow=$status}
        Assert-Fixed '2026-12-30T22:00:00Z' (Get-Schedule $late) $stale "00:00, tomorrow $status"
        Assert-Fixed '2026-12-30T22:05:00Z' (Get-Schedule $late) $stale "00:05, tomorrow $status"
        Assert-Fixed '2026-12-30T22:29:59Z' (Get-Schedule $late @() '2026-12-31T02:00:00+02:00') $stale "00:29, tomorrow $status"
        Assert-Scheduled '2026-12-30T22:30:00Z' (Get-Schedule $late @() '2026-12-31T02:00:00+02:00') '2026-12-31T00:00:00Z' '1h 30m' "00:30, tomorrow $status"
        Assert-Fixed '2026-12-30T23:10:00Z' (Get-Schedule $late @() '2026-12-31T00:00:00+02:00') $stale "01:10 with yesterday's slot, tomorrow $status"
    }
    $late = @{next_connectivity='2026-12-31T00:00:00+00:00';status_tomorrow='schedule_applies'}
    foreach ($slot in @($null,'2026-12-31T00:00:00+02:00')) {
        Assert-Scheduled '2026-12-30T22:05:00Z' (Get-Schedule $late @() $slot) '2026-12-31T00:00:00Z' '1h 55m' "00:05, both days apply, slot '$slot'"
    }
    $late = @{next_connectivity='2026-12-31T04:00:00+00:00'}
    Assert-Scheduled '2026-12-31T03:00:00Z' (Get-Schedule $late @() '2026-12-31T04:00:00+02:00') '2026-12-31T04:00:00Z' '1h 00m' 'slot that ended today'
    Assert-Scheduled '2026-12-31T03:00:00Z' (Get-Schedule $late) '2026-12-31T04:00:00Z' '1h 00m' 'no current slot'
    # A broken date must not lose the advice for the fixed time.
    foreach ($bad in @('0001-01-01T00:00:00Z','0001-01-01T00:00:00+02:00','1999-12-31T23:59:59Z','2101-01-01T00:00:00Z','9999-12-31T23:59:59Z','unknown','',5)) {
        Assert-Fixed '2026-12-31T03:00:00Z' (Get-Schedule $late @() $bad) $off "current slot ends at '$bad'"
    }
    foreach ($bad in @('0001-01-01T00:00:00Z','9999-12-31T23:59:59Z')) {
        Assert-Fixed $noon (Get-Schedule @{next_connectivity=$bad;status_tomorrow='schedule_applies'}) 'The outage schedule has no return time.' "return at $bad"
        Assert-Fixed $noon (Get-Schedule @{electricity='normal';next_planned_outage=$bad}) 'No outage is scheduled now.' "scheduled start at $bad"
    }
    # Until the days have turned, a confirmed "tomorrow" may be today. It does not confirm the next midnight.
    foreach ($status in @('schedule_applies','no_outages')) {
        $late = @{next_connectivity='2026-12-31T22:00:00+00:00';status_tomorrow=$status}
        Assert-Fixed '2026-12-30T22:05:00Z' (Get-Schedule $late) $edge "00:05 until the next midnight, tomorrow $status"
        Assert-Fixed '2026-12-30T22:29:59Z' (Get-Schedule $late @() '2027-01-01T00:00:00+02:00') $edge "00:29 until the next midnight, tomorrow $status"
        Assert-Fixed '2026-12-31T01:10:00Z' (Get-Schedule $late @() '2026-12-31T00:00:00+02:00') $edge "03:10 with yesterday's slot until the next midnight, tomorrow $status"
        Assert-Scheduled '2026-12-30T22:30:00Z' (Get-Schedule $late @() '2027-01-01T00:00:00+02:00') '2026-12-31T22:00:00Z' '23h 30m' "00:30 until the next midnight, tomorrow $status"
    }
    $late = @{next_connectivity='2026-12-31T21:59:00+00:00';status_tomorrow='schedule_applies'}
    Assert-Scheduled '2026-12-30T22:05:00Z' (Get-Schedule $late) '2026-12-31T21:59:00Z' '23h 54m' '00:05 until one minute before the next midnight'
    $late = @{next_connectivity='2026-12-31T22:01:00+00:00';status_tomorrow='schedule_applies'}
    Assert-Fixed '2026-12-30T22:05:00Z' (Get-Schedule $late) $over '00:05 until one minute past the next midnight'
    Assert-Fixed '2026-12-30T23:10:00Z' (Get-Schedule $late @() '2026-12-31T00:00:00+02:00') $over 'old slot does not confirm a second midnight'
    Assert-Scheduled '2026-12-30T22:30:00Z' (Get-Schedule $late) '2026-12-31T22:01:00Z' '23h 31m' 'confirmed after midnight rollover'
    Assert-Fixed '2026-10-24T21:05:00Z' (Get-Schedule @{next_connectivity='2026-10-25T22:00:00+00:00';status_tomorrow='schedule_applies'}) $edge '00:05 until the end of a day with 25 hours'
    Assert-Fixed '2026-07-10T21:05:00Z' (Get-Schedule @{next_connectivity='2026-07-10T23:00:00+00:00'}) $stale '00:05 in summer'
    Assert-Fixed '2026-03-29T01:30:00Z' (Get-Schedule @{next_connectivity='2026-03-29T03:00:00+00:00'} @() '2026-03-29T00:00:00+02:00') $stale "yesterday's slot after the clocks go forward"
    Assert-Fixed '2026-10-25T02:00:00Z' (Get-Schedule @{next_connectivity='2026-10-25T04:00:00+00:00'} @() '2026-10-25T00:00:00+03:00') $stale "yesterday's slot after the clocks go back"
    Assert-Scheduled $noon (Get-Schedule @{next_connectivity='2026-12-31T20:00:00+00:00';status_tomorrow='schedule_applies'}) '2026-12-31T20:00:00Z' '32h 00m' 'most of two days'
    Assert-Fixed $noon (Get-Schedule @{next_connectivity='2027-01-01T00:00:00+00:00';status_tomorrow='schedule_applies'}) $over 'beyond the published days'
    Assert-Fixed '2026-07-10T18:00:00Z' (Get-Schedule @{next_connectivity='2026-07-10T21:00:00+00:00'}) $edge 'until midnight in summer'
    Assert-Scheduled '2026-07-10T21:30:00Z' (Get-Schedule @{next_connectivity='2026-07-10T23:00:00+00:00'}) '2026-07-10T23:00:00Z' '1h 30m' 'after midnight in summer'
    # Kyiv clocks go forward at 01:00 UTC on 29 March and back at 01:00 UTC on 25 October 2026.
    Assert-Scheduled '2026-03-28T21:00:00Z' (Get-Schedule @{next_connectivity='2026-03-29T05:00:00+03:00';status_tomorrow='schedule_applies'}) '2026-03-29T02:00:00Z' '5h 00m' 'night with 23 hours in the day'
    Assert-Fixed '2026-03-28T21:00:00Z' (Get-Schedule @{next_connectivity='2026-03-28T22:00:00+00:00'}) $edge 'midnight before the clocks go forward'
    Assert-Fixed '2026-03-29T18:00:00Z' (Get-Schedule @{next_connectivity='2026-03-29T21:00:00+00:00'}) $edge 'midnight after the clocks go forward'
    Assert-Scheduled '2026-10-24T20:00:00Z' (Get-Schedule @{next_connectivity='2026-10-25T05:00:00+02:00';status_tomorrow='schedule_applies'}) '2026-10-25T03:00:00Z' '7h 00m' 'night with 25 hours in the day'
    Assert-Scheduled '2026-10-25T18:00:00Z' (Get-Schedule @{next_connectivity='2026-10-25T21:00:00+00:00'}) '2026-10-25T21:00:00Z' '3h 00m' '23:00 after the clocks go back'
    Assert-Fixed '2026-10-25T18:00:00Z' (Get-Schedule @{next_connectivity='2026-10-25T22:00:00+00:00'}) $edge 'midnight after the clocks go back'

    # Nothing confirms the day after tomorrow, so the midnight that closes tomorrow is not a known return.
    foreach ($at in @($noon,'2026-12-30T21:30:00Z')) {
        Assert-Fixed $at (Get-Schedule @{next_connectivity='2026-12-31T22:00:00+00:00';status_tomorrow='schedule_applies'}) $over "until the end of tomorrow from $at"
        Assert-Scheduled $at (Get-Schedule @{next_connectivity='2026-12-31T21:59:00+00:00';status_tomorrow='schedule_applies'}) '2026-12-31T21:59:00Z' $(if ($at -eq $noon) { '33h 59m' } else { '24h 29m' }) "until one minute before the end of tomorrow from $at"
    }

    # A return 24 hours or more away names its day.
    $applies = @{next_connectivity='2026-12-31T20:00:00+00:00';status_tomorrow='schedule_applies'}
    $to = Get-Epoch '2026-12-31T20:00:00Z'
    $when = Get-When $to (Get-Epoch $noon)
    $a = Get-Planned $noon (Get-Schedule $applies) '"runtime":["16","h"],"battery":["500","W"]'
    Assert-TrayResult ($a.Menu -ceq "Until scheduled return ${when}: cut 250 W" -and $a.Hint -ceq "cut 250 W, due $when" -and
        $a.Headline -ceq "Cut about 250 W to last until the scheduled return $when" -and
        $a.Detail.Contains("Target: $when, 32h 00m away.")) 'name the day of a distant return'
    $a = Get-Planned $noon (Get-Schedule $applies) '"runtime":["0","h"],"battery":["500","W"]'
    Assert-TrayResult ($a.Headline -ceq "The scheduled return $when is out of reach on battery alone") 'name the day when out of reach'
    $a = Get-Planned '2026-12-30T20:00:00Z' (Get-Schedule $applies) '"runtime":["12","h"],"battery":["500","W"]'
    $when = Get-When $to ($to - 86400)
    Assert-TrayResult ($a.Hint -ceq "cut 250 W, due $when") 'name the day at exactly 24 hours'
    $a = Get-Planned '2026-12-30T20:00:01Z' (Get-Schedule $applies) '"runtime":["12","h"],"battery":["500","W"]'
    Assert-TrayResult ($a.Hint -ceq "cut 250 W, due $(Get-Clock $to)") 'clock time below 24 hours'

    # A changed outage group leaves unavailable sensors on the device. Two live candidates are ambiguous.
    $old = @(foreach ($key in $icons.Keys) { ,@("sensor.former_$key",'unavailable',$icons[$key]) })
    Assert-Scheduled $noon (Get-Schedule @{} $old) '2026-12-30T16:00:00Z' '4h 00m' 'ignore sensors of a former group'
    Assert-Fixed $noon (Get-Schedule @{} @(,@('sensor.other','schedule_applies','mdi:calendar-today'))) $off 'two status sensors'
    Assert-Fixed $noon (Get-Schedule @{} @(,@('sensor.other','2026-12-30T17:00:00+00:00','mdi:calendar-check'))) 'The outage schedule has no return time.' 'two return times'
    $custom = '{"state":"outage","sensors":[["sensor.demo_status_today","schedule_applies","mdi:star"],["sensor.demo_next_connectivity","2026-12-30T16:00:00+00:00",null]]}'
    Assert-Scheduled $noon $custom '2026-12-30T16:00:00Z' '4h 00m' 'changed icons with the usual IDs'

    # The schedule works without a fixed time. Otherwise the message explains both.
    $a = Get-Planned $noon (Get-Schedule) $base $false $null
    Assert-TrayResult ($a.HasTarget -and $a.Menu -ceq "Until scheduled return ${six}: cut 250 W") 'schedule without a fixed target'
    $a = Get-Planned $noon (Get-Schedule @{status_today='emergency_shutdowns'}) $base $false $null
    Assert-TrayResult (-not $a.HasTarget -and $a.Menu -ceq 'Autonomy target' -and $a.Hint -eq '' -and
        $a.Detail.EndsWith("in Settings.`nEmergency shutdowns suspend the outage schedule.")) 'no target of either kind'
    foreach ($case in @(
        @('"runtime":["0","h"],"battery":["500","W"]','out of reach',"The scheduled return at $six is out of reach on battery alone",''),
        @('"runtime":["2","h"]','cut load by 50%',"Cut the load by about 50% to last until the scheduled return at $six","cut 50%, due $six"),
        @('"runtime":["2","h"],"battery":["250","W"],"energy":["2","kWh"]','stay below 500 W',"Keep the load below 500 W to last until the scheduled return at $six","max 500 W, due $six"),
        @('"runtime":["2","h"],"battery":["500","W"],"house":["900","W"]','cut at least 250 W',"Cut at least 250 W to last until the scheduled return at $six",''),
        @('"runtime":["4.1","h"]','just enough',"Just enough battery until the scheduled return at $six",''),
        @('"runtime":["6","h"]','on track',"Enough battery until the scheduled return at $six",''),
        @('"runtime":null','no estimate',"No estimate until the scheduled return at $six",''),
        @('"battery":["-300","W"]','battery not discharging','The battery is not discharging','')
    )) {
        $a = Get-Planned $noon (Get-Schedule) $case[0]
        Assert-TrayResult ($a.Menu -ceq "Until scheduled return ${six}: $($case[1])" -and $a.Headline -ceq $case[2] -and $a.Hint -ceq $case[3] -and
            $a.Detail.Contains('Source: outage schedule.')) "name the schedule: $($case[1])"
        Assert-Fixed $noon (Get-Schedule @{status_today='waiting_for_schedule'}) "Today's outage schedule is not published yet." $case[1] $case[0]
    }

    $formType = $assembly.GetType('SettingsForm',$true)
    $discover = ($formType.GetField('DiscoverQuery',$static).GetRawConstantValue() | ConvertFrom-Json).template
    Assert-TrayResult ($discover.Contains("join('|') }}#{% for e in integration_entities('yasno_outages')")) 'entity list request'
    $ids = $formType.GetMethod('ParseIds',$static).Invoke($null,[object[]]@("sensor.demo_electricity|bad id|sensor.x') }}|calendar.demo|"))
    Assert-TrayResult (($ids -join ',') -ceq 'sensor.demo_electricity,calendar.demo') 'accept only entity IDs from Home Assistant'

    $params[0] = 'off|52|6|||Off since 21:10'.Split('|')
    $params[1] = 'off'
    $params[2] = 52
    $value = $tip.Invoke($null,$params)
    $short = $adviceType::Tooltip($value,'cut 200 W for 08:00')
    Assert-TrayResult ($short.EndsWith('6h 00m left ' + [char]0xB7 + ' cut 200 W for 08:00') -and
        $short.StartsWith('GRID OFF since 21:10') -and $short.Length -le 63) 'action in the outage tooltip'
    foreach ($hint in @('cut 250 W, due 18:00','cut 1.5 kW, due 18:00')) {
        $short = $adviceType::Tooltip($value,$hint)
        Assert-TrayResult ($short.EndsWith('6h 00m left ' + [char]0xB7 + ' ' + $hint) -and $short.Length -le 63) "scheduled action in the outage tooltip: $hint"
    }
    $dot = ' ' + [char]0xB7 + ' '
    Assert-TrayResult ($adviceType::Tooltip($value,'cut 250 W, due tomorrow 18:00') -ceq $value -and
        $adviceType::Tooltip("GRID OFF${dot}52%`n6h 00m left${dot}tomorrow 04:00",'cut 250 W, due tomorrow 18:00') -ceq
            "GRID OFF${dot}52%`n6h 00m left${dot}cut 250 W, due tomorrow 18:00") 'keep the tooltip limit when the hint names the day'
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
