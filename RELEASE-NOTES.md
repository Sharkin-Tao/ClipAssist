# ClipAssist 0.2.0 发布说明

发布日期：2026-10-29

## 发布内容

- `ClipAssist-0.2.0-win-x64-setup.exe`：当前用户级 Inno Setup 安装包；
- `ClipAssist-0.2.0-portable-win-x64.zip`：便携版压缩包；
- `SHA256SUMS.txt`：上述两个发布包的 SHA-256 校验值。

## 本次更新

### 中英文界面

- 新增简体中文和英文界面，覆盖主窗口、浮窗、设置窗口、标签窗口、托盘菜单、快捷键和启动项提示；
- 首次启动时显示语言选择窗口；也可以随时在设置中切换，已打开的窗口立即更新；
- 语言选择保存到 `settings.json`，重启后保持；非法或不可用的语言值会安全回退到简体中文。

### 标签、置顶与收藏

- 新增自定义标签：名称、图标和颜色均可编辑，标签显示为历史卡片上的彩色标识；
- 置顶、收藏和标签状态相互独立，可同时存在；
- 单条历史记录最多关联一个自定义标签；旧数据中的多个标签会保留第一个有效标签，不会删除历史记录；
- 支持按标签筛选、为记录添加或更换标签、编辑标签定义，以及删除不再需要的标签；
- 优化标签颜色的对比度和辨识度，兼顾深色与浅色主题。

### 主窗口与多选

- 调整历史卡片布局，将多选框移动到卡片右侧，减少误触；
- 多选模式新增“取消置顶”“取消收藏”“取消标签”批量操作；
- 批量操作带保存失败回滚；按钮在窄窗口下自动换行，“删除选中”保持在最右侧；
- 保留搜索高亮、复制、单条删除、批量删除、拖动排序和快捷键操作。

### 浮窗

- 精简浮窗标题栏，保留拖动和关闭操作；
- 浮窗每次唤出时显示在当前鼠标附近，优先放在鼠标右下方；空间不足时自动改到左侧或上方；
- 按鼠标所在显示器的工作区夹紧位置，兼容多显示器、不同缩放比例和任务栏；
- 浮窗与主窗口共享历史、标签、置顶和收藏状态，修改后即时同步。

### 托盘与资源占用

- 主窗口关闭到托盘后，暂停隐藏窗口不必要的列表刷新，并释放历史列表的视觉树；
- 主窗口恢复时重新绑定列表并恢复滚动位置，搜索、筛选、多选和批量操作保持可用；
- 浮窗 ViewModel 改为首次打开时创建、关闭后释放，减少空闲状态下的常驻对象；
- 剪贴板监听、全局快捷键、托盘图标和持久化继续在后台工作。

### 设置与稳定性

- 设置窗口调整为 720×520 的三列两排卡片布局，集中语言、主题、开机启动、快捷键、数据目录和搜索选项；
- 保持现有的安装版/便携版数据隔离、数据目录迁移、损坏文件备份和配置校验行为；
- 版本、安装器和发布文档统一更新为 `0.2.0`。

## 兼容性

- 支持 Windows 11 x64；
- 目标框架为 `net10.0-windows`，发布包为自包含 `win-x64`，无需单独安装 .NET 运行时；
- 继续使用现有的设置、历史和标签数据格式；旧版设置会在启动时按现有迁移逻辑升级；
- 安装版与便携版继续使用各自的数据目录，升级不会主动删除用户数据。

## 安装

运行安装包，按向导完成安装。安装器默认安装到：

```text
%LOCALAPPDATA%\Programs\ClipAssist
```

安装不要求管理员权限，也不会在卸载时自动删除用户数据。

便携版解压后直接运行 `ClipAssist.exe`。程序目录下应保留 `ClipAssist.portable` 标记文件。

## 数据位置

- 安装版：`%APPDATA%\ClipAssist`
- 便携版：`<程序目录>\Data`
- 便携目录不可写时的回退：`%LOCALAPPDATA%\ClipAssistPortable`

历史、设置和标签分别保存在 `history.json`、`settings.json` 和 `tags.json`。

## 验证说明

本次发布在当前 Windows 环境完成：

- 主项目 Release 构建：0 个警告，0 个错误；
- 便携 ZIP 完整性检查；
- 安装包编译和文件检查；
- SHA-256 生成与复算。

本次未执行启动检查：当前桌面已有运行中的预览实例，为避免干扰现有实例和用户数据，没有启动新构建。本次也未重新运行自动化测试套件，因此不把测试结果作为本版本的验证结论。

以下项目仍需人工验证：

- 真实注销或重启后的开机自启动；
- 在物理鼠标下验证浮窗跟随位置、拖动和关闭；
- 将浮窗文本拖放到 Notepad、浏览器等外部程序；
- Windows SmartScreen 的实际提示；
- 在已有安装上升级并确认旧数据完整保留。

## 安全说明

- 本版本未进行代码签名；
- Windows SmartScreen 可能提示“未知发布者”；
- 请从可信渠道获取发布包，并使用 `SHA256SUMS.txt` 核对完整性；
- 剪贴板历史保存在本地 JSON 文件中，未额外加密；
- 请勿在不可信的共享账户或设备上记录敏感剪贴板内容；
- 本版本不包含网络上传、云同步或遥测。

## 许可证

ClipAssist 0.2.0 为专有软件，版权所有，保留所有权利。未经版权持有人书面许可，不得再分发、修改或用于未获授权的用途。

完整条款见发布包中的 `LICENSE`。

## 已知限制

- 只记录文本剪贴板；
- 暂无自动更新；
- 暂无跨设备同步；
- 当前版本按非商业用途发布。

## 文档

