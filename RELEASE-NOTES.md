# ClipAssist v0.2.2 发布说明 / Release Notes

发布日期 / Release date: 2026-11-10

## 发布内容 / Package Contents

- `ClipAssist-0.2.2-portable-win-x64.zip` — 便携版 / Portable ZIP
- `ClipAssist-0.2.2-win-x64-setup.exe` — 当前用户级安装包 / Per-user installer
- `SHA256SUMS.txt` — 上述文件的 SHA-256 校验值 / SHA-256 checksums

---

## 简体中文

### 本次重点

#### 浮窗快捷键切换

- 浮窗显示时再次按下全局快捷键会隐藏浮窗；浮窗隐藏时再次按下会重新显示；
- 复用现有浮窗实例和定位逻辑，不会重复创建窗口或重复注册快捷键；
- 主窗口、托盘、浮窗之间的历史、标签、置顶和收藏状态继续同步。

#### 浮窗标签与收藏筛选

- 浮窗标题栏左侧新增自定义标签颜色圆点，与关闭按钮同一行；
- 点击标签圆点按该标签筛选，再次点击取消筛选；标签圆点保持原有顺序，不会因选中而移动；
- 搜索条保留收藏筛选入口，可与标签筛选组合使用；
- 标题栏宽度不足时自动隐藏多余圆点，不会覆盖拖动区域或关闭按钮；
- 中英文界面和深色/浅色主题均已适配。

#### 浮窗右键标签菜单

- 在浮窗历史记录上右键，菜单只列出现有自定义标签（颜色圆点 + 名称）；
- 点击标签立即设置或替换该记录的唯一标签，再次点击当前标签可取消；
- 标签变更立即同步到主窗口、浮窗和本地持久化文件；
- 修复右键点击历史文本时可能出现的视觉树父级异常。

### 安装与运行

#### 便携版

1. 解压 `ClipAssist-0.2.2-portable-win-x64.zip`；
2. 保持 `ClipAssist.portable` 标记文件与 `ClipAssist.exe` 在同一目录；
3. 运行 `ClipAssist.exe`；
4. 数据默认保存在程序目录的 `Data` 下；目录不可写时回退到 `%LOCALAPPDATA%\ClipAssistPortable`。

#### 安装版

1. 运行 `ClipAssist-0.2.2-win-x64-setup.exe`；
2. 按向导完成安装，默认目录为 `%LOCALAPPDATA%\Programs\ClipAssist`；
3. 安装不需要管理员权限；卸载不会自动删除历史、设置或标签。

### 系统要求与构建

- 平台：Windows x64（建议 Windows 11）；
- 目标框架：`net10.0-windows`；
- 本次使用 Release 配置重新构建，自包含 `win-x64`，包含完整 .NET 运行时，目标电脑无需另装 .NET；
- 应用、安装器和发布文档版本统一为 `0.2.2`；
- 剪贴板历史只保存在本机；本版本不包含网络上传、云同步或遥测。

### 验证说明

- Release 构建 0 警告、0 错误；
- 已核对主程序 FileVersion/ProductVersion、安装器内部版本和发布文件名均为 `0.2.2`；
- 已生成并复算便携 ZIP 与安装包的 SHA-256；
- 已对源码、配置、构建产物和发布包进行敏感信息扫描；
- 安装/卸载、真实关机清理和长时间驻留仍需人工验收。

### 已知限制

- 程序、便携包和安装包未进行代码签名，Windows SmartScreen 可能提示未知发布者；
- 不包含自动更新；
- 关机自动清理依赖 Windows 正常关机流程；强制断电、蓝屏、强杀进程或关机超时无法保证执行；
- 本版本按专有软件发布，许可证为 All Rights Reserved，按非商业用途发布。

---

## English

### Highlights

#### Floating-window hotkey toggle

- Pressing the global hotkey while the floating window is visible now hides it; pressing again while hidden shows it;
- The existing floating-window instance and placement logic are reused; no duplicate window or hotkey registration;
- History, tags, pin and favorite state continue to synchronize between the main window, tray and floating window.

#### Floating tag and favorite filters

- Custom tag color dots now sit on the left side of the floating title bar, on the same row as the close button;
- Click a tag dot to filter by that tag; click it again to clear the filter. Dots keep their original order and do not move when selected;
- The favorite filter remains in the search bar and can be combined with a tag filter;
- Extra dots are hidden when the title bar is too narrow, without covering the drag area or close button;
- Chinese/English UI and light/dark themes are supported.

#### Floating history tag menu

- Right-clicking a floating history entry shows only existing custom tags (color dot + name);
- Clicking a tag sets or replaces the entry's single tag; clicking the current tag clears it;
- Changes sync immediately to the main window, floating window and local persistence;
- Fixed a possible visual-tree parent exception when right-clicking history text.

### Installation

#### Portable

1. Extract `ClipAssist-0.2.2-portable-win-x64.zip`;
2. Keep `ClipAssist.portable` next to `ClipAssist.exe`;
3. Run `ClipAssist.exe`;
4. Data is stored in the `Data` folder next to the program; if that folder is not writable, it falls back to `%LOCALAPPDATA%\ClipAssistPortable`.

#### Installer

1. Run `ClipAssist-0.2.2-win-x64-setup.exe`;
2. Follow the wizard; the default directory is `%LOCALAPPDATA%\Programs\ClipAssist`;
3. No administrator rights are required; uninstalling does not delete history, settings or tags.

### Requirements and build

- Platform: Windows x64 (Windows 11 recommended);
- Target framework: `net10.0-windows`;
- Rebuilt in Release configuration as a self-contained `win-x64` package with the full .NET runtime; no separate .NET installation is required;
- Application, installer and release documentation are versioned `0.2.2`;
- Clipboard history stays on the local machine; this release has no upload, cloud sync or telemetry.

### Verification

- Release build completed with 0 warnings and 0 errors;
- Main executable FileVersion/ProductVersion, installer internal version and package names were checked as `0.2.2`;
- SHA-256 values were generated and re-checked for the portable ZIP and installer;
- Source, configuration, build output and release packages were scanned for sensitive information;
- Installation/uninstallation, a real shutdown cleanup and long-running residency still require manual acceptance.

### Known limitations

- The executable, portable package and installer are not code-signed; Windows SmartScreen may warn about an unknown publisher;
- No automatic updater;
- Shutdown cleanup depends on a normal Windows shutdown; forced power loss, blue screens, process termination or shutdown timeouts cannot be guaranteed;
- Proprietary software, All Rights Reserved, released for non-commercial use.