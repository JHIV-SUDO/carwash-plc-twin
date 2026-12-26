# 龙门往复式自动洗车机

用 Unity 6 演示一台自动洗车机怎样执行 PLC 顺序控制。按下启动，龙门沿导轨往返，完成高压预洗、喷洒清洁剂、间歇精刷和两轮吹干。屏幕上可以同时观察限位开关、计时器、互锁后的输出和车身变化。

[下载 Windows 版](https://github.com/JHIV-SUDO/carwash-plc-twin/releases/latest/download/CarWashTwin-Windows-x64.zip) · [观看 40.6 秒有声演示](https://github.com/JHIV-SUDO/carwash-plc-twin/releases/latest/download/CarWashTwin.mp4)

![Unity 独立程序待机界面](docs/overview.jpg)

## 运行

Windows 64 位系统解压整个压缩包，打开 `CarWashTwin` 文件夹，双击 `Start.bat`。也可以直接运行 `CarWash3D_Twin.exe`，请保留同级数据文件夹。模拟器在本地运行，无需安装 TIA Portal、连接 PLC 或启动 Unity 编辑器。界面为中文。

| 操作 | 功能 |
|---|---|
| 空格 | 启动或正常停止 |
| 1 至 5 | 总览、跟拍、特写、顶视、控柜 |
| 鼠标拖动、滚轮、R | 环绕、缩放、恢复当前机位 |
| H、M | 显隐操作面板、切换声音 |
| 速度按钮 | 切换演示速度，选 3× 可快速看完全程 |

待机时设备保持安静。启动后能听到水泵、喷淋、刷辊和风机分段运行。演示中的声音由程序合成。

![预洗、喷泡、精刷与吹干](docs/process.jpg)

## 观察控制逻辑

- **洗车许可**  在原点将 B1 切换成车辆未到位，再按启动，观察联锁提示。恢复到位后启动。
- **间歇精刷**  S5 和 S7 移动龙门，S6 和 S8 在停位时启动滚刷。对照面板的电机输出与刷辊动作。
- **故障恢复**  在行程中触发急停，观察输出切断。解除急停、确认故障，按 SB3 回原点，再按 SB1 启动。
- **卡阻测试**  注入卡阻时，演示程序会预置看门狗计时至 26.5 秒，方便观察 30 秒超时保护。

## 从源码打开

用 Unity `6000.7.0f1` 打开仓库根目录，进入 [CarWashTwin.unity](Assets/Scenes/CarWashTwin.unity) 后按 Play。构建 Windows 程序时，在 Build Profiles 中选用 Windows x86-64，场景列表只保留 CarWashTwin。

[PLC 扫描与状态机](Assets/Scripts/CarWashPLCSimulator.cs) 生成每一帧的 [输入输出快照](Assets/Scripts/CarWashPLCState.cs)。[工位机构](Assets/Scripts/CarWashVisualRig.cs)、[控制面板](Assets/Scripts/CarWashHUDController.cs) 和 [设备声音](Assets/Scripts/CarWashProcessAudio.cs) 共用这份快照。[工位模型](Assets/Models/CarWashBay.fbx) 保留了独立的刷轴、滑架和行走轮。

本项目用于课堂仿真。仓库仅包含独立演示工程，未接入真实设备。控柜屏幕为待机和运行两种示意画面，实时信号见主面板。

## 复现实机演示

在解压后的程序目录打开 PowerShell。以下命令会各建一个空目录，分别生成全流程截图和可合成视频的原始画面与立体声。

```powershell
$qa = New-Item -ItemType Directory -Path ("qa-" + [guid]::NewGuid())
Start-Process -FilePath .\CarWash3D_Twin.exe -ArgumentList @('-screen-fullscreen','0','-screen-width','1600','-screen-height','900','-washQA',('"'+$qa.FullName+'"')) -Wait
Get-Content -LiteralPath (Join-Path $qa.FullName 'result.txt')

$movie = New-Item -ItemType Directory -Path ("movie-" + [guid]::NewGuid())
Start-Process -FilePath .\CarWash3D_Twin.exe -ArgumentList @('-screen-fullscreen','0','-screen-width','1920','-screen-height','864','-washMovie',('"'+$movie.FullName+'"')) -Wait
```

测试窗口会自动切换视角并退出。`trace.csv` 可对照每一帧的运行状态。视频素材包含 1,218 张连续 JPEG 和 `process.wav`，按 30 帧每秒播放共 40.6 秒。

## 许可

本项目原创代码和模型采用 [MIT 许可](LICENSE)。Unity 编辑器、运行库及依赖包遵循各自的许可条款。