发布包中包含：

- `README.md`
- `README.zh-CN.md`
- `LICENSE`
- `PRIVACY.md`
- `THIRD-PARTY-NOTICES.md`
- `CHANGELOG.md`
- `RELEASE-NOTES.md`

---

# ClipAssist 0.2.0 Release Notes

Release date: 2026-10-29

## Downloads

- `ClipAssist-0.2.0-win-x64-setup.exe` — per-user Inno Setup installer;
- `ClipAssist-0.2.0-portable-win-x64.zip` — portable package;
- `SHA256SUMS.txt` — SHA-256 checksums for both packages.

## What's New

### Chinese and English interface

- Added Simplified Chinese and English across the main window, floating window, settings, tag windows, tray menu, hotkey messages, and startup messages.
- A language chooser appears on first launch; the language can also be changed at any time in Settings, and open windows update immediately.
- The choice is stored in `settings.json` and restored on restart. Invalid or unavailable language values fall back safely to Simplified Chinese.

### Tags, pinning, and favorites

- Added custom tags with editable names, icons, and colors; tags appear as colored markers on history cards.
- Pinned, favorite, and tag states are independent and can coexist.
- Each history item can have at most one custom tag. If legacy data contains multiple tags, the first valid tag is kept and no history record is deleted.
- Added tag filtering, assigning or changing a tag on an entry, editing tag definitions, and deleting unused tags.
- Improved tag-color contrast and readability in both dark and light themes.

### Main window and multi-select

- Moved the selection checkbox to the right side of each history card to reduce accidental clicks.
- Added bulk “Unpin”, “Unfavorite”, and “Clear tag” actions in multi-select mode.
- Bulk actions roll back on save failure. The action bar wraps on narrow windows, with “Delete selected” kept at the far right.
- Preserved search highlighting, copy, single and bulk delete, drag reordering, and keyboard operation.

### Floating window

- Simplified the floating-window title bar while keeping dragging and closing.
- The floating window now appears near the current mouse position each time it is shown, preferring the lower-right side; it moves to the left or above when space is insufficient.
- Positioning is clamped to the working area of the monitor under the cursor and supports multiple monitors, different scale factors, and the taskbar.
- The floating window shares history, tag, pin, and favorite state with the main window and updates immediately.

### Tray and resource usage

- When the main window is closed to the tray, unnecessary list refreshes for the hidden window are paused and the history list's visual tree is released.
- Restoring the main window rebinds the list and restores the scroll position; search, filtering, multi-select, and bulk actions remain available.
- The floating-window ViewModel is now created on first open and released on close, reducing idle retained objects.
- Clipboard monitoring, global shortcuts, the tray icon, and persistence continue to run in the background.

### Settings and stability

- Reworked Settings into a 720×520 layout with three columns and two card rows for language, theme, startup, hotkeys, data location, and search options.
- Preserved installed/portable data separation, data-directory migration, corrupt-file backup, and configuration validation.
- Unified the application, installer, and release documentation on version `0.2.0`.

## Compatibility

- Windows 11 x64;
- Target framework `net10.0-windows`; the package is a self-contained `win-x64` build and does not require a separate .NET runtime;
- Existing settings, history, and tag data formats are retained; older settings are upgraded by the existing migration logic at startup;
- Installed and portable builds keep separate data locations, and upgrading does not automatically delete user data.

## Installation

Run the installer and follow the wizard. The default per-user location is:

```text
%LOCALAPPDATA%\Programs\ClipAssist
```

Administrator rights are not required, and uninstalling does not delete user data automatically.

For the portable version, extract the ZIP and run `ClipAssist.exe`. Keep the `ClipAssist.portable` marker file in the program folder.

## Data Locations

- Installed version: `%APPDATA%\ClipAssist`
- Portable version: `<program folder>\Data`
- Fallback when the portable folder is not writable: `%LOCALAPPDATA%\ClipAssistPortable`

History, settings, and tags are stored in `history.json`, `settings.json`, and `tags.json`.

## Verification

The following checks were completed on the current Windows environment for this release:

- Main project Release build: 0 warnings, 0 errors;
- Portable ZIP integrity check;
- Installer compilation and file inspection;
- SHA-256 generation and recomputation.

No launch check was performed: a preview instance was already running on the desktop, and starting the new build could have interfered with that instance and its user data. The automated test suite was not re-run for this release, so its results are not presented as verification for this version.

The following items still require manual verification:

- Startup after a real sign-out or restart;
- Floating-window cursor positioning, dragging, and closing with a physical mouse;
- Dragging text from the floating window into Notepad, a browser, or another external application;
- The actual Windows SmartScreen prompt;
- Upgrading an existing installation and confirming that old data is preserved.

## Security

- This release is not code-signed;
- Windows SmartScreen may show an “Unknown publisher” warning;
- Obtain the package from a trusted source and verify it with `SHA256SUMS.txt`;
- Clipboard history is stored in local JSON files without additional encryption;
- Do not record sensitive clipboard content on shared or untrusted accounts and devices;
- This release contains no network upload, cloud sync, or telemetry.

## License

ClipAssist 0.2.0 is proprietary software. Copyright is retained; all rights are reserved. Redistribution, modification, or unauthorized use requires prior written permission from the copyright holder.

See the `LICENSE` file in the package for the complete terms.

## Known Limitations

- Text clipboard only;
- No automatic updates;
- No cross-device sync;
- This release is distributed for non-commercial use.

## Documents

The package includes:

- `README.md`
- `README.zh-CN.md`
- `LICENSE`
- `PRIVACY.md`
- `THIRD-PARTY-NOTICES.md`
- `CHANGELOG.md`
- `RELEASE-NOTES.md`