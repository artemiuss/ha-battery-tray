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
