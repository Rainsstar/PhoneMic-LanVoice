#Requires -Version 5.1
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

# 1. 自动提权为管理员
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host "正在请求管理员权限以安装虚拟声卡驱动并放行防火墙端口..." -ForegroundColor Yellow
    Start-Process powershell.exe -Verb RunAs -ArgumentList @("-NoExit", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", $PSCommandPath)
    exit 0
}

try { # TOP_LEVEL_GUARD
$workDir = Join-Path $PSScriptRoot "VirtualAudioDriver"
New-Item -ItemType Directory -Force -Path $workDir | Out-Null

Write-Host "==================================================" -ForegroundColor Cyan
Write-Host "  开源虚拟声卡 (Virtual-Audio-Driver) 一键配置" -ForegroundColor Cyan
Write-Host "==================================================" -ForegroundColor Cyan
Write-Host ""

function Find-VadInf([string]$dir) {
    $all = Get-ChildItem -Path $dir -Recurse -Filter "*.inf" -ErrorAction SilentlyContinue |
           Where-Object { $_.Name -match 'VirtualAudio|VAD|sysvad' }
    if (-not $all) { return $null }
    $x64 = $all | Where-Object { $_.FullName -match 'x64|amd64' } | Select-Object -First 1
    if ($x64) { return $x64 }
    return ($all | Select-Object -First 1)
}

function Try-ExtractLocalZip([string]$destDir) {
    $candidates = @()
    $candidates += Get-ChildItem -Path $destDir -Filter "*.zip" -ErrorAction SilentlyContinue
    $dlDir = Join-Path $env:USERPROFILE "Downloads"
    if (Test-Path $dlDir) {
        $candidates += Get-ChildItem -Path $dlDir -Filter "*Virtual*Audio*.zip" -ErrorAction SilentlyContinue
        $candidates += Get-ChildItem -Path $dlDir -Filter "*VAD*.zip" -ErrorAction SilentlyContinue
    }
    $latestZip = $candidates | Sort-Object LastWriteTime -Descending | Select-Object -First 1
    if ($latestZip) {
        Write-Host "      发现压缩包: $($latestZip.FullName)" -ForegroundColor Gray
        Write-Host "      正在解压到 $destDir ..." -ForegroundColor Gray
        Expand-Archive -Path $latestZip.FullName -DestinationPath $destDir -Force
        return $true
    }
    return $false
}

# 1.5 先检测是否已有正常工作的虚拟声卡（如 VB-Audio Virtual Cable）
$workingVirtual = Get-PnpDevice -Class MEDIA -Status OK -ErrorAction SilentlyContinue |
    Where-Object { $_.FriendlyName -match 'VB-Audio|Virtual Audio Driver|Virtual Mic' }
if ($workingVirtual) {
    Write-Host "[0/4] 检测到已有正常工作的虚拟声卡：$($workingVirtual[0].FriendlyName)" -ForegroundColor Green
    Write-Host "      无需重复安装 Virtual Audio Driver by MTT（将直接检查防火墙与系统麦克风权限）。" -ForegroundColor Gray
    $skipDriverInstall = $true
} else {
    $skipDriverInstall = $false
}

# 2. 查找本地驱动文件（优先项目目录，其次 Downloads 目录的 zip）
if (-not $skipDriverInstall) {
Write-Host "[1/4] 正在查找开源虚拟声卡驱动包..." -ForegroundColor Green
$infFile = Find-VadInf $workDir
if (-not $infFile) {
    if (Try-ExtractLocalZip $workDir) {
        $infFile = Find-VadInf $workDir
    }
}

if (-not $infFile) {
    Write-Host ""
    Write-Host "本地尚未检测到驱动压缩包，正在为你打开官方 Releases 页面：" -ForegroundColor Yellow
    Write-Host "  https://github.com/VirtualDisplay/Virtual-Audio-Driver/releases" -ForegroundColor Cyan
    Start-Process "https://github.com/VirtualDisplay/Virtual-Audio-Driver/releases"
    Write-Host ""
    Write-Host "请在浏览器中点击最新「Virtual Audio Driver (Signed, 25.7.14)」下的 .zip 驱动包下载（直接保存到默认“下载”文件夹即可）。" -ForegroundColor White
    Read-Host "下载完成后，回到本窗口按回车键继续自动安装"

    if (Try-ExtractLocalZip $workDir) {
        $infFile = Find-VadInf $workDir
    }
}

if (-not $infFile) {
    Write-Host "仍未找到 VirtualAudioDriver.inf。请将下载的 .zip 解压到 $workDir 后重新双击本脚本。" -ForegroundColor Red
    Read-Host "按回车键退出"
    exit 1
}

$infPath = $infFile.FullName
Write-Host "      驱动 INF: $infPath" -ForegroundColor Gray

# 从 INF 中提取 ROOT\* 硬件 ID（默认 ROOT\VirtualAudioDriver）
$hwId = "ROOT\VirtualAudioDriver"
$infText = Get-Content -Path $infPath -Raw -ErrorAction SilentlyContinue
if ($infText -match '(?i)(ROOT\\[A-Za-z0-9_.\-]+)') {
    $hwId = $Matches[1]
}
Write-Host "      硬件 ID : $hwId" -ForegroundColor Gray

# 3. 通过 Windows 原生 SetupAPI + NewDev 自动创建虚拟设备节点并安装驱动
Write-Host "[2/4] 正在注册并安装开源虚拟声卡驱动..." -ForegroundColor Green

$installerCs = @"
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class VadInstaller
{
    private const uint DICD_GENERATE_ID = 0x00000001;
    private const uint SPDRP_HARDWAREID = 0x00000001;
    private const uint DIF_REGISTERDEVICE = 0x00000019;
    private const uint INSTALLFLAG_FORCE = 0x00000001;
    private static readonly IntPtr INVALID_HANDLE_VALUE = new IntPtr(-1);

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetINFClassW(string infName, out Guid classGuid, StringBuilder className, uint classNameSize, out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiCreateDeviceInfoList(ref Guid classGuid, IntPtr hwndParent);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiCreateDeviceInfoW(IntPtr devInfoSet, string devName, ref Guid classGuid, string devDesc, IntPtr hwndParent, uint creationFlags, ref SP_DEVINFO_DATA devInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiSetDeviceRegistryPropertyW(IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData, uint property, byte[] propertyBuffer, uint propertyBufferSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiCallClassInstaller(uint installFunction, IntPtr devInfoSet, ref SP_DEVINFO_DATA devInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr devInfoSet);

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool UpdateDriverForPlugAndPlayDevicesW(IntPtr hwndParent, string hardwareId, string fullInfPath, uint installFlags, out bool rebootRequired);

    public static string Install(string infPath, string hardwareId, bool createNode)
    {
        if (createNode)
        {
            Guid classGuid;
            var className = new StringBuilder(64);
            uint reqSize;
            if (!SetupDiGetINFClassW(infPath, out classGuid, className, (uint)className.Capacity, out reqSize))
                return "ERR:SetupDiGetINFClassW:" + Marshal.GetLastWin32Error();

            IntPtr devInfoSet = SetupDiCreateDeviceInfoList(ref classGuid, IntPtr.Zero);
            if (devInfoSet == INVALID_HANDLE_VALUE)
                return "ERR:SetupDiCreateDeviceInfoList:" + Marshal.GetLastWin32Error();

            try
            {
                var devInfoData = new SP_DEVINFO_DATA();
                devInfoData.cbSize = (uint)Marshal.SizeOf(typeof(SP_DEVINFO_DATA));

                if (!SetupDiCreateDeviceInfoW(devInfoSet, className.ToString(), ref classGuid, null, IntPtr.Zero, DICD_GENERATE_ID, ref devInfoData))
                    return "ERR:SetupDiCreateDeviceInfoW:" + Marshal.GetLastWin32Error();

                byte[] hwBytes = Encoding.Unicode.GetBytes(hardwareId + "\0\0");
                if (!SetupDiSetDeviceRegistryPropertyW(devInfoSet, ref devInfoData, SPDRP_HARDWAREID, hwBytes, (uint)hwBytes.Length))
                    return "ERR:SetupDiSetDeviceRegistryPropertyW:" + Marshal.GetLastWin32Error();

                if (!SetupDiCallClassInstaller(DIF_REGISTERDEVICE, devInfoSet, ref devInfoData))
                    return "ERR:SetupDiCallClassInstaller:" + Marshal.GetLastWin32Error();
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(devInfoSet);
            }
        }

        bool reboot;
        if (!UpdateDriverForPlugAndPlayDevicesW(IntPtr.Zero, hardwareId, infPath, INSTALLFLAG_FORCE, out reboot))
            return "ERR:UpdateDriverForPlugAndPlayDevicesW:" + Marshal.GetLastWin32Error();

        return reboot ? "OK_REBOOT" : "OK";
    }
}
"@

Add-Type -TypeDefinition $installerCs -Language CSharp

$existing = Get-PnpDevice -Class MEDIA -ErrorAction SilentlyContinue | Where-Object { $_.InstanceId -like "ROOT\MEDIA\*" -and $_.FriendlyName -match 'Virtual Audio' }
$needCreate = ($null -eq $existing)
$res = [VadInstaller]::Install($infPath, $hwId, $needCreate)

if ($res -like "OK*") {
    Write-Host "      驱动安装成功！($res)" -ForegroundColor Green
    if ($res -eq "OK_REBOOT") {
        Write-Host "      提示：Windows 建议重启电脑以使虚拟声卡完全生效。" -ForegroundColor Yellow
    }
}
else {
    Write-Host "      自动安装返回：$res" -ForegroundColor Yellow
    Write-Host "      已将 INF 路径复制到剪贴板，正在打开 Windows 添加硬件向导（hdwwiz）..." -ForegroundColor Yellow
    Set-Clipboard -Value $infPath
    Write-Host "      请在向导中选：手动选择硬件 -> 声音、视频和游戏控制器 -> 从磁盘安装 -> 粘贴路径。" -ForegroundColor Cyan
    Start-Process "hdwwiz.exe"
}
} # end if (-not $skipDriverInstall)

# 4. 放行无线麦克风 UDP 18766 防火墙端口（限定 LocalSubnet，兼容 Public/Private Wi-Fi）
Write-Host "[3/4] 正在配置 Windows 防火墙放行局域网 UDP 18766 端口..." -ForegroundColor Green
$ruleName = "LanVoiceInput Wireless Mic (UDP 18766)"
try {
    $oldRule = Get-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
    if ($oldRule) {
        Remove-NetFirewallRule -DisplayName $ruleName -ErrorAction SilentlyContinue
    }
    New-NetFirewallRule -DisplayName $ruleName -Direction Inbound -Protocol UDP -LocalPort 18766 -RemoteAddress LocalSubnet -Action Allow -Profile Any | Out-Null
    Write-Host "      防火墙入站规则已添加（UDP 18766，仅局域网 LocalSubnet，兼容公用/专用网络）。" -ForegroundColor Green
}
catch {
    Write-Host "      防火墙规则设置跳过：$($_.Exception.Message)" -ForegroundColor Yellow
}

# 4.5 检查 Windows 系统级麦克风隐私开关
$hklmMic = (Get-ItemProperty "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone" -ErrorAction SilentlyContinue).Value
$hkcuMic = (Get-ItemProperty "HKCU:\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone" -ErrorAction SilentlyContinue).Value
if ($hklmMic -eq 'Deny' -or $hkcuMic -eq 'Deny') {
    Write-Host "[警告] Windows 系统级「麦克风访问权限」当前处于关闭状态 (HKLM=$hklmMic, HKCU=$hkcuMic)！" -ForegroundColor Red
    Write-Host "       已自动打开系统麦克风隐私设置，请将「麦克风访问」和「允许桌面应用访问麦克风」开启。" -ForegroundColor Yellow
    Start-Process "ms-settings:privacy-microphone"
} else {
    Write-Host "      Windows 麦克风隐私权限正常 (HKLM=$hklmMic, HKCU=$hkcuMic)。" -ForegroundColor Green
}

# 5. 检查当前已识别的音频设备
Write-Host "[4/4] 当前系统声音设备状态：" -ForegroundColor Green
Start-Sleep -Seconds 2
Get-PnpDevice -Class AudioEndpoint -Status OK -ErrorAction SilentlyContinue |
    Select-Object FriendlyName, Status |
    Format-Table -AutoSize

Write-Host "配置完成！" -ForegroundColor Cyan
Write-Host "下一步：" -ForegroundColor White
Write-Host "  1. 在本程序托盘右键 -> 无线麦克风输出设备 -> 保持「自动选择虚拟声卡」或选择 [虚拟声卡] Virtual Audio Driver"
Write-Host "  2. 在微信 / 腾讯会议 / Discord / Windows 声音设置里，将麦克风选为 Virtual Mic Driver"
Write-Host ""
Read-Host "按回车键关闭窗口"
}
catch {
    Write-Host ''
    Write-Host ('[运行出错] ' + $_.Exception.Message) -ForegroundColor Red
    Write-Host $_.ScriptStackTrace -ForegroundColor DarkGray
    Read-Host '按回车键关闭窗口'
}
