# AuroraDesk

AuroraDesk 是一个 Windows 桌面收纳、快速搜索和外观定制工具。

## 收纳盒快捷键

单击选中，双击打开。按住 `Ctrl` 可点选多项，按住 `Shift` 可选中一段，方向键可在列表中移动。

| 快捷键 | 操作 |
| --- | --- |
| `Ctrl+A` | 全选当前列表里显示的项目 |
| `Ctrl+C` / `Ctrl+X` | 复制 / 剪切选中的文件和文件夹 |
| `Ctrl+V` | 粘贴到正在浏览的这一层，不覆盖同名项目 |
| `F2` / `Delete` | 重命名一项 / 确认后移至回收站 |
| `Enter` / `Alt+Enter` | 打开 / 查看属性 |
| `Alt+↑` / `Backspace` | 返回上一级 |

文件列表支持与资源管理器互相复制、剪切和粘贴。输入框聚焦时，文本编辑快捷键照常工作。开启「桌面文件保留在原位」后，收纳盒内不允许剪切、粘贴，也不会重命名或删除桌面原件。

## 打包与更新

1. 在 `src/AuroraDesk.App/AuroraDesk.App.csproj` 中把 `<Version>` 更新为三段数字，例如 `1.1.0`。
2. 在 Windows 上准备 .NET 9 SDK、Visual Studio C++ Build Tools 和 Windows SDK。检查 `src/AuroraDesk.TaskbarTap/build_tap.ps1` 中的工具路径，再运行 `.\publish.ps1`。
3. 在 GitHub Releases 中使用对应标签（例如 `v1.1.0`），上传脚本生成的 `AuroraDesk_Portable_v1.1.0.zip`。保留脚本生成的文件名和压缩包结构，不要用 GitHub 自动生成的 Source code ZIP 代替。

便携版在启动后后台查询 GitHub Releases，只按数字版本号判断新旧。选择「忽略此版本」后，只有更高的版本才会再次提示。选择「下载并安装」后，程序会从 GitHub 下载便携包并重启，不覆盖用户设置、收纳文件或备份。
