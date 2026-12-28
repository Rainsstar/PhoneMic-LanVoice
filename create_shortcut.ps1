$desktop = [Environment]::GetFolderPath('Desktop')
$lnkPath = Join-Path $desktop '局域网语音联动.lnk'
$ws = New-Object -ComObject WScript.Shell
$lnk = $ws.CreateShortcut($lnkPath)
$lnk.TargetPath = 'C:\Users\DX\LanVoiceInput\bin\Release\net9.0-windows\LanVoiceInput.exe'
$lnk.WorkingDirectory = 'C:\Users\DX\LanVoiceInput\bin\Release\net9.0-windows'
$lnk.Description = 'LAN Voice Input Sync'
$lnk.Save()
Write-Output "CREATED:$lnkPath"
