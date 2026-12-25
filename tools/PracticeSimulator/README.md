# 练习模拟器

在仓库根目录运行 `dotnet run --project tools/PracticeSimulator`，再打开 Debug 版 GenshinPiano，在练习页选择跟弹或节奏模式并点击「游戏内跟弹」。切到模拟器，看到播放图标后按 F9 或空格。按减号或加号调整间距，按 F5 重新自动识别。先按 F6 进入手动校准，再指向 Q、M 中心各按一次 F6。按 F10 结束并清空进度，保留浮窗，按 Esc 结束并留在模拟器。模拟器无音频。

在仓库根目录运行 `dotnet run --project tools/PracticeSimulator -- --detect "截图1.jpg" "截图2.png"`，可离线输出截图尺寸及推算的 Q、M 中心坐标（像素）。未检测到时输出 `miss`。

## 自动验证

关闭手动跟弹后运行 `dotnet run --project tools/PracticeSimulator -- --test`。测试期间请保持桌面解锁，避免切换窗口。进程返回 0 表示通过，日志位于 `tools/PracticeSimulator/bin/Debug/net10.0-windows/self-test.log`。

测试在模拟器进程中加载主程序的悬浮窗和独立临时设置，使用真实前台窗口、客户区坐标和 Windows 命中测试。测试时钟、指针校准位置和按键事件由测试程序提供，不移动系统鼠标，不验证物理键盘钩子或主程序页面入口。只有 Debug 主程序识别模拟器，自动演奏白名单保持不变。
