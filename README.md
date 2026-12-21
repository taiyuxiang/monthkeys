# MonthKeys · 日历

A local Windows calendar and memo board with a Simplified Chinese interface.

**[下载 Windows 版](https://github.com/taiyuxiang/monthkeys/releases/latest/download/MonthKeys-Windows.zip)** · [查看版本与校验值](https://github.com/taiyuxiang/monthkeys/releases/latest)

解压后双击 `MonthKeys.exe` 即可使用，无需安装或登录。界面为简体中文，使用 Windows 本地时间。日程提醒只在日历窗口运行时触发。

## 使用

- 点击日期查看或新建日程。支持全天、跨天和只填开始时间的日程。
- 拖动日程可以改期。拖到翻月键上稍作停留可跨月移动，按 `Ctrl+Z` 撤销上一次移动。
- 过去的日期和已结束的日程自动变灰。跨天日程按天淡化，改到未来会恢复原来的分类颜色。
- 点击「备忘录」管理便签。便签自动保存，可以拖动调整顺序。

在月历里按 `Ctrl+N` 新建日程，编辑时按 `Ctrl+Enter` 保存，按 `Esc` 退出编辑。

## 本地数据

日程和便签默认保存在 `%LOCALAPPDATA%\MonthKeys` 下的 `events.xml` 和 `notes.xml`。这些是未加密的本地文件。备份或换机时，请先关闭日历和连接它的工具，再复制数据目录。可通过环境变量 `MONTHKEYS_DATA_DIR` 指定其他目录。

## 从源码构建

在 64 位 Windows 上，使用 .NET Framework 4.8 的 WPF 程序集和系统自带的 C# 编译器。在仓库根目录打开 PowerShell，运行：

```powershell
.\build.ps1
```

输出文件为 `release\日历.exe`。发布包中将它命名为 `MonthKeys.exe`。

## 可选的本地工具接口

以 `--mcp` 参数启动程序，可通过标准输入输出向 MCP 客户端提供 `list_events` 和 `add_event`。不需要同时打开图形窗口。只连接你信任的客户端：它可以读取和添加日程，但这两个工具不提供便签访问。

## License

[MIT](LICENSE)
