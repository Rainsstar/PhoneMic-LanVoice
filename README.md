# 手机麦克风 · PhoneMic (LanVoiceInput)

把 Android 手机变成电脑的**低延迟无线麦克风** + **语音输入/剪贴板/截图联动工具**，纯局域网直连（无需云端、无需注册账号）。

## 核心功能

### 1. 手机变电脑无线麦克风（UDP 低延迟直连）
- **双协议自适应**：
  - `LVM1`：极低延迟档（`48kHz / 10ms`，`VOICE_COMMUNICATION` 回声消除）
  - `LVM2`：省电对话档（`16kHz / 40ms`，发包数降 4 倍、轻量 `MIC` 源 + 纯整型 VAD 安静 `0.6s` 自动停发包）
  - `LVK1`：`10s` 超低功耗心跳保活（Wi-Fi 唤醒降 10 倍，电脑端 `28s` 超时）
  - `LVB1`：主动暂停告别包，电脑端秒切「已暂停」
  - `LVC1`：**双向焦点联动休眠**（电脑光标离开输入框 `0ms` 停识别、默认 `15s` 宽限期后通知手机 `recorder.stop()` 硬件休眠；点进输入框瞬间唤醒）
- **静音真停硬件采集**：静音时调用 `AudioRecord.stop()` 降低硬件耗电，仅保持 `10s` 心跳不掉线。
- **持续模式 30 分钟保护**：连续安静满 30 分钟自动停止释放麦克风与 `WakeLock`。
- **PC 端增益与监控**：支持托盘一键静音、`100%–250%` 增益调节、主窗口实时音量条与丢包率监控。

### 1.5. 电脑端原生离线语音识别（SenseVoiceSmall · `sherpa-onnx`）
- **进程内 C# 引擎（`org.k2fsa.sherpa.onnx` 2.0.4，Apache-2.0）**：零 Python / PyTorch 依赖，Windows `win-x64` 发布体积仅 `~23 MB`。
- **双门限 VAD + 自适应底噪**：`300ms` 前置预缓冲、`950ms` 自然停顿断句、`100ms` 最短句保留（短词不丢），`48kHz` 自动 `3:1` 降采样为 `16kHz`。
- **仅焦点在输入框时识别**：Win32 光标 + UI Automation 双层检测，移出输入框 `0ms` 暂停识别防误输；默认 `15s` 后自动让手机进入硬件休眠。
- **一键下载模型**：首次使用点击电脑端主窗口「下载模型」（GitHub 失败自动切 `hf-mirror.com` 镜像，约 `155 MB` 压缩包 / `228 MB` 解压）。

### 2. 悬浮球双模手势 & 极省电待机（`:float` 独立进程）
- 彻底取消定时轮询，改用 **Broadcast 广播驱动 + 亮屏同步**，息屏零唤醒。
- `60dp` 大号圆形悬浮球（原语音输入框面板代码完整保留在 `FloatingBallService.java` 中，`SIMPLE_MIC_TOGGLE_ONLY = false` 即可恢复）：

| 当前状态 | 操作 | 行为 | 外观 |
|---|---|---|---|
| 已暂停 | **单击** | 单次说话（6s 未开口 / 说完停顿 2.2s 自动停） | 蓝青 `🎙️` → 橙黄 `●` |
| 单次说话中 | **单击** | 立刻暂停 | 橙黄 `●` → 蓝青 `🎙️` |
| 单次说话中 | **双击** | 升级为持续监听不退出 | 橙黄 `●` → 红紫 `∞` |
| 已暂停 | **双击** | 持续监听对话不退出 | 蓝青 `🎙️` → 红紫/绿 `∞` |
| 持续监听中 | **双击** | 暂停持续监听 | `∞` → 蓝青 `🎙️` |
| 持续监听中 | **单击** | 防误触（提示双击暂停） | 保持 `∞` |
| 任意 | **长按 0.7s** | 关闭悬浮球 | 退出 |

- **一键「🍃 仅留悬浮球极省电」**：关闭截屏自动同步服务、销毁主界面 `WebView` 与 `WebSocket`，只保留零轮询 `:float` 悬浮球。

### 3. 语音文字上屏 & 剪贴板/截图联动
- 支持「停顿上屏 / 实时流式 / 镜像编辑 / 手动发送」四种文字输入模式。
- 支持手机 ↔ 电脑双向剪贴板（用完即焚）、手机截屏自动上传电脑剪贴板。

---

## 快速使用

### 电脑端前置准备（Windows 10/11）
1. **安装虚拟声卡**（二选一，推荐 VB-Audio Virtual Cable）：
   - [VB-Audio Virtual Cable](https://vb-audio.com/Cable/)（WHQL 签名，Windows 11 默认可用）
   - 或开源 [Virtual-Audio-Driver](https://github.com/VirtualDisplay/Virtual-Audio-Driver/releases)
2. **开启 Windows 麦克风隐私权限**：设置 → 隐私和安全性 → 麦克风 → 开启「麦克风访问权限」和「允许桌面应用访问麦克风」。
3. **放行局域网防火墙端口**：运行 `安装开源虚拟声卡.bat`（自动检测现有虚拟声卡并放行 `UDP 18766` 局域网入站规则，兼容公用/专用网络）。
4. **启动电脑端**：双击 `app_v2\LanVoiceInput.exe`（或 `启动语音联动.bat`）。在微信 / 腾讯会议 / Discord 中把麦克风选为 **`CABLE Output (VB-Audio Virtual Cable)`**。

### 手机端（Android 8.0+）
1. 用手机浏览器扫描电脑端窗口二维码，或直接从 **GitHub Releases** 下载 `LanVoiceInput-latest.apk` 安装并授予麦克风与悬浮窗权限。
2. 如需后台不被强杀（如小米 HyperOS），请在系统「应用信息」中将省电策略设为「无限制」并开启「自启动」。

---

## GitHub Actions 自动打包

本仓库自带 [.github/workflows/build-release.yml](.github/workflows/build-release.yml)：
- 推送到 `main` / PR / 手动触发：自动并行构建 **Windows x64 ZIP** 与 **Android Release APK** 并上传到 Actions Artifacts。
- 推送标签 `v*`（如 `git tag v1.4.6 && git push origin v1.4.6`）：自动创建 **GitHub Release** 并附上双端安装包及 `version.json`。

### 可选：配置 Android 正式签名 Secrets
未配置 Secrets 时，CI 会自动使用 debug 签名构建可安装测试包。如需与本地相同的正式签名（支持覆盖升级），请在仓库 `Settings → Secrets and variables → Actions` 添加：

| Secret 名称 | 说明 |
|---|---|
| `ANDROID_KEYSTORE_BASE64` | `release.jks` 的 Base64 编码字符串 |
| `ANDROID_STORE_PASSWORD` | Keystore 密码 |
| `ANDROID_KEY_ALIAS` | 密钥别名（如 `lanvoice_release`） |
| `ANDROID_KEY_PASSWORD` | 密钥密码 |

## 本地构建

- **电脑端（.NET 9 SDK）**：
  ```powershell
  dotnet publish LanVoiceInput.csproj -c Release -o app_v2 --no-self-contained
  ```
- **手机端（JDK 17/21 + Android SDK 35 + Gradle 8.14.3）**：
  ```powershell
  powershell -ExecutionPolicy Bypass -File .\build_apk.ps1
  ```

## License

MIT
