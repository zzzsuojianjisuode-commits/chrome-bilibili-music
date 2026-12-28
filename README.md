# 弯道电台 · RoadRadio

在 Windows 11 上用 Google Chrome 后台播放 B 站 MV。WPF 迷你播放器显示当前歌词、封面和播放进度，支持全局快捷键与 XInput 手柄。使用 Windows 媒体会话控制播放，使用 Chrome 的辅助功能接口定位标签页。无需内置浏览器、浏览器扩展或游戏注入。

当前支持[王力宏歌曲音乐合集](https://www.bilibili.com/video/BV1U14y1K7hy/)和[周杰伦全 MV](https://www.bilibili.com/video/BV1fx411N7bU/)。曲库按分 P 建立索引，后台播放及连播顺序由 B 站页面决定。

## 从源码运行

需要 Windows x64、Chrome、.NET 10 SDK 和 Python 3.10 或更高版本。在仓库根目录打开 PowerShell 并执行

```powershell
.\build.ps1
python -X utf8 tools/import_library.py
.\dist\RoadRadio.exe
```

首次构建需要联网还原 NuGet 依赖。在另一台电脑运行发布目录需要安装 .NET 10 Desktop Runtime。导入脚本只读两个公开合集的分 P 信息，生成本地 `dist/tracks.json`，遇到已有索引会停止。可用 `--out dist-new` 导入到新目录，核对分 P 顺序后再合并。

启动后会尝试复用已打开的 MV 标签页，找不到时打开最近播放的曲目。Chrome 限制自动播放时，请在页面点一次播放。右下角列表可搜索、双击选曲。关闭窗口会收进托盘，点「…」可退出或关闭启动自动播放。

## 歌词和图片

仓库包含原创默认封面。个人曲库、播放记录、歌词和第三方图片不随源码分发。已有本地数据时，退出电台后将 `tracks.json`、`歌词` 和 `封面` 放在程序旁即可。歌词文件为 UTF-8 LRC，文件名用曲目 Key，例如 `歌词/BV1fx411N7bU_P052.lrc`。图片放在「封面」目录，索引里的 Cover 字段只写文件名。

可选的匹配工具使用 LRCLIB 搜索文字歌词，使用 iTunes Search 搜索专辑图片。只请求元数据、歌词文本和封面，不下载音视频。选择相应开关会向对应服务发送歌手名和歌名。使用前请确认适用的使用条款和授权。

```powershell
python -X utf8 tools/match_assets.py --key BV1fx411N7bU_P052 --lyrics --covers
```

去掉 `--key` 和后面的编号可处理全部曲目。工具跳过已有资源，只接受歌名和歌手匹配的结果。现场、电影剪辑、繁简体差异和版本差异可能导致空缺或时间偏差。程序会使用默认图，允许手动补入 LRC 和修正偏移。此工具不包含私人曲库中的逐首人工选版或校时结果。

## 游戏内操作

建议无边框窗口模式。歌词默认在主屏下方，拖动文字或封面可移动并记住位置，右键展开。置顶浮窗不保证能覆盖独占全屏游戏。

| 键盘组合 | 手柄 | 功能 |
| --- | --- | --- |
| Ctrl + Alt + 空格 | 单击 L3 或 R3 | 暂停或继续 |
| Ctrl + Alt + ← / → | 双击 L3 / R3 | 上一首或下一首 |
| Ctrl + Alt + ↑ / ↓ | | Chrome 音量 ±5%，影响同一输出设备的其他 Chrome 音频 |
| Ctrl + Alt + L / K | | 显示歌词 / 锁定穿透 |
| Ctrl + Alt + P / C / M | | 轮换位置 / 展开控制 / 主界面 |
| Ctrl + Alt + [ 或 ] | | 当前曲目歌词提前或延后 0.5 秒 |

按压摇杆的双击间隔约 420 毫秒。程序不拦截游戏操作，Steam Input 重映射可能改变按键。若 Chrome 只报告合集名且多首歌时长相近，可选中对应标签，或选择歌曲后点「绑定当前分 P」。

## 验证

```powershell
python -X utf8 tests/offline.py
```

离线集成测试使用合成的曲目信息、模拟手柄和媒体会话，覆盖单击、双击、同长曲目、会话中断、超时重试和防止误控其他视频。首次构建仍需 NuGet 依赖。真实手柄、游戏浮窗和 Chrome 页面跳转需要在 Windows 桌面验证。

`src` 为 WPF 项目，`tests` 存放测试，`tools` 存放曲库和资源工具。仅在构建目录运行程序，避免将本地数据提交到公开仓库。
