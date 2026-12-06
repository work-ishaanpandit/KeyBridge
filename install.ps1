$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$projPath = Join-Path $repoRoot "src\KeyBridge\KeyBridge.csproj"
$installDir = Join-Path $env:LOCALAPPDATA "Programs\KeyBridge"
$exePath = Join-Path $installDir "KeyBridge.exe"
$startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$shortcutPath = Join-Path $startMenuDir "KeyBridge.lnk"

$dotnet = Join-Path $env:LOCALAPPDATA "Microsoft\dotnet\dotnet.exe"
if (-not (Test-Path $dotnet)) {
    $cmd = Get-Command dotnet -ErrorAction SilentlyContinue
    if ($cmd) { $dotnet = $cmd.Source } else { throw "dotnet SDK not found." }
}

# Stop running KeyBridge instance cleanly before overwriting files
Get-Process -Name "KeyBridge" -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 400

Write-Host "Publishing KeyBridge to $installDir ..."
& $dotnet publish $projPath -c Release -o $installDir --no-self-contained
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# Create Start Menu shortcut
$wsh = New-Object -ComObject WScript.Shell
$sc = $wsh.CreateShortcut($shortcutPath)
$sc.TargetPath = $exePath
$sc.WorkingDirectory = $installDir
$sc.IconLocation = "$exePath,0"
$sc.Description = "KeyBridge — Bluetooth HID Keyboard Switcher"
$sc.Save()

# Update Windows startup Run entry to point to installed location
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"
Set-ItemProperty -Path $runKey -Name "KeyBridge" -Value "`"$exePath`" --minimized"

Write-Host "Installed: $exePath"
Write-Host "Start Menu shortcut: $shortcutPath"
Write-Host "Startup Run key updated."
