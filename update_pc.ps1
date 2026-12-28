$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$appDir = Join-Path $root 'app_v2'
$exePath = Join-Path $appDir 'LanVoiceInput.exe'

Write-Host '==================================================' -ForegroundColor Cyan
Write-Host '  局域网语音输入联动 - 电脑端一键更新并重启' -ForegroundColor Cyan
Write-Host '==================================================' -ForegroundColor Cyan
Write-Host ''

try {
    Write-Host '[1/3] 正在关闭旧版电脑端进程...' -ForegroundColor Yellow
    Get-Process -Name 'LanVoiceInput' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 800

    Write-Host '[2/3] 正在发布新版电脑端程序（含截图同步、双向剪贴板、镜像编辑、悬浮球页面）...' -ForegroundColor Yellow
    Push-Location $root
    try {
        & dotnet publish 'LanVoiceInput.csproj' -c Release '-p:BaseOutputPath=build_out\' -o $appDir --no-self-contained --nologo
        if ($LASTEXITCODE -ne 0) {
            throw "dotnet publish 失败（退出码 $LASTEXITCODE）。"
        }
    } finally {
        Pop-Location
    }

    Write-Host '[3/3] 正在启动新版电脑端...' -ForegroundColor Green
    Start-Process -FilePath $exePath -WorkingDirectory $appDir
    Write-Host ''
    Write-Host '更新并启动成功！现在刷新手机 App 即可看到悬浮球开关与截图/剪贴板同步栏。' -ForegroundColor Green
    Start-Sleep -Seconds 2
} catch {
    Write-Host ''
    Write-Host "[错误] $($_.Exception.Message)" -ForegroundColor Red
    Read-Host '按回车键退出'
    exit 1
}
