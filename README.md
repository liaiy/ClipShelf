# ClipShelf 剪贴收藏夹

Windows 桌面剪贴板历史工具。文字和图片保存在本机，支持按日期及类型查找、预览图片和批量清理。

## 使用

- 运行 `ClipShelf.exe`。默认按 `Ctrl + Alt + V` 唤起窗口，也可双击托盘图标。快捷键可在窗口右上角修改。
- 「当前剪贴板」实时显示文字摘要、图片缩略图和尺寸，或复制的文件名和数量。文件仅供预览。带有排除监控标记的内容会隐藏并跳过记录。
- 按 `Ctrl + F` 聚焦顶部搜索框，输入关键词即可全文搜索文字记录。点击匹配片段可复制全文，按 `Esc` 或点击「×」清空搜索。
- 单击记录或按回车复制。右键点击图片预览，左右拖动或按方向键跨页切换，按 Esc 关闭预览。
- 选择「文字」或「图片」筛选记录，可结合日期和每页条数使用。
- 「清除历史」支持指定起止日期、清除最新或最早的若干条记录，以及清除当前范围。确认前会显示条数和预计释放的空间。
- 窗口底部显示历史占用和保存路径。「更改位置」会把历史及设置迁移到选定的空文件夹。
- 关闭主窗口后程序继续在托盘运行。右键托盘图标选择「退出」可停止记录。使用 `--background` 参数可直接启动到托盘。

## 本地数据

程序运行期间会记录复制的文字和图片，默认存放在 `%LOCALAPPDATA%\ClipShelf\History`。文字以 UTF-8 文本保存，图片以 PNG 保存，文件未加密。剪贴内容可能包含密码等隐私信息，请妥善选择存储位置。程序支持 Windows 的 `ExcludeClipboardContentFromMonitorProcessing` 剪贴板标记。

## 编译

在安装了 .NET Framework 4.8 的 64 位 Windows 上，在源码目录打开 PowerShell 运行以下命令。应用使用 Windows Forms，无需安装第三方依赖。

```powershell
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 /win32icon:ClipShelf.ico /out:ClipShelf.exe ClipShelf.cs
```
