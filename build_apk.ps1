$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8

$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$androidDir = Join-Path $root 'AndroidApp'
$releaseDir = Join-Path $root 'releases'
$localSdk = if (Test-Path 'E:\') { 'E:\AndroidSdk' } else { Join-Path $root 'android-sdk' }

Write-Host '==================================================' -ForegroundColor Cyan
Write-Host '  局域网语音输入联动 - Android APK 一键打包工具' -ForegroundColor Cyan
Write-Host '==================================================' -ForegroundColor Cyan
Write-Host ''

try {
    # 1. 查找本地 Gradle
    $gradleBin = $null
    $distsDir = Join-Path $env:USERPROFILE '.gradle\wrapper\dists'
    if (Test-Path $distsDir) {
        $found = Get-ChildItem -Path $distsDir -Filter 'gradle.bat' -Recurse -ErrorAction SilentlyContinue |
            Where-Object { $_.FullName -match 'gradle-8\.14' } |
            Select-Object -First 1
        if (-not $found) {
            $found = Get-ChildItem -Path $distsDir -Filter 'gradle.bat' -Recurse -ErrorAction SilentlyContinue |
                Select-Object -First 1
        }
        if ($found) { $gradleBin = $found.FullName }
    }
    if (-not $gradleBin) {
        $cmd = Get-Command gradle -ErrorAction SilentlyContinue
        if ($cmd) { $gradleBin = $cmd.Source }
    }
    if (-not $gradleBin) {
        throw '未找到 Gradle 8.x，请先安装 Gradle。'
    }
    Write-Host "[1/4] 使用 Gradle: $gradleBin" -ForegroundColor Green

    # 2. 检测已有 Android SDK；若未安装则自动下载到 E:\AndroidSdk
    $sdkPath = $null
    $candidates = @(
        @(
            $localSdk,
            $env:ANDROID_HOME,
            $env:ANDROID_SDK_ROOT,
            (Join-Path $env:LOCALAPPDATA 'Android\Sdk'),
            'C:\Android\Sdk'
        ) | Where-Object { $_ -and (Test-Path (Join-Path $_ 'platforms\android-35\android.jar')) }
    )

    if ($candidates.Count -gt 0) {
        $sdkPath = $candidates[0]
        Write-Host "[2/4] 检测到本地 Android SDK: $sdkPath" -ForegroundColor Green
    } else {
        $sdkPath = $localSdk
        Write-Host "[2/4] 首次运行：正在自动配置精简版 Android SDK 到 $sdkPath（仅需下载一次）..." -ForegroundColor Yellow
        New-Item -ItemType Directory -Force -Path $sdkPath | Out-Null

        $sdkManager = Join-Path $sdkPath 'cmdline-tools\latest\bin\sdkmanager.bat'
        if (-not (Test-Path $sdkManager)) {
            $toolsZip = Join-Path $sdkPath 'cmdline-tools.zip'
            $toolsUrl = 'https://dl.google.com/android/repository/commandlinetools-win-11076708_latest.zip'
            Write-Host '      正在下载 Android Command-Line Tools（约 140MB）...'
            & curl.exe -L --fail --progress-bar -o $toolsZip $toolsUrl
            if ($LASTEXITCODE -ne 0) {
                throw '下载 Android 命令行工具失败，请检查网络连接后重试。'
            }

            Write-Host '      正在解压命令行工具...'
            $cmdlineRoot = Join-Path $sdkPath 'cmdline-tools'
            New-Item -ItemType Directory -Force -Path $cmdlineRoot | Out-Null
            $extracted = Join-Path $cmdlineRoot 'cmdline-tools'
            $latestDir = Join-Path $cmdlineRoot 'latest'
            if (Test-Path $extracted) { Remove-Item -Recurse -Force $extracted }
            if (Test-Path $latestDir) { Remove-Item -Recurse -Force $latestDir }

            & tar -xf $toolsZip -C $cmdlineRoot
            if ($LASTEXITCODE -ne 0) {
                Expand-Archive -Path $toolsZip -DestinationPath $cmdlineRoot -Force
            }
            Move-Item -Path $extracted -Destination $latestDir
            Remove-Item -Force $toolsZip -ErrorAction SilentlyContinue
        }

        $env:ANDROID_HOME = $sdkPath
        $env:ANDROID_SDK_ROOT = $sdkPath

        Write-Host '      正在自动同意 SDK 许可协议...'
        $yesInput = (1..30 | ForEach-Object { 'y' }) -join [Environment]::NewLine
        $yesInput | & $sdkManager "--sdk_root=$sdkPath" --licenses | Out-Null

        Write-Host '      正在安装 Android 35 平台与构建工具（约 110MB）...'
        & $sdkManager "--sdk_root=$sdkPath" 'platforms;android-35' 'build-tools;35.0.0'
        if ($LASTEXITCODE -ne 0) {
            throw '安装 Android 35 SDK 组件失败，请检查网络后重试。'
        }
    }

    $env:ANDROID_HOME = $sdkPath
    $env:ANDROID_SDK_ROOT = $sdkPath

    # 写入 local.properties（无 BOM ASCII）
    $sdkEscaped = $sdkPath.Replace('\', '\\').Replace(':', '\:')
    $localProps = Join-Path $androidDir 'local.properties'
    [System.IO.File]::WriteAllText($localProps, "sdk.dir=$sdkEscaped`r`n", [System.Text.Encoding]::ASCII)

    # 3. 读取 version.properties 并编译 APK
    $vCode = 1
    $vName = '1.0.0'
    $vLog = '新版本更新'
    $verFile = Join-Path $androidDir 'version.properties'
    if (Test-Path $verFile) {
        foreach ($line in Get-Content -Path $verFile -Encoding UTF8) {
            if ($line -match '^\s*VERSION_CODE\s*=\s*(\d+)') { $vCode = [int]$Matches[1] }
            elseif ($line -match '^\s*VERSION_NAME\s*=\s*(.+)$') { $vName = $Matches[1].Trim() }
            elseif ($line -match '^\s*CHANGELOG\s*=\s*(.+)$') { $vLog = $Matches[1].Trim() }
        }
    }

    # 2.5 确保本地 keystore.properties 存在（若首次生成 release.jks 则同时写入，均已被 .gitignore 忽略）
    $keystorePath = Join-Path $androidDir 'release.jks'
    $keystorePropsPath = Join-Path $androidDir 'keystore.properties'
    if (-not (Test-Path $keystorePath)) {
        Write-Host '      正在生成专属正式签名证书 release.jks（有效期 25 年）...' -ForegroundColor Yellow
        $genPass = -join ((48..57) + (65..90) + (97..122) | Get-Random -Count 20 | ForEach-Object { [char]$_ })
        & keytool -genkeypair -v -keystore $keystorePath -storetype PKCS12 -alias 'lanvoice_release' -keyalg RSA -keysize 2048 -validity 9125 -storepass $genPass -keypass $genPass -dname 'CN=LanVoiceInput, OU=Personal, O=LanVoice, L=Local, ST=Local, C=CN' | Out-Null
        if ($LASTEXITCODE -ne 0) {
            throw '生成 release.jks 签名证书失败，请检查 JDK keytool 是否可用。'
        }
        $kpLines = "storeFile=release.jks`r`nstorePassword=$genPass`r`nkeyAlias=lanvoice_release`r`nkeyPassword=$genPass`r`n"
        [System.IO.File]::WriteAllText($keystorePropsPath, $kpLines, [System.Text.Encoding]::ASCII)
    }

    Write-Host "[3/4] 开始编译正式签名版 Android APK v$vName (Build $vCode) ..." -ForegroundColor Yellow
    Push-Location $androidDir
    try {
        & $gradleBin ':app:assembleRelease' '--no-daemon'
        if ($LASTEXITCODE -ne 0) {
            throw "Gradle 编译失败（退出码 $LASTEXITCODE）。"
        }
    } finally {
        Pop-Location
    }

    # 4. 发布到 releases 目录
    New-Item -ItemType Directory -Force -Path $releaseDir | Out-Null
    $builtApk = Join-Path $androidDir 'app\build\outputs\apk\release\app-release.apk'
    $targetApk = Join-Path $releaseDir 'LanVoiceInput-latest.apk'
    if (-not (Test-Path $builtApk)) {
        throw "未找到编译输出的 APK：$builtApk"
    }
    Copy-Item -Force $builtApk $targetApk

    $meta = [ordered]@{
        versionCode = $vCode
        versionName = $vName
        changelog   = $vLog
    } | ConvertTo-Json -Depth 3
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText((Join-Path $releaseDir 'version.json'), $meta, $utf8NoBom)

    Write-Host ''
    Write-Host '[4/4] 打包与发布成功！' -ForegroundColor Green
    Write-Host "  APK 路径: $targetApk"
    Write-Host "  当前版本: v$vName (Build $vCode)"
    Write-Host ''
    Write-Host '现在直接刷新手机上的扫码页面即可下载安装 App！' -ForegroundColor Cyan
} catch {
    Write-Host ''
    Write-Host "[错误] $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
